using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Providers;

// pear-devs/pear-desktop v3.12.0 API Server. Never accepts a hostname,
// arbitrary request path, cookie or bearer token from a phone.
internal sealed class YouTubeLibrary : IPlaybackLibrary
{
    public const int DefaultPort = 26538;
    private const string StoreKey = "youtube", QueuePath = "/api/v1/queue", SongPath = "/api/v1/song";
    private const int PageSize = 50;
    private const string LinkHint = "点播和读取队列需要电脑上的 YouTube Music 桌面插件。请开启 API Server，再到电脑端 SoundLink 设置中授权。";
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly StoredAuthorization _store;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private CancellationTokenSource _session = new();
    private Credentials? _credentials;
    private bool _disposed;

    private sealed class Credentials
    {
        public int Port { get; init; }
        public string? Token { get; init; }
    }

    private sealed record Item(int Index, string VideoId, string Title, string? Artist, bool Current);
    private sealed record Playlist(List<Item> Tracks, bool Partial);

    public bool Connected { get { lock (_gate) return _credentials != null; } }
    public CancellationToken Authorization { get { lock (_gate) return _session.Token; } }
    internal RemovalState Removal { get { lock (_gate) return _store.Removal; } }
    public int Port { get { lock (_gate) return _credentials?.Port ?? DefaultPort; } }

    public YouTubeLibrary(ILibraryStore store, HttpClient? http = null)
    {
        _store = new(store, StoreKey);
        _ownsClient = http == null;
        _http = http ?? YouTubeLoopback.CreateClient();
        try
        {
            if (_store.Load() is not { Length: > 0 and < 16_384 } raw) return;
            var auth = JsonSerializer.Deserialize<Credentials>(raw);
            if (auth is { Port: >= 1024 and <= 65535 } && ValidToken(auth.Token)) _credentials = auth;
        }
        catch (Exception) { /* A corrupt or inaccessible credential cannot authorize requests. */ }
    }

    private static bool ValidToken(string? token) => token is { Length: > 0 and <= 8192 } &&
        token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool ValidVideo(string? id) => id is { Length: 11 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task ConnectAsync(int port, CancellationToken ct)
    {
        if (port is < 1024 or > 65535) throw new LibraryException("DENIED", "请输入 1024 到 65535 之间的端口。");
        CancellationToken previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _session.Token;
        }
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(previous, ct);
        var token = scope.Token;
        await RequireAuthModeAsync(port, token).ConfigureAwait(false);
        // The player remembers an approved client ID. Generate a fresh,
        // unguessable value so connecting again asks for explicit approval.
        var response = await SendAsync(port, null, HttpMethod.Post, "/auth/SoundLink-" +
            Guid.NewGuid().ToString("N"), token, consent: true).ConfigureAwait(false);
        string? bearer = Field(response, "accessToken");
        if (!ValidToken(bearer)) throw new LibraryException("AUTH_REQUIRED");
        await SendAsync(port, bearer, HttpMethod.Get, SongPath, token).ConfigureAwait(false);
        var auth = new Credentials { Port = port, Token = bearer };
        CancellationTokenSource old;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_disposed || previous != _session.Token) throw new LibraryException("AUTH_REQUIRED");
            _store.Save(JsonSerializer.Serialize(auth));
            _credentials = auth;
            old = _session;
            _session = new();
        }
        old.Cancel();
        old.Dispose();
    }

    private async Task RequireAuthModeAsync(int port, CancellationToken ct)
    {
        // No client consent is enforced by the plugin in "None" mode.
        try { await SendAsync(port, null, HttpMethod.Get, SongPath, ct).ConfigureAwait(false); }
        catch (LibraryException ex) when (ex.Code == "AUTH_REQUIRED") { return; }
        throw new LibraryException("DENIED", "请将 YouTube Music 的 API Server 设置为首次授权，不能使用免认证模式。");
    }

    public Task<LibraryPage> PlaylistsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        throw new LibraryException("UNSUPPORTED", "此版本的桌面插件只提供当前队列。浏览账号歌单需另行授权 Google。");
    }

    public Task<LibraryPage> QueueAsync(CancellationToken ct) =>
        RunAsync(async (auth, session, token) =>
        {
            var playlist = await ReadQueueAsync(auth, token).ConfigureAwait(false);
            return Page(playlist, 0, session);
        }, ct);

    private LibraryPage Page(Playlist playlist, int offset, CancellationToken session)
    {
        var rows = playlist.Tracks.Skip(offset).Take(PageSize).Select(item => new LibraryRow(
            item.Title, item.Artist, item.Current,
            Play: ct => RunAsync(async (auth, _, token) =>
            {
                var fresh = await ReadQueueAsync(auth, token).ConfigureAwait(false);
                var live = fresh.Tracks.Find(t => t.Index == item.Index && t.VideoId == item.VideoId)
                    ?? throw new LibraryException("STALE_MEDIA");
                await SelectAsync(auth, live, token).ConfigureAwait(false);
                return true;
            }, ct, session))).ToArray();
        Task<LibraryPage> More(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (session.IsCancellationRequested) throw new LibraryException("AUTH_REQUIRED");
            return Task.FromResult(Page(playlist, offset + rows.Length, session));
        }
        return new LibraryPage(rows, offset + rows.Length < playlist.Tracks.Count ? More : null,
            rows.Length == 0 ? "请在 YouTube Music 中打开歌曲或歌单。" :
            playlist.Partial ? "仅显示播放器已加载的可用曲目。" : null);
    }

    // Called by the PC's account-library adapter with a validated video ID.
    // Existing entries are reused. Insertion never replaces or clears the queue.
    public Task PlayVideoAsync(string videoId, CancellationToken ct)
    {
        if (!ValidVideo(videoId)) throw new LibraryException("STALE_MEDIA");
        return RunAsync(async (auth, _, token) =>
        {
            var queue = await ReadQueueAsync(auth, token).ConfigureAwait(false);
            var track = queue.Tracks.Find(t => t.VideoId == videoId && t.Current)
                ?? queue.Tracks.Find(t => t.VideoId == videoId);
            if (track == null)
            {
                await SendAsync(auth.Port, auth.Token, HttpMethod.Post, QueuePath, token,
                    new { videoId, insertPosition = "INSERT_AFTER_CURRENT_VIDEO" }).ConfigureAwait(false);
                for (int i = 0; i < 10 && track == null; i++)
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    queue = await ReadQueueAsync(auth, token).ConfigureAwait(false);
                    track = queue.Tracks.Find(t => t.VideoId == videoId);
                }
                if (track == null) throw new LibraryException("FAILED",
                    "播放器尚未加入这首歌。请先在 YouTube Music 打开一首歌，再检查队列。");
            }
            await SelectAsync(auth, track, token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    private async Task SelectAsync(Credentials auth, Item item, CancellationToken ct)
    {
        if (!item.Current)
        {
            await SendAsync(auth.Port, auth.Token, HttpMethod.Patch, QueuePath, ct,
                new { index = item.Index }).ConfigureAwait(false);
            // SET_INDEX is asynchronous. Do not start playback on the old item
            // just because the HTTP endpoint acknowledged dispatch with 204.
            bool selected = false;
            for (int i = 0; i < 8 && !selected; i++)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                var queue = await ReadQueueAsync(auth, ct).ConfigureAwait(false);
                var live = queue.Tracks.Find(t => t.Index == item.Index);
                if (live?.VideoId != item.VideoId) throw new LibraryException("STALE_MEDIA");
                selected = live.Current;
            }
            if (!selected) throw new LibraryException("FAILED", "YouTube Music 尚未切换到所选曲目。");
        }
        await SendAsync(auth.Port, auth.Token, HttpMethod.Post, "/api/v1/play", ct).ConfigureAwait(false);
        for (int i = 0; i < 10; i++)
        {
            var song = await SendAsync(auth.Port, auth.Token, HttpMethod.Get, SongPath, ct).ConfigureAwait(false);
            if (Field(song, "videoId") == item.VideoId &&
                Property(song, "isPaused").ValueKind != JsonValueKind.True) return;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        throw new LibraryException("FAILED", "播放器尚未确认播放，请检查 YouTube Music 的播放状态。");
    }

    private async Task<Playlist> ReadQueueAsync(Credentials auth, CancellationToken ct)
    {
        var data = await SendAsync(auth.Port, auth.Token, HttpMethod.Get, QueuePath, ct).ConfigureAwait(false);
        var items = Property(data, "items");
        if (items.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return new([], false);
        if (items.ValueKind != JsonValueKind.Array) throw new LibraryException("UNSUPPORTED");
        var tracks = new List<Item>();
        int index = -1;
        foreach (var row in items.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            index++; // The native API counts non-song rows in the index.
            var renderer = Property(row, "playlistPanelVideoRenderer");
            if (renderer.ValueKind != JsonValueKind.Object)
                renderer = Property(Property(Property(row, "playlistPanelVideoWrapperRenderer"),
                    "primaryRenderer"), "playlistPanelVideoRenderer");
            string? video = Field(renderer, "videoId");
            if (!ValidVideo(video) || Property(renderer, "unplayable").ValueKind == JsonValueKind.True)
                continue;
            string? title = Text(Property(renderer, "title"));
            if (string.IsNullOrWhiteSpace(title)) continue;
            string? artist = Text(Property(renderer, "shortBylineText")) ?? Text(Property(renderer, "longBylineText"));
            tracks.Add(new(index, video!, title, artist, Property(renderer, "selected").ValueKind == JsonValueKind.True));
        }
        return new(tracks, tracks.Count != items.GetArrayLength() || Field(data, "continuation") is { Length: > 0 });
    }

    private static JsonElement Property(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    private static string? Field(JsonElement obj, string key) =>
        Property(obj, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string? Text(JsonElement label)
    {
        var text = new StringBuilder();
        if (Property(label, "runs") is { ValueKind: JsonValueKind.Array } runs)
        {
            foreach (var run in runs.EnumerateArray())
            {
                text.Append(Field(run, "text"));
                if (text.Length >= 512) break;
            }
        }
        if (text.Length == 0) text.Append(Field(label, "simpleText"));
        string value = text.ToString(0, Math.Min(text.Length, 512)).Trim();
        return value.Length == 0 ? null : value;
    }

    private async Task<T> RunAsync<T>(Func<Credentials, CancellationToken, CancellationToken, Task<T>> run,
        CancellationToken ct, CancellationToken? expected = null)
    {
        ct.ThrowIfCancellationRequested();
        Credentials auth;
        CancellationToken session;
        lock (_gate)
        {
            auth = _credentials ?? throw new LibraryException("AUTH_REQUIRED", LinkHint);
            session = _session.Token;
            if (expected != null && expected.Value != session) throw new LibraryException("STALE_MEDIA");
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, session);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            await _serial.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                await RequireAuthModeAsync(auth.Port, deadline.Token).ConfigureAwait(false);
                var result = await run(auth, session, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                return result;
            }
            finally { _serial.Release(); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LibraryException(session.IsCancellationRequested ? "AUTH_REQUIRED" : "TIMEOUT");
        }
        catch (LibraryException ex) when (ex.Code == "AUTH_REQUIRED")
        {
            Reset(auth, false);
            throw new LibraryException("AUTH_REQUIRED", LinkHint);
        }
    }

    private async Task<JsonElement> SendAsync(int port, string? bearer, HttpMethod method, string path,
        CancellationToken ct, object? json = null, bool consent = false)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(consent ? 90 : 4));
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (json != null) request.Content = JsonContent.Create(json);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new LibraryException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "AUTH_REQUIRED", HttpStatusCode.Forbidden => "DENIED",
                    HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => "UNSUPPORTED",
                    HttpStatusCode.TooManyRequests => "RATE_LIMIT", _ => "FAILED"
                });
            if (response.StatusCode == HttpStatusCode.NoContent || (bearer == null && !consent)) return default;
            int limit = consent ? 16_384 : path == QueuePath ? 16 * 1024 * 1024 : 512 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new LibraryException("FAILED");
            await response.Content.LoadIntoBufferAsync(limit, deadline.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<JsonElement>(bytes, new JsonSerializerOptions { MaxDepth = 96 });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LibraryException("TIMEOUT"); }
        catch (HttpRequestException ex) when (ex.GetBaseException() is LibraryException error) { throw error; }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new LibraryException("OFFLINE", "请打开 YouTube Music，并检查 API Server 是否已启用及端口是否正确。");
        }
        catch (JsonException) { throw new LibraryException("FAILED"); }
    }

    private void Reset(Credentials? expected, bool dispose)
    {
        CancellationTokenSource? old = null;
        try
        {
            lock (_gate)
            {
                if (_disposed || (expected != null && !ReferenceEquals(expected, _credentials))) return;
                _disposed = dispose;
                _credentials = null;
                old = _session;
                if (!dispose)
                {
                    _session = new();
                    _store.Remove();
                }
            }
        }
        finally { old?.Cancel(); old?.Dispose(); }
    }

    public void Disconnect() => Reset(null, false);

    public void Dispose()
    {
        Reset(null, true);
        if (_ownsClient) _http.Dispose();
    }
}
