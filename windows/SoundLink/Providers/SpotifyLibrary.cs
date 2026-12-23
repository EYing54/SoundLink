using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

internal sealed partial class SpotifyLibrary : IPlaybackLibrary
{
    private const string Key = "spotify";
    private sealed class Credentials
    {
        public required string ClientId { get; init; }
        public required string Access { get; init; }
        public required string Refresh { get; init; }
        public required DateTimeOffset Expiry { get; init; }
    }

    private readonly StoredAuthorization _store;
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly Action<Uri> _open;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private CancellationTokenSource _account = new();
    private Credentials? _saved;
    private bool _disposed;
    private DateTimeOffset _retryAfter;

    internal SpotifyLibrary(ILibraryStore store, HttpClient? http = null)
        : this(store, http, SpotifyLogin.OpenBrowser) { }

    internal SpotifyLibrary(ILibraryStore store, HttpClient? http, Action<Uri> open)
    {
        _store = new(store, Key);
        _open = open;
        _ownsClient = http == null;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        try
        {
            if (_store.Load() is { } json && JsonSerializer.Deserialize<Credentials>(json) is { } data &&
                ClientIdValid(data.ClientId) && TokenValid(data.Access) && TokenValid(data.Refresh)) _saved = data;
        }
        catch (Exception) { /* An unreadable store requires a new authorization. */ }
    }

    private static bool ClientIdValid(string? value) => value?.Length == 32 && value.All(char.IsAsciiHexDigit);
    private static bool TokenValid(string? value) =>
        value?.Length is > 0 and <= 16_384 && value.All(c => c is >= '!' and <= '~');

    public bool Connected { get { lock (_gate) return _saved != null; } }
    public CancellationToken Authorization { get { lock (_gate) return _account.Token; } }
    internal RemovalState Removal { get { lock (_gate) return _store.Removal; } }
    public string? ClientId { get { lock (_gate) return _saved?.ClientId; } }

    public Task ConnectAsync(string clientId, CancellationToken ct) =>
        RunAsync(null, ct, async (account, cancel) =>
        {
            clientId = clientId.Trim();
            if (!ClientIdValid(clientId))
                throw new LibraryException("DENIED", "请输入开发者后台显示的 32 位 Spotify Client ID。");
            var form = await SpotifyLogin.AuthorizeAsync(clientId, _open, cancel);
            var fresh = await TokenAsync(form, null, cancel);
            Replace(fresh, cancel, account);
            return true;
        }, login: true);

    public void Disconnect() => Replace(null, default);

    private void Replace(Credentials? data, CancellationToken ct, CancellationToken? owner = null)
    {
        CancellationTokenSource? last = null;
        try
        {
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (_disposed || owner != null && owner != _account.Token) throw new LibraryException("AUTH_REQUIRED");
                if (data != null) Write(data);
                last = _account;
                _account = new();
                _saved = data;
                if (data == null) _store.Remove();
            }
        }
        finally { last?.Cancel(); }
    }

    private void Write(Credentials data)
    {
        try { _store.Save(JsonSerializer.Serialize(data)); }
        catch (Exception) { throw new LibraryException("FAILED", "无法更新受保护的 Spotify 授权记录。"); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _saved = null;
        }
        _account.Cancel();
        if (_ownsClient) _http.Dispose();
    }

    // Every returned row belongs to one sign-in. Never replay a stale callback
    // against a different account. Serialization also protects refresh rotation.
    private async Task<T> RunAsync<T>(CancellationToken? owner, CancellationToken ct,
        Func<CancellationToken, CancellationToken, Task<T>> action, bool login = false)
    {
        CancellationToken account;
        lock (_gate)
        {
            if (_disposed || (!login && _saved == null)) throw new LibraryException("AUTH_REQUIRED");
            account = _account.Token;
            if (owner != null && owner != account) throw new LibraryException("STALE_MEDIA");
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, account);
        deadline.CancelAfter(TimeSpan.FromSeconds(login ? 180 : 20));
        try
        {
            await _serial.WaitAsync(deadline.Token);
            try
            {
                account.ThrowIfCancellationRequested();
                deadline.Token.ThrowIfCancellationRequested();
                var result = await action(account, deadline.Token);
                if (!login) deadline.Token.ThrowIfCancellationRequested();
                return result;
            }
            finally { _serial.Release(); }
        }
        catch (LibraryException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            throw new LibraryException(account.IsCancellationRequested ? "AUTH_REQUIRED" : "TIMEOUT");
        }
        catch (HttpRequestException) { throw new LibraryException("OFFLINE"); }
        catch (Exception) { throw new LibraryException("FAILED", "无法处理 Spotify 响应。"); }
    }

    private static JsonElement Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : default;

    private static string? Text(JsonElement row, string key) =>
        Field(row, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage reply, int maxBytes, CancellationToken ct)
    {
        if (reply.StatusCode == HttpStatusCode.NoContent || reply.Content.Headers.ContentLength == 0) return default;
        await reply.Content.LoadIntoBufferAsync(maxBytes, ct);
        var body = await reply.Content.ReadAsByteArrayAsync(ct);
        if (body.Length == 0) return default;
        try { return JsonSerializer.Deserialize<JsonElement>(body); }
        catch (JsonException) when (!reply.IsSuccessStatusCode) { return default; }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (DateTimeOffset.UtcNow < _retryAfter) throw RateLimit();
        var reply = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (reply.StatusCode != HttpStatusCode.TooManyRequests) return reply;
        using (reply)
        {
            var now = DateTimeOffset.UtcNow;
            var retry = reply.Headers.RetryAfter;
            _retryAfter = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromSeconds(30));
            if (_retryAfter <= now) _retryAfter = now.AddSeconds(1);
            throw RateLimit();
        }
    }

    private LibraryException RateLimit() => new("RATE_LIMIT",
        $"Spotify 请求已达限额，请至少等待 {Math.Max(1, Math.Ceiling((_retryAfter - DateTimeOffset.UtcNow).TotalSeconds))} 秒后重试。");

    private async Task<Credentials> TokenAsync(Dictionary<string, string> form, Credentials? previous, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent(form)
        };
        using var response = await SendAsync(request, ct);
        var data = await ReadAsync(response, 64 * 1024, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (Text(data, "error") == "invalid_grant")
            {
                if (previous != null) Replace(null, ct);
                throw new LibraryException("AUTH_REQUIRED", "Spotify 授权已失效，请在电脑上重新连接。");
            }
            if ((int)response.StatusCode >= 500) throw new LibraryException("OFFLINE");
            throw new LibraryException("DENIED", "Spotify 授权失败，请检查 Client ID 和回调地址。");
        }
        if (Text(data, "scope") is { } scope &&
            SpotifyLogin.Scopes.Split(' ').Except(scope.Split(' '), StringComparer.Ordinal).Any())
            throw new LibraryException("DENIED", "Spotify 授权范围不足，请重新授权歌单和播放权限。");
        var access = Text(data, "access_token");
        var refresh = Text(data, "refresh_token") ?? previous?.Refresh;
        if (!string.Equals(Text(data, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !TokenValid(access) || !TokenValid(refresh) ||
            Field(data, "expires_in") is not { ValueKind: JsonValueKind.Number } seconds ||
            !seconds.TryGetInt32(out var ttl) || ttl < 1) throw new LibraryException("AUTH_REQUIRED");
        return new Credentials
        {
            ClientId = form["client_id"], Access = access!, Refresh = refresh!, Expiry = DateTimeOffset.UtcNow.AddSeconds(ttl)
        };
    }

    private async Task<Credentials> RefreshAsync(Credentials previous, CancellationToken ct)
    {
        var fresh = await TokenAsync(new()
        {
            ["client_id"] = previous.ClientId, ["grant_type"] = "refresh_token", ["refresh_token"] = previous.Refresh
        }, previous, ct);
        lock (_gate)
        {
            if (_saved != previous) throw new LibraryException("AUTH_REQUIRED");
            Write(fresh);
            _saved = fresh;
        }
        return fresh;
    }

    // Only locally generated relative API paths reach this method. Neither a
    // playlist link nor the service's paging URL is followed with a bearer token.
    private async Task<JsonElement> ApiAsync(string path, CancellationToken ct, object? playback = null)
    {
        Credentials token;
        lock (_gate) token = _saved ?? throw new LibraryException("AUTH_REQUIRED");
        if (token.Expiry <= DateTimeOffset.UtcNow.AddSeconds(45)) token = await RefreshAsync(token, ct);
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(playback == null ? HttpMethod.Get : HttpMethod.Put,
                "https://api.spotify.com/v1/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
            if (playback != null) request.Content = new StringContent(JsonSerializer.Serialize(playback), Encoding.UTF8, "application/json");
            using var response = await SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (attempt == 0) { token = await RefreshAsync(token, ct); continue; }
                Replace(null, ct);
                throw new LibraryException("AUTH_REQUIRED");
            }
            if (response.IsSuccessStatusCode)
                return playback == null ? await ReadAsync(response, 2 * 1024 * 1024, ct) : default;
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                var error = Field(await ReadAsync(response, 64 * 1024, ct), "error");
                if (Text(error, "reason") == "PREMIUM_REQUIRED" ||
                    Text(error, "message")?.Contains("premium", StringComparison.OrdinalIgnoreCase) == true)
                    throw new LibraryException("PREMIUM", "Spotify 点播需要 Premium 会员。");
                throw new LibraryException("DENIED", "Spotify 拒绝了请求，请检查应用用户权限、会员和播放限制。");
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw path.StartsWith("playlists/", StringComparison.Ordinal)
                    ? new LibraryException("UNSUPPORTED", "Spotify 未开放此歌单，可能是官方编辑歌单或已失效。")
                    : new LibraryException("NO_DEVICE");
            throw new LibraryException((int)response.StatusCode >= 500 ? "OFFLINE" : "FAILED");
        }
    }
}
