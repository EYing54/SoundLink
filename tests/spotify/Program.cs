using Microsoft.AspNetCore.WebUtilities;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SoundLink.Providers;

const string clientId = "00000000000000000000000000000000";
const string lists = "me/playlists?limit=50&offset=";
const string items = "playlists/abc/items?limit=";
const string types = "&additional_types=track,episode";
const string player = "me/player";
const string play = "me/player/play?device_id=local123";
var ct = CancellationToken.None;
int checks = 0;

void Check(string label, bool good)
{
    if (!good) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
    checks++;
}

async Task Error(string code, Func<Task> run)
{
    try { await run(); }
    catch (LibraryException ex)
    {
        Check("handled " + code, code == ex.Code && !ex.ToString().Contains("server-secret") &&
            ex.Hint?.Contains("server-secret") != true);
        return;
    }
    throw new InvalidOperationException("Expected " + code);
}

var store = new MemoryStore();
var web = new MockService();
using var http = new HttpClient(web);
var browser = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
using var spotify = new SpotifyLibrary(store, http, url => browser.SetResult(url));
Check("no access until authorized", !spotify.Connected && spotify.ClientId == null);
await Error("AUTH_REQUIRED", () => spotify.QueueAsync(ct));
await Error("DENIED", () => spotify.ConnectAsync("bad id", ct));
var grant = new { access_token = "initial", refresh_token = "saved", expires_in = 3600, token_type = "Bearer",
    scope = SpotifyLogin.Scopes };
web.Token(grant);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
var connected = spotify.ConnectAsync(clientId, timeout.Token);
async Task<Uri> RequestedLogin(Task pending)
{
    var ready = await Task.WhenAny(browser.Task, pending);
    if (ready == pending) await pending;
    return await browser.Task;
}

var authorize = await RequestedLogin(connected);
var argsMap = QueryHelpers.ParseQuery(authorize.Query);
Check("authorization goes to accounts.spotify.com", authorize.GetLeftPart(UriPartial.Path) ==
    "https://accounts.spotify.com/authorize" && argsMap["client_id"] == clientId);
Check("PKCE scopes only", argsMap["scope"] == SpotifyLogin.Scopes && !argsMap.ContainsKey("client_secret")
    && argsMap["code_challenge_method"] == "S256" && argsMap["state"].ToString().Length >= 43);
const string callback = "http://127.0.0.1:43819/callback";
Check("exact registered callback", argsMap["redirect_uri"] == callback);
var state = argsMap["state"].ToString();
using var local = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
foreach (string invalid in new[] { "?state=invalid&code=bad", $"?state={state}&code=x&code=y",
    $"?state={state}&code=x&error=denied", $"?state={state}&state={state}&code=x" })
{
    using var rejected = await local.GetAsync(callback + invalid);
    Check("invalid callback rejected", rejected.StatusCode == HttpStatusCode.BadRequest && !connected.IsCompleted);
}
using (var accepted = await local.GetAsync(callback + "?code=synthetic-code&state=" + state))
{
    Check("callback never echoes authorization code", accepted.IsSuccessStatusCode &&
        accepted.Headers.CacheControl?.NoStore == true && !(await accepted.Content.ReadAsStringAsync()).Contains("synthetic-code"));
}
await connected;
var form = QueryHelpers.ParseQuery(web.LastBody);
var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())))
    .TrimEnd('=').Replace('+','-').Replace('/','_');
Check("PKCE verifier bound to code exchange", argsMap["code_challenge"] == challenge &&
    form["code"] == "synthetic-code" && form["client_id"] == clientId && form["redirect_uri"] == callback &&
    form["grant_type"] == "authorization_code" && !form.ContainsKey("client_secret"));
Check("credentials persisted only in the test store", spotify.Connected && spotify.ClientId == clientId &&
    store.Value != null && !store.Value.Contains("synthetic-code"));
var seed = store.Value;
browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
var refused = spotify.ConnectAsync(clientId, timeout.Token);
var refusal = QueryHelpers.ParseQuery((await RequestedLogin(refused)).Query);
using (var result = await local.GetAsync(callback + "?error=access_denied&state=" + refusal["state"]))
    Check("cancelled sign-in uses independent state", result.IsSuccessStatusCode && refusal["state"] != state);
await Error("DENIED", () => refused);
Check("failed new login did not erase old account", store.Value == seed);

object Track(string id) => new { type = "track", name = "曲目 " + id, artists = new[] { new { name = "歌手" } },
    uri = "spotify:track:" + id };
object Device(bool active = true, bool restricted = false, bool privacy = false, string? name = null, string id = "local123") =>
    new { name = name ?? Environment.MachineName, id, type = "computer", is_active = active, is_restricted = restricted,
        is_private_session = privacy };
object Playback(object? device = null, bool interrupt = false) =>
    new { item = Track("a"), device = device ?? Device(), actions = new { disallows = new { interrupting_playback = interrupt } } };
void ActiveDevices(params object[] matches) => web.Api(player + "/devices", new { devices = matches });

web.Api(lists + 0, new { items = new[] { new { id = "abc", name = "我的歌单", owner = new { display_name = "我" } } },
    next = "https://untrusted.invalid/never-follow" });
var playlists = await spotify.PlaylistsAsync(ct);
Check("playlist offers separate browse and play actions", playlists.Items.Single() is
    { Title: "我的歌单", Artist: "我", Play: not null, Open: not null });
var playList = playlists.Items.Single().Play!;
ActiveDevices(Device());
web.Api(player, Playback());
web.Put(play);
await playList(ct);
using (var body = JsonDocument.Parse(web.LastBody))
    Check("whole playlist starts by context without listing or truncating tracks",
        body.RootElement.EnumerateObject().Single().Name == "context_uri" &&
        body.RootElement.GetProperty("context_uri").GetString() == "spotify:playlist:abc");
ActiveDevices(Device(), Device(id: "another"));
await Error("NO_DEVICE", () => playList(ct));
ActiveDevices(Device());
web.Api(player, Playback(interrupt: true));
await Error("DENIED", () => playList(ct));
web.Api(lists + 1, new { offset = 1, items = Array.Empty<object>() });
var end = await playlists.More!(ct);
Check("next links stay on Spotify", end.More == null && end.Items.Count == 0);
var open = playlists.Items.Single().Open!;
web.Api(items + "50&offset=0" + types, new { items = new object?[] { null, new { item = Track("a") },
    new { item = Track("a"), is_local = true }, new { item = new { type = "episode", name = "播客" } },
    new { item = new { type = "track", name = "屏蔽", is_playable = false, uri = "spotify:track:b" } } },
    next = "https://untrusted.invalid" });
var first = await open(ct);
Check("unavailable, local, episode and restricted rows keep their offsets", first.Items.Count == 5 &&
    first.Items.Count(row => row.Play != null) == 1 && first.Items[1].Title == "曲目 a" && first.Items[1].Artist == "歌手");
web.Api(items + "50&offset=5" + types, new { offset = 5, items = new[] { new { track = Track("a") } } });
var second = await first.More!(ct);
var occurrence = second.Items.Single().Play!;
web.Api(items + "1&offset=5" + types, new { items = new[] { new { item = Track("b") } } });
await Error("STALE_MEDIA", () => occurrence(ct));
void Recheck() => web.Api(items + "1&offset=5" + types, new { items = new[] { new { item = Track("a") } } });
Recheck();
ActiveDevices(Device());
web.Api(player, Playback());
web.Put(play);
await occurrence(ct);
using (var body = JsonDocument.Parse(web.LastBody))
    Check("duplicate plays by its absolute playlist offset on the local device",
        body.RootElement.GetProperty("context_uri").GetString() == "spotify:playlist:abc" &&
        body.RootElement.GetProperty("offset").GetProperty("position").GetInt32() == 5);
web.Api(items + "50&offset=0" + types, new { }, 404);
await Error("UNSUPPORTED", () => open(ct));

var queue = new { currently_playing = Track("a"), queue = new object[] { Track("a"), Track("b"), Track("b"),
    new { type = "episode", name = "其他" }, Track("c") } };
web.Api(player, Playback());
web.Api(player + "/queue", queue);
var visible = await spotify.QueueAsync(ct);
Check("current plus true queue, repetitions preserved", visible.Items.Count == 6 && visible.Items[0].Current &&
    !visible.Items[1].Current && visible.Items[1].Title == visible.Items[0].Title && visible.Items[4].Play == null);
var queued = visible.Items[3].Play!;
web.Api(player + "/queue", new { currently_playing = Track("a"), queue = new[] { Track("c") } });
await Error("STALE_MEDIA", () => queued(ct));
web.Api(player + "/queue", queue);
ActiveDevices(Device());
web.Api(player, Playback());
web.Put(play);
await queued(ct);
using (var body = JsonDocument.Parse(web.LastBody))
    Check("second duplicate starts the playable suffix only", body.RootElement.GetProperty("uris")
        .EnumerateArray().Select(s => s.GetString()).SequenceEqual(["spotify:track:b", "spotify:track:c"]));
web.Api(player, Playback(Device(name: "other-device")));
await Error("NO_DEVICE", () => spotify.QueueAsync(ct));
web.Api(player, new { }, 204);
await Error("NO_DEVICE", () => spotify.QueueAsync(ct));
web.Api(player, Playback(Device(privacy: true)));
await Error("DENIED", () => spotify.QueueAsync(ct));
Recheck();
ActiveDevices(Device(), Device(id: "another"));
await Error("NO_DEVICE", () => occurrence(ct));
Recheck();
ActiveDevices(Device(active: false));
await Error("NO_DEVICE", () => occurrence(ct));
Recheck();
ActiveDevices(Device(restricted: true));
await Error("DENIED", () => occurrence(ct));
Recheck();
ActiveDevices(Device());
web.Api(player, Playback(Device(id: "changed")));
await Error("NO_DEVICE", () => occurrence(ct));
Recheck();
ActiveDevices(Device());
web.Api(player, Playback(interrupt: true));
await Error("DENIED", () => occurrence(ct));
Recheck();
ActiveDevices(Device());
web.Api(player, Playback());
web.Put(play, 403, new { error = new { reason = "PREMIUM_REQUIRED", message = "server-secret" } });
await Error("PREMIUM", () => occurrence(ct));
web.Api(lists + 0, new { error = new { message = "server-secret" } }, 403);
await Error("DENIED", () => spotify.PlaylistsAsync(ct));
var empty = new { items = Array.Empty<object>() };
web.Api(lists + 0, new { }, 401);
web.Token(new { token_type = "Bearer", expires_in = 3600, access_token = "new-access" });
web.Api(lists + 0, empty);
await spotify.PlaylistsAsync(ct);
Check("401 refreshed once without a secret and retained prior refresh token",
    web.Authorization == "Bearer new-access" && store.Value!.Contains("saved") &&
    !web.LastTokenBody.Contains("client_secret") && web.LastTokenBody.Contains("refresh_token=saved"));
web.Api(lists + 0, new { }, 401);
web.Token(new { token_type = "Bearer", expires_in = 3600, access_token = "newest", refresh_token = "rotated" });
web.Api(lists + 0, empty);
await spotify.PlaylistsAsync(ct);
Check("rotated refresh token stored", store.Value!.Contains("rotated") && !store.Value.Contains("saved"));
web.Api(lists + 0, new { }, 401);
web.Token(new { error = "invalid_client" }, 400);
await Error("DENIED", () => spotify.PlaylistsAsync(ct));
Check("invalid client keeps existing tokens", spotify.Connected);
web.Api(lists + 0, new { }, 401);
web.Token(new { error = "invalid_grant" }, 400);
await Error("AUTH_REQUIRED", () => spotify.PlaylistsAsync(ct));
Check("revoked token erased", !spotify.Connected && store.Value == null);
async Task NewLogin(object response)
{
    browser = new(TaskCreationOptions.RunContinuationsAsynchronously);
    web.Token(response);
    var pending = spotify.ConnectAsync(clientId, timeout.Token);
    var query = QueryHelpers.ParseQuery((await RequestedLogin(pending)).Query);
    using var result = await local.GetAsync(callback + "?code=second-grant&state=" + query["state"]);
    await pending;
}
await Error("DENIED", () => NewLogin(new { access_token = "partial", refresh_token = "test",
    expires_in = 3600, token_type = "Bearer", scope = "playlist-read-private" }));
Check("partial scope grant was not persisted", !spotify.Connected && store.Value == null);
await NewLogin(grant);
await Error("STALE_MEDIA", () => playList(ct));
await Error("STALE_MEDIA", () => queued(ct));
await Error("STALE_MEDIA", () => open(ct));
await Error("STALE_MEDIA", () => playlists.More!(ct));
spotify.Disconnect();
store.Value = seed;
using (var retry = new SpotifyLibrary(store, http))
{
    web.Api(lists + 0, new { }, 401);
    web.Token(grant);
    web.Api(lists + 0, new { }, 401);
    await Error("AUTH_REQUIRED", () => retry.PlaylistsAsync(ct));
    Check("second 401 stops and forgets authorization", !retry.Connected);
}
store.Value = seed;
using (var limited = new SpotifyLibrary(store, http))
{
    web.Api(lists + 0, new { }, 429);
    await Error("RATE_LIMIT", () => limited.PlaylistsAsync(ct));
    await Error("RATE_LIMIT", () => limited.PlaylistsAsync(ct));
    Check("backoff avoids follow-up requests without dropping tokens", limited.Connected);
    limited.Disconnect();
    Check("disconnect clears store", store.Value == null && !limited.Connected);
}
store.Value = seed;
using (var reload = new SpotifyLibrary(store, http))
{
    Check("reconnect from store", reload.Connected);
    try { await reload.QueueAsync(new CancellationToken(true)); throw new Exception("not cancelled"); }
    catch (OperationCanceledException) { Check("already-cancelled requests stay offline", true); }
    web.Api(lists + 0, new { }, 503);
    await Error("OFFLINE", () => reload.PlaylistsAsync(ct));
    Check("service failures preserve account", reload.Connected);
}
Check("all requests targeted the expected route and method", web.Complete);
var expired = System.Text.Json.Nodes.JsonNode.Parse(seed!)!;
expired["Expiry"] = DateTimeOffset.UtcNow.AddSeconds(-1);
store.Value = expired.ToJsonString();
using (var reload = new SpotifyLibrary(store, http))
{
    web.Token(new { }, 503);
    await Error("OFFLINE", () => reload.PlaylistsAsync(ct));
    Check("transient refresh failure keeps credentials", reload.Connected && store.Value != null);
    web.Token(grant);
    web.Api(lists + 0, empty);
    await reload.PlaylistsAsync(ct);
    Check("expired token refreshed before a request", web.Complete && web.Authorization == "Bearer initial");
    web.Api(lists + 0, empty);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    web.Hold = started;
    var running = reload.PlaylistsAsync(ct);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(1));
    var waiting = reload.QueueAsync(ct);
    reload.Disconnect();
    await Error("AUTH_REQUIRED", () => running);
    await Error("AUTH_REQUIRED", () => waiting);
    Check("disconnect cancels active and queued work", web.Complete && !reload.Connected && store.Value == null);
}
store.Value = seed;
store.FailDelete = true;
using (var locked = new SpotifyLibrary(store, http))
{
    var account = locked.Authorization;
    locked.Disconnect();
    Check("failed deletion immediately revokes authorization and leaves a marker",
        account.IsCancellationRequested && !locked.Connected && locked.Removal == RemovalState.Pending &&
        store.Marked && store.Value == seed);
}
using (var restarted = new SpotifyLibrary(store, http))
{
    Check("restart ignores a marked grant", !restarted.Connected && restarted.Removal == RemovalState.Pending);
    await Error("AUTH_REQUIRED", () => restarted.QueueAsync(ct));
    store.FailDelete = false;
    restarted.Disconnect();
    Check("retry deletes grant before marker", store.Value == null && !store.Marked &&
        restarted.Removal == RemovalState.None);
}
Console.WriteLine($"Passed {checks} Spotify checks (synthetic data and real loopback callback).");

sealed class MemoryStore : ILibraryStore
{
    internal string? Value;
    internal bool FailDelete, Marked;
    public bool HasRemovalMarker(string name) => Marked;
    public void SetRemovalMarker(string name, bool pending)
    {
        if (!pending && Value != null) throw new Exception("Marker removed before grant");
        Marked = pending;
    }
    public string? Read(string name) => name == "spotify" ? Value : throw new InvalidOperationException();
    public void Write(string name, string? value)
    {
        if (name != "spotify") throw new InvalidOperationException();
        if (value == null && FailDelete) throw new IOException("file locked");
        Value = value;
    }
}

sealed class MockService : HttpMessageHandler
{
    internal TaskCompletionSource? Hold;
    private readonly Queue<(string Url, HttpMethod Method, object Data, int Status)> _steps = new();
    internal string LastBody = "", LastTokenBody = "", Authorization = "";
    private bool _unexpected;
    internal bool Complete => !_unexpected && _steps.Count == 0;
    internal void Api(string path, object data, int status = 200) =>
        _steps.Enqueue(("https://api.spotify.com/v1/" + path, HttpMethod.Get, data, status));
    internal void Put(string path, int status = 204, object? data = null) =>
        _steps.Enqueue(("https://api.spotify.com/v1/" + path, HttpMethod.Put, data ?? new { }, status));
    internal void Token(object data, int status = 200) =>
        _steps.Enqueue(("https://accounts.spotify.com/api/token", HttpMethod.Post, data, status));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!_steps.TryDequeue(out var step) || request.RequestUri?.AbsoluteUri != step.Url || request.Method != step.Method ||
            (request.Headers.Authorization?.Scheme == "Bearer") != (request.Method != HttpMethod.Post))
        {
            _unexpected = true;
            throw new InvalidOperationException("Unexpected request");
        }
        LastBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        if (Hold != null)
        {
            Hold.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        if (request.Method == HttpMethod.Post) LastTokenBody = LastBody;
        Authorization = request.Headers.Authorization?.ToString() ?? "";
        var reply = new HttpResponseMessage((HttpStatusCode)step.Status);
        if (step.Status != 204) reply.Content = new StringContent(JsonSerializer.Serialize(step.Data));
        if (step.Status == 429) reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        return reply;
    }
}
