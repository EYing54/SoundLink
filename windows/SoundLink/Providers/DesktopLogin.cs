using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SoundLink.Providers;

internal static class DesktopLogin
{
    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static void OpenBrowser(Uri url)
    {
        using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }

    // Bind before opening the browser so a busy port never sends an authorization
    // code to an unrelated process. The listener lives only for this login.
    internal static async Task<Dictionary<string, string>> AuthorizeAsync(string clientId, Action<Uri> openBrowser,
        CancellationToken ct, bool google, string scope, string? fixedRedirect = null)
    {
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var provider = google ? "Google" : "Spotify";
        var response = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, Args = []
        });
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.MaxConcurrentConnections = 8;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Listen(IPAddress.Loopback, google ? 0 : new Uri(fixedRedirect!).Port);
        });
        await using var server = builder.Build();
        Uri? redirect = null;
        server.Run(async context =>
        {
            var request = context.Request;
            var result = context.Response;
            result.Headers.CacheControl = "no-store";
            result.Headers["Referrer-Policy"] = "no-referrer";
            result.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            if (!HttpMethods.IsGet(request.Method) || redirect == null || request.Host.Value != redirect.Authority ||
                request.Path.Value != redirect.AbsolutePath || request.Query["state"].Count != 1 ||
                request.Query["state"][0] != state)
            {
                result.StatusCode = 400;
                return;
            }
            var codes = request.Query["code"];
            var errors = request.Query["error"];
            bool approved = codes.Count == 1 && codes[0]?.Length is > 0 and <= 4096 && errors.Count == 0;
            if (!approved && !(errors.Count == 1 && codes.Count == 0))
            {
                result.StatusCode = 400;
                return;
            }
            result.ContentType = "text/plain; charset=utf-8";
            await result.WriteAsync(approved ? $"已收到 {provider} 授权请求。请返回 SoundLink 查看连接结果。" :
                $"未授予 {provider} 权限。可以关闭此页面。", context.RequestAborted);
            response.TrySetResult(approved ? codes[0] : null);
        });
        try { await server.StartAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new LibraryException("FAILED", google ? "无法监听本机授权回调。" : "本机端口 43819 不可用，请检查是否已被占用。");
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            redirect = new Uri(google ? server.Urls.Single() : fixedRedirect!);
            var parameters = new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["redirect_uri"] = redirect.AbsoluteUri, ["response_type"] = "code",
                ["state"] = state, ["scope"] = scope, ["code_challenge_method"] = "S256",
                ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            };
            if (google)
            {
                parameters["access_type"] = "offline";
                parameters["prompt"] = "consent";
            }
            string endpoint = google ? "https://accounts.google.com/o/oauth2/v2/auth" : "https://accounts.spotify.com/authorize";
            using var query = new FormUrlEncodedContent(parameters);
            var uri = new Uri(endpoint + "?" + await query.ReadAsStringAsync(ct));
            try { openBrowser(uri); }
            catch (Exception) { throw new LibraryException("FAILED", "无法打开系统浏览器。"); }
            var code = await response.Task.WaitAsync(ct) ?? throw new LibraryException("DENIED", $"已取消 {provider} 授权。");
            return new()
            {
                ["client_id"] = clientId, ["grant_type"] = "authorization_code", ["code"] = code,
                ["redirect_uri"] = redirect.AbsoluteUri, ["code_verifier"] = verifier
            };
        }
        finally
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await server.StopAsync(deadline.Token);
        }
    }
}
