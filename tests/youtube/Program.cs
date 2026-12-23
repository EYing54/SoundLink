using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SoundLink.Providers;

var tests = new (string Name, Func<Task> Test)[]
{
    ("Require consent, random identifiers, verified token and stored session", Authorize),
    ("Reject disabled authorization, declined prompts and malformed tokens", Denials),
    ("Queue parses direct and wrapped renderers, preserving the real indices", Queue),
    ("Pagination and empty queue preserve player state", Paging),
    ("Reject stale indices before any write", Stale),
    ("A 204 without an actual selection never triggers play", NotSelected),
    ("A saved song uses the existing queue entry where possible", Existing),
    ("A saved song can be inserted after the current item without clearing", Insert),
    ("Only legal video IDs can be inserted", Validation),
    ("Disconnect cancels in-flight reads and invalidates callbacks", Revocation),
    ("Reconnecting invalidates handles from the previous account", Reconnect),
    ("External authorization loss deletes stale credentials", RejectedToken),
    ("An undeletable plugin grant stays disabled across restarts and can be cleared", RemovalRetry),
    ("Network failures and redirects do not disclose response text", Errors),
    ("Cancel while the consent dialog is open", CancelAuth),
    ("Loopback connection and listener must belong to the same PID", Loopback)
};
foreach (var test in tests)
{
    await test.Test().WaitAsync(TimeSpan.FromSeconds(5));
    Console.WriteLine("PASS " + test.Name);
}
Console.WriteLine($"Passed {tests.Length}/{tests.Length} YouTube Music checks.");

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}");
}

static async Task Throws(string expected, Func<Task> run)
{
    try { await run(); }
    catch (LibraryException error)
    {
        Equal(expected, error.Code);
        Equal(false, error.Message.Contains("private"));
        Equal(false, error.Hint?.Contains("private") == true);
        return;
    }
    throw new Exception("Expected " + expected);
}

static async Task Authorize()
{
    using var f = new Fixture();
    await Throws("AUTH_REQUIRED", () => f.Library.QueueAsync(default));
    try
    {
        await f.Library.PlayVideoAsync("123456789-_", default);
        throw new Exception("No desktop authorization");
    }
    catch (LibraryException ex)
    {
        Equal("AUTH_REQUIRED", ex.Code);
        Equal(true, ex.Hint?.Contains("API Server"));
    }
    await Throws("DENIED", () => f.Library.ConnectAsync(0, default));
    Equal(0, f.Server.Calls);
    await f.Connect();
    Equal(true, f.Library.Connected);
    Equal(26539, f.Library.Port);
    Equal(true, f.Store.Saved != null);
    var first = f.Server.ClientName;
    Equal(true, first.StartsWith("SoundLink-"));
    Equal(42, first.Length);
    f.Library.Dispose();
    using var other = new YouTubeLibrary(f.Store, f.Http);
    Equal(true, other.Connected);
    Equal(26539, other.Port);
    await other.QueueAsync(default);
    await other.ConnectAsync(26539, default);
    Equal(false, first == f.Server.ClientName);
    other.Disconnect();
    Equal(null, f.Store.Saved);
}

static async Task Denials()
{
    using var f = new Fixture();
    f.Server.RequireAuth = false;
    await Throws("DENIED", f.Connect);
    Equal("", f.Server.ClientName);
    f.Server.RequireAuth = true;
    f.Server.Declined = true;
    await Throws("DENIED", f.Connect);
    f.Server.Declined = false;
    f.Server.MalformedToken = true;
    await Throws("AUTH_REQUIRED", f.Connect);
    Equal(null, f.Store.Saved);
    Equal(false, f.Library.Connected);
}

static async Task Queue()
{
    using var f = new Fixture();
    await f.Connect();
    var page = await f.Library.QueueAsync(default);
    Equal(2, page.Items.Count);
    Equal("夜航", page.Items[0].Title);
    Equal("南岸 & 北岸", page.Items[0].Artist);
    Equal(true, page.Items[0].Current);
    Equal("终点", page.Items[1].Title);
    Equal(false, page.Items[1].Current);
    Equal(true, page.Hint != null);
    await page.Items[1].Play!(default);
    Equal("select:2,play", f.Server.Writes);
    Equal(2, f.Server.Index);
    await Throws("UNSUPPORTED", () => f.Library.PlaylistsAsync(default));
}

static async Task Paging()
{
    using var f = new Fixture();
    await f.Connect();
    f.Server.Empty = true;
    Equal(0, (await f.Library.QueueAsync(default)).Items.Count);
    f.Server.Empty = false;
    f.Server.Extra = 51;
    var page = await f.Library.QueueAsync(default);
    Equal(50, page.Items.Count);
    var more = await page.More!(default);
    Equal(3, more.Items.Count);
    Equal(null, more.More);
    Equal("", f.Server.Writes);
}

static async Task Stale()
{
    using var f = new Fixture();
    await f.Connect();
    var page = await f.Library.QueueAsync(default);
    f.Server.Second = "ABCDEFGHIJ1";
    await Throws("STALE_MEDIA", () => page.Items[1].Play!(default));
    Equal("", f.Server.Writes);
}

static async Task NotSelected()
{
    using var f = new Fixture();
    await f.Connect();
    f.Server.IgnorePatch = true;
    var page = await f.Library.QueueAsync(default);
    await Throws("FAILED", () => page.Items[1].Play!(default));
    Equal("select:2", f.Server.Writes);
}

static async Task Existing()
{
    using var f = new Fixture();
    await f.Connect();
    await f.Library.PlayVideoAsync(f.Server.Second, default);
    Equal("select:2,play", f.Server.Writes);
}

static async Task Insert()
{
    using var f = new Fixture();
    await f.Connect();
    await f.Library.PlayVideoAsync("123456789-_", default);
    Equal("insert,select:1,play", f.Server.Writes);
    Equal("123456789-_", f.Server.Added);
    Equal(3, (await f.Library.QueueAsync(default)).Items.Count);
}

static async Task Validation()
{
    using var f = new Fixture();
    await f.Connect();
    int calls = f.Server.Calls;
    foreach (string value in new[] { "/", "x", "1234567890:", "1234567890汉", "123456789012", "../../admin" })
        await Throws("STALE_MEDIA", () => f.Library.PlayVideoAsync(value, default));
    Equal(calls, f.Server.Calls);
}

static async Task Revocation()
{
    using var f = new Fixture();
    await f.Connect();
    var page = await f.Library.QueueAsync(default);
    f.Server.BlockQueue = true;
    var pending = page.Items[1].Play!(default);
    await f.Server.Waiting.Task;
    f.Library.Disconnect();
    await Throws("AUTH_REQUIRED", () => pending);
    await Throws("AUTH_REQUIRED", () => page.Items[0].Play!(default));
    Equal("", f.Server.Writes);
    Equal(false, f.Library.Connected);
}

static async Task Reconnect()
{
    using var f = new Fixture();
    await f.Connect();
    var old = await f.Library.QueueAsync(default);
    await f.Connect();
    await Throws("STALE_MEDIA", () => old.Items[0].Play!(default));
    Equal("", f.Server.Writes);
}

static async Task RejectedToken()
{
    using var f = new Fixture();
    await f.Connect();
    f.Server.Error = HttpStatusCode.Unauthorized;
    await Throws("AUTH_REQUIRED", () => f.Library.QueueAsync(default));
    Equal(false, f.Library.Connected);
    Equal(null, f.Store.Saved);
}

static async Task RemovalRetry()
{
    using var f = new Fixture();
    await f.Connect();
    var old = f.Library.Authorization;
    f.Store.ReadOnly = true;
    f.Server.Error = HttpStatusCode.Unauthorized;
    await Throws("AUTH_REQUIRED", () => f.Library.QueueAsync(default));
    Equal(false, f.Library.Connected);
    Equal(true, old.IsCancellationRequested);
    Equal(RemovalState.Pending, f.Library.Removal);
    using var restarted = new YouTubeLibrary(f.Store, f.Http);
    Equal(false, restarted.Connected);
    Equal(RemovalState.Pending, restarted.Removal);
    f.Store.ReadOnly = false;
    restarted.Disconnect();
    Equal(null, f.Store.Saved);
    Equal(RemovalState.None, restarted.Removal);
    f.Server.Error = null;
    await restarted.ConnectAsync(26539, default);
    Equal(true, restarted.Connected);
}

static async Task Errors()
{
    using var f = new Fixture();
    await f.Connect();
    foreach (var (code, expected) in new[] { (302, "FAILED"), (403, "DENIED"), (404, "UNSUPPORTED"),
        (429, "RATE_LIMIT"), (500, "FAILED") })
    {
        f.Server.Error = (HttpStatusCode)code;
        await Throws(expected, () => f.Library.QueueAsync(default));
    }
    f.Server.Error = null;
    f.Server.ReturnBadJson = true;
    await Throws("FAILED", () => f.Library.QueueAsync(default));
    Equal("", f.Server.Writes);
}

static async Task CancelAuth()
{
    using var f = new Fixture();
    f.Server.BlockAuth = true;
    using var ct = new CancellationTokenSource();
    var pending = f.Library.ConnectAsync(26539, ct.Token);
    await f.Server.Waiting.Task;
    ct.Cancel();
    try { await pending; throw new Exception("Consent not cancelled"); }
    catch (OperationCanceledException) { }
    Equal(null, f.Store.Saved);
}

static Task Loopback()
{
    var data = new byte[52];
    data[0] = 2;
    void Row(int start, int state, int pid)
    {
        data[start] = (byte)state;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(start + 4), 0x7f000001);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + 8), 26538);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(start + 12), 0x7f000001);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + 16), 55555);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(start + 20), pid);
    }
    Row(4, 2, 1234);
    Row(28, 5, 1234);
    Equal(1234, YouTubeLoopback.Owner(data, 26538, 55555));
    Equal(0, YouTubeLoopback.Owner(data, 26538, 55556));
    Equal(0, YouTubeLoopback.Owner(data[..51], 26538, 55555));
    Row(4, 2, 5678);
    Equal(0, YouTubeLoopback.Owner(data, 26538, 55555));
    Row(4, 2, 1234);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0);
    Equal(0, YouTubeLoopback.Owner(data, 26538, 55555));
    return Task.CompletedTask;
}

sealed class Fixture : IDisposable
{
    public readonly FakeServer Server = new();
    public readonly MemoryStore Store = new();
    public readonly HttpClient Http;
    public readonly YouTubeLibrary Library;
    public Fixture() { Http = new HttpClient(Server); Library = new YouTubeLibrary(Store, Http); }
    public Task Connect() => Library.ConnectAsync(26539, default);
    public void Dispose() { Library.Dispose(); Http.Dispose(); }
}

sealed class MemoryStore : ILibraryStore
{
    public string? Saved;
    public bool ReadOnly, Marked;
    public bool HasRemovalMarker(string name) => Marked;
    public void SetRemovalMarker(string name, bool pending) => Marked = pending;
    public string? Read(string name) => name == "youtube" ? Saved : throw new Exception();
    public void Write(string name, string? value)
    {
        if (name != "youtube") throw new Exception();
        if (ReadOnly) throw new UnauthorizedAccessException();
        Saved = value;
    }
}

sealed class FakeServer : HttpMessageHandler
{
    public bool RequireAuth = true, Declined, MalformedToken, Empty, IgnorePatch, BlockQueue, BlockAuth, ReturnBadJson;
    public string ClientName = "", Second = "abc1234_xyz";
    public string? Added;
    public int Index, Extra, Calls;
    public readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public HttpStatusCode? Error;
    private readonly List<string> _writes = [];
    public string Writes => string.Join(",", _writes);
    private const string First = "abcdefghijk";

    private static HttpResponseMessage Json(object payload) => new() { Content = JsonContent.Create(payload) };
    private static HttpResponseMessage EmptyResponse() => new(HttpStatusCode.NoContent);
    private async Task Block(CancellationToken ct) { Waiting.SetResult(); await Task.Delay(-1, ct); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        var url = request.RequestUri!;
        if (url.Scheme != "http" || url.Host != "127.0.0.1" || url.Port != 26539 ||
            request.Headers.Contains("Cookie") || url.Query.Length > 0) throw new Exception("Unsafe request");
        var auth = request.Headers.Authorization;
        if (url.AbsolutePath.StartsWith("/auth/") && request.Method == HttpMethod.Post)
        {
            if (auth != null) throw new Exception("Unexpected credentials");
            ClientName = url.AbsolutePath[6..];
            if (BlockAuth) await Block(ct);
            if (Declined) return new(HttpStatusCode.Forbidden);
            return Json(new { accessToken = MalformedToken ? "invalid\r\n" : "sample.bearer.value" });
        }
        if (auth == null)
        {
            if (url.AbsolutePath != "/api/v1/song" || request.Method != HttpMethod.Get) throw new Exception();
            return RequireAuth ? new(HttpStatusCode.Unauthorized) : EmptyResponse();
        }
        if (auth.ToString() != "Bearer sample.bearer.value") throw new Exception();
        if (Error is { } error) return new(error) { Content = new StringContent("private upstream details") };
        if (ReturnBadJson) return new() { Content = new StringContent("{private") };
        switch ((request.Method.Method, url.AbsolutePath))
        {
            case ("GET", "/api/v1/song"):
                return Json(new { videoId = Index == 0 ? First : Index == 1 ? Added : Second, isPaused = false });
            case ("GET", "/api/v1/queue"):
                if (BlockQueue) await Block(ct);
                if (Empty) return EmptyResponse();
                var rows = new List<object>
                {
                    new { playlistPanelVideoRenderer = new { videoId = First,
                        title = new { runs = new[] { new { text = "夜" }, new { text = "航" } } },
                        shortBylineText = new { runs = new[] { new { text = "南岸" }, new { text = " & 北岸" } } },
                        selected = Index == 0 } },
                    Added == null ? new { unsupportedRow = true } : new { playlistPanelVideoRenderer = new
                        { videoId = Added, title = new { simpleText = "新歌" }, selected = Index == 1 } },
                    new { playlistPanelVideoWrapperRenderer = new { primaryRenderer = new
                        { playlistPanelVideoRenderer = new { videoId = Second, selected = Index == 2,
                            title = new { simpleText = "终点" } } } } }
                };
                for (int i = 0; i < Extra; i++) rows.Add(rows[2]);
                return Json(new { items = rows });
            case ("PATCH", "/api/v1/queue"):
                int index = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("index").GetInt32();
                _writes.Add("select:" + index);
                if (!IgnorePatch) Index = index;
                return EmptyResponse();
            case ("POST", "/api/v1/queue"):
                var data = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if (data.GetProperty("insertPosition").GetString() != "INSERT_AFTER_CURRENT_VIDEO") throw new Exception();
                Added = data.GetProperty("videoId").GetString();
                _writes.Add("insert");
                return EmptyResponse();
            case ("POST", "/api/v1/play"):
                _writes.Add("play");
                return EmptyResponse();
            default: throw new Exception("Unexpected or destructive action");
        }
    }
}
