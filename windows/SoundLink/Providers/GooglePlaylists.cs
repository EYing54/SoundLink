using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

// YouTube Data API lists the channel's own playlists. Queue and actual playback
// are local operations in the desktop plugin, completely separate from OAuth.
internal sealed class GooglePlaylists : IDisposable
{
    private const string Key = "google";
    private const string Scope = "https://www.googleapis.com/auth/youtube.readonly";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private sealed record Grant(string Client, string Secret, string Refresh);
    private readonly StoredAuthorization _store;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private CancellationTokenSource _account = new();
    private readonly Func<string, CancellationToken, Task> _play;
    private readonly HttpClient _http;
    private readonly Action<Uri> _browser;
    private Grant? _grant;
    private string? _access;
    private DateTimeOffset _until;
    private bool _disposed;

    internal GooglePlaylists(ILibraryStore store, Func<string, CancellationToken, Task> play,
        HttpClient? http = null, Action<Uri>? browser = null)
    {
        _store = new(store, Key);
        _play = play;
        _browser = browser ?? DesktopLogin.OpenBrowser;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            MaxResponseContentBufferSize = 2_097_152, Timeout = TimeSpan.FromSeconds(15)
        };
        try
        {
            if (_store.Load() is { } json && JsonSerializer.Deserialize<Grant>(json) is { } grant &&
                ClientValid(grant.Client) && !string.IsNullOrWhiteSpace(grant.Secret) &&
                !string.IsNullOrWhiteSpace(grant.Refresh)) _grant = grant;
        }
        catch (JsonException) { }
    }

    public bool Connected { get { lock (_gate) return _grant != null; } }
    internal CancellationToken Authorization { get { lock (_gate) return _account.Token; } }
    internal RemovalState Removal { get { lock (_gate) return _store.Removal; } }
    public void Disconnect() => Clear();

    private void Clear(CancellationToken? expected = null, bool dispose = false)
    {
        CancellationTokenSource? old = null;
        try
        {
            lock (_gate)
            {
                if (_disposed || expected != null && expected != _account.Token) return;
                _disposed = dispose;
                _grant = null;
                _access = null;
                old = _account;
                if (!dispose)
                {
                    _account = new();
                    _store.Remove();
                }
            }
        }
        finally { old?.Cancel(); }
    }

    public void Dispose()
    {
        Clear(dispose: true);
        _http.Dispose();
    }

    private static bool ClientValid(string? value) => value is { Length: > 26 and <= 255 } &&
        value.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    private static bool IdValid(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var child) ? child : default;

    private static string? Text(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.String } child ? child.GetString() : null;

    private void Check(CancellationToken owner, CancellationToken ct)
    {
        lock (_gate)
            if (_disposed || owner != _account.Token) throw new LibraryException("STALE_MEDIA");
        ct.ThrowIfCancellationRequested();
    }

    internal async Task ConnectAsync(byte[] desktopJson, CancellationToken ct)
    {
        var owner = Authorization;
        Check(owner, ct);
        string? client, secret;
        try
        {
            if (desktopJson.Length > 65536) throw new JsonException();
            using var doc = JsonDocument.Parse(desktopJson, new JsonDocumentOptions { MaxDepth = 8 });
            var installed = Field(doc.RootElement, "installed");
            client = Text(installed, "client_id");
            secret = Text(installed, "client_secret");
            if (!ClientValid(client) || string.IsNullOrWhiteSpace(secret) || secret.Length > 512) throw new JsonException();
        }
        catch (JsonException)
        {
            throw new LibraryException("INVALID_ARGUMENT", "请选择 Google Cloud 下载的「桌面应用」OAuth 客户端 JSON 文件。");
        }

        // Ignore all endpoints in the imported JSON. Only Google's own endpoints are trusted.
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(owner, ct);
        var body = await DesktopLogin.AuthorizeAsync(client!, _browser, scope.Token, true, Scope);
        Check(owner, scope.Token);
        body["client_secret"] = secret;
        await TokenAsync(new Grant(client!, secret, ""), body, owner, scope.Token, login: true);
    }

    private async Task TokenAsync(Grant grant, Dictionary<string, string> body, CancellationToken owner,
        CancellationToken ct, bool login = false)
    {
        using var content = new FormUrlEncodedContent(body);
        using var response = await _http.PostAsync(TokenUrl, content, ct);
        Check(owner, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                if (!login) Clear(owner);
                throw new LibraryException("AUTH_REQUIRED", "Google 授权失效，请在电脑设置里重新导入并授权。");
            }
            throw new LibraryException("OFFLINE");
        }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = doc.RootElement;
        string? access = Text(root, "access_token"), refresh = Text(root, "refresh_token") ?? grant.Refresh;
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh) ||
            (Text(root, "scope") is { } scopes && !scopes.Split(' ').Contains(Scope)))
            throw new LibraryException("DENIED", "请在 Google 授权页面允许读取 YouTube 歌单。");
        var expiry = Field(root, "expires_in");
        int ttl = expiry.ValueKind == JsonValueKind.Number && expiry.TryGetInt32(out var seconds)
            ? Math.Clamp(seconds, 60, 86400) : 3600;
        var updated = grant with { Refresh = refresh };
        CancellationTokenSource? previous = null;
        lock (_gate)
        {
            Check(owner, ct);
            if (_grant != updated) _store.Save(JsonSerializer.Serialize(updated));
            if (login)
            {
                previous = _account;
                _account = new();
            }
            _grant = updated;
            _access = access;
            _until = DateTimeOffset.UtcNow.AddSeconds(ttl - 45);
        }
        previous?.Cancel();
    }

    internal Task<LibraryPage> PlaylistsAsync(CancellationToken ct) => PageAsync(null, null, Authorization, ct);

    private async Task<LibraryPage> PageAsync(string? playlist, string? page, CancellationToken owner, CancellationToken ct)
    {
        Check(owner, ct);
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(owner, ct);
        await _serial.WaitAsync(scope.Token);
        try
        {
            var result = await ReadAsync(playlist, page, owner, scope.Token);
            Check(owner, scope.Token);
            return result;
        }
        finally { _serial.Release(); }
    }

    private async Task<LibraryPage> ReadAsync(string? playlist, string? page, CancellationToken owner, CancellationToken ct)
    {
        string path = playlist == null
            ? "playlists?mine=true&part=snippet,contentDetails&fields=nextPageToken,items(id,snippet(title),contentDetails(itemCount))"
            : "playlistItems?playlistId=" + playlist + "&part=snippet,contentDetails,status&fields=nextPageToken,items(snippet(title,videoOwnerChannelTitle),contentDetails(videoId),status(privacyStatus))";
        if (page != null) path += "&pageToken=" + Uri.EscapeDataString(page);
        string url = "https://www.googleapis.com/youtube/v3/" + path + "&maxResults=50";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string? access;
            Grant grant;
            lock (_gate)
            {
                Check(owner, ct);
                grant = _grant ?? throw new LibraryException("AUTH_REQUIRED",
                    "请在电脑的 SoundLink 设置中连接 Google 自建歌单。读取当前队列只需桌面插件。");
                access = DateTimeOffset.UtcNow < _until ? _access : null;
            }
            if (access == null)
            {
                await TokenAsync(grant, new()
                {
                    ["client_id"] = grant.Client, ["client_secret"] = grant.Secret,
                    ["refresh_token"] = grant.Refresh, ["grant_type"] = "refresh_token"
                }, owner, ct);
                lock (_gate)
                {
                    Check(owner, ct);
                    access = _access;
                }
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await _http.SendAsync(request, ct);
            Check(owner, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                lock (_gate)
                {
                    Check(owner, ct);
                    _access = null;
                }
                continue;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new LibraryException("RATE_LIMIT");
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new LibraryException("DENIED", "请检查 Google 项目是否已启用 YouTube Data API v3，并确认授权、频道权限和配额。");
            if (response.StatusCode == HttpStatusCode.NotFound) throw new LibraryException("STALE_MEDIA");
            if (!response.IsSuccessStatusCode) throw new LibraryException("FAILED");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var items = Field(doc.RootElement, "items");
            if (items.ValueKind != JsonValueKind.Array) throw new LibraryException("FAILED");
            var rows = new List<LibraryRow>();
            foreach (var item in items.EnumerateArray())
            {
                var snippet = Field(item, "snippet");
                string title = Text(snippet, "title") ?? "未命名";
                var details = Field(item, "contentDetails");
                if (playlist == null)
                {
                    var id = Text(item, "id");
                    if (!IdValid(id)) continue;
                    string count = Field(details, "itemCount") is { ValueKind: JsonValueKind.Number } size
                        ? size.GetInt32() + " 项" : "YouTube";
                    rows.Add(new(title, count, Open: token => PageAsync(id, null, owner, token)));
                }
                else
                {
                    var video = Text(details, "videoId");
                    var channel = Text(snippet, "videoOwnerChannelTitle");
                    bool playable = video?.Length == 11 && IdValid(video) &&
                        !(channel == null && Text(Field(item, "status"), "privacyStatus") == "private") &&
                        title is not ("Deleted video" or "Private video");
                    rows.Add(new(title, playable ? channel : "不可用", Play: !playable ? null : async token =>
                    {
                        Check(owner, token);
                        using var scope = CancellationTokenSource.CreateLinkedTokenSource(owner, token);
                        await _play(video!, scope.Token);
                        Check(owner, scope.Token);
                    }));
                }
            }
            var next = Text(doc.RootElement, "nextPageToken");
            return new(rows, next is { Length: > 0 and < 4096 } && next != page
                ? token => PageAsync(playlist, next, owner, token) : null,
                playlist == null ? "仅显示本频道自建歌单，含 YouTube 和 YouTube Music。" :
                "点歌通过电脑端插件播放单曲。部分视频在 YouTube Music 不可用。");
        }
        Clear(owner);
        throw new LibraryException("AUTH_REQUIRED", "Google 授权失效，请在电脑端重新连接。");
    }
}
