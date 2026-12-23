using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using SoundLink;
using SoundLink.Media;
using SoundLink.Providers;

int checks = 0;
void Check(bool test)
{
    checks++;
    if (!test) throw new Exception("Failed check " + checks);
}
async Task Fails(Func<Task> call, string code)
{
    try { await call(); throw new Exception("Expected " + code); }
    catch (LibraryException e) { Check(e.Code == code); }
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
var ct = timeout.Token;
var store = new MemoryStore();
var api = new FakeGoogle();
var player = new Player();
string? played = null;
using var google = new GooglePlaylists(store, (id, _) => { played = id; return Task.CompletedTask; },
    new HttpClient(api), uri =>
    {
        Check(uri.GetLeftPart(UriPartial.Path) == "https://accounts.google.com/o/oauth2/v2/auth");
        var values = QueryHelpers.ParseQuery(uri.Query);
        Check(values["scope"] == "https://www.googleapis.com/auth/youtube.readonly");
        Check(values["code_challenge_method"] == "S256" && values["access_type"] == "offline");
        var address = new Uri(values["redirect_uri"].ToString());
        Check(address.Host == "127.0.0.1" && address.Port > 0 && address.AbsolutePath == "/");
        api.Challenge = values["code_challenge"].ToString();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var wrong = client.GetAsync(address + "?state=invalid&code=fake", ct).GetAwaiter().GetResult();
        Check(wrong.StatusCode == HttpStatusCode.BadRequest);
        using var right = client.GetAsync(address + "?state=" + values["state"] + "&code=accepted", ct).GetAwaiter().GetResult();
        Check(right.IsSuccessStatusCode);
    });

await Fails(() => google.ConnectAsync("{}"u8.ToArray(), ct), "INVALID_ARGUMENT");
await Fails(() => google.PlaylistsAsync(ct), "AUTH_REQUIRED");
var config = """{"installed":{"client_id":"123456-test.apps.googleusercontent.com","client_secret":"offline-value","token_uri":"https://invalid.example"}}""";
await google.ConnectAsync(Encoding.UTF8.GetBytes(config), ct);
Check(google.Connected && api.TokenCalls == 1);
Check(store.Data?.Contains("refresh-token") == true && !store.Data.Contains("bearer-token"));
var lists = await google.PlaylistsAsync(ct);
Check(lists.Items.Single().Title == "夜跑" && lists.Items[0].Artist == "2 项" && lists.More != null);
Check((await lists.More!(ct)).Items.Single().Title == "下一页");
var detail = await lists.Items.Single().Open!(ct);
Check(detail.Items.Count == 2 && detail.Items[1].Play == null);
await detail.Items[0].Play!(ct);
Check(played == "abcD_12-345");
api.NextError = HttpStatusCode.Unauthorized;
Check((await google.PlaylistsAsync(ct)).Items.Count == 1 && api.TokenCalls == 2);
api.NextError = HttpStatusCode.Forbidden;
await Fails(() => google.PlaylistsAsync(ct), "DENIED");
api.NextError = HttpStatusCode.TooManyRequests;
await Fails(() => google.PlaylistsAsync(ct), "RATE_LIMIT");

var snapshot = new MediaState
{
    Epoch = "epoch", Selected = "youtube",
    Sources = [new() { Id = "youtube", LauncherId = "launch:ytmusic", App = "YouTube Music" },
               new() { Id = "spotify", LauncherId = "launch:spotify", App = "Spotify" }],
    Launchers = [new("launch:spotify", "Spotify", "")]
};
using var spotify = new Player();
using var router = new LibraryRouter(() => snapshot, spotify, player, google);
var protocol = new Protocol(() => snapshot, _ => null, (_, _, _, _, _, _, _) => throw new Exception(), router.HandleAsync);
async Task<JsonElement> Send(string action, string? key = null, string? target = null,
    string? id = null, string epoch = "epoch", CancellationToken? session = null)
{
    string response = await protocol.HandleAsync(JsonSerializer.Serialize(new
    {
        v = 1, type = "library", action, key, target = target ?? snapshot.Selected, epoch, id = id ?? Guid.NewGuid().ToString()
    }), session ?? ct);
    if (new[] { "offline-value", "bearer-token", "refresh-token", "abcD_12-345", "PL00001", "next-token" }.Any(response.Contains))
        throw new Exception("Private account identifier or credential leaked");
    return JsonSerializer.Deserialize<JsonElement>(response);
}
static string Item(JsonElement page) => page.GetProperty("items")[0].GetProperty("id").GetString()!;
static string? Code(JsonElement page) => page.GetProperty("code").GetString();
Check(Code(await Send("queue", target: "spotify")) == "STALE_STATE");
Check(Code(await Send("queue", epoch: "wrong")) == "STALE_STATE");
Check(Code(await Send("play", "https://example.org")) == "INVALID_ARGUMENT");
Check(Code(await Send("queue", "abc")) == "INVALID_ARGUMENT");
Check(Code(await Send("open", new string('a', 32))) == "STALE_MEDIA");
var list = await Send("playlists");
Check(Code(list) == "OK" && Item(list).Length == 32 && list.GetProperty("items")[0].GetProperty("canOpen").GetBoolean());
var next = list.GetProperty("more").GetString();
Check(next?.Length == 32 && Code(await Send("more", next)) == "OK");
Check(Code(await Send("play", Item(list))) == "UNSUPPORTED");
using var stranger = new CancellationTokenSource();
Check(Code(await Send("open", Item(list), session: stranger.Token)) == "STALE_MEDIA");
var song = Item(await Send("open", Item(list)));
Check(Code(await Send("play", song)) == "OK");
var queue = await Send("queue");
Check(player.Reads == 1 && spotify.Reads == 0);
Check(Code(await Send("play", Item(queue), id:"once")) == "OK");
Check(Code(await Send("play", Item(queue), id:"once")) == "OK" && player.Plays == 1);
Check(Code(await Send("play", song, id:"once")) == "INVALID_ARGUMENT");

// A rejected import must not rotate a live grant, the local plugin, or their handles.
var firstGrant = google.Authorization;
await Fails(() => google.ConnectAsync("{}"u8.ToArray(), ct), "INVALID_ARGUMENT");
Check(!firstGrant.IsCancellationRequested && google.Connected);
Check(Code(await Send("play", Item(queue))) == "OK");
Check(Code(await Send("play", song, id: "before-refresh")) == "OK");
var seed = store.Data;
int tokens = api.TokenCalls;
api.RejectAlways = true;
Check(Code(await Send("playlists")) == "AUTH_REQUIRED");
Check(firstGrant.IsCancellationRequested && !google.Connected && store.Data == null && api.TokenCalls == tokens + 1);
Check(Code(await Send("play", song, id: "before-refresh")) == "STALE_MEDIA");
Check(Code(await Send("open", Item(list))) == "STALE_MEDIA");
Check(Code(await Send("more", next)) == "STALE_MEDIA");
await Fails(() => detail.Items[0].Play!(ct), "STALE_MEDIA");
Check(Code(await Send("play", Item(queue))) == "OK");
api.RejectAlways = false;
await google.ConnectAsync(Encoding.UTF8.GetBytes(config), ct);
Check(Code(await Send("play", Item(queue))) == "OK");
var artist = Item(await Send("playlists"));
var video = Item(await Send("open", artist));
player.Disconnect();
Check(Code(await Send("play", Item(queue))) == "STALE_MEDIA");
Check(Code(await Send("play", video)) == "STALE_MEDIA");
Check(Code(await Send("open", artist)) == "OK");
Check(Code(await Send("play", Item(await Send("open", artist)))) == "OK");

// Only a newer request from the same phone supersedes a read. A play is never superseded.
player.Pause = true;
var priorRead = Send("queue");
spotify.Disconnect();
Check(!priorRead.IsCompleted);
player.Pause = false;
queue = await Send("queue");
Check(Code(queue) == "OK" && Code(await priorRead) == "STALE_STATE");
player.Pause = true;
var beforePlay = Send("queue");
Check(Code(await Send("play", Item(queue))) == "OK");
Check(Code(await beforePlay) == "STALE_STATE");
player.Pause = false;
player.HoldPlay = new(TaskCreationOptions.RunContinuationsAsynchronously);
var beforeRefresh = Send("play", Item(queue));
var newRead = Send("queue");
Check(!beforeRefresh.IsCompleted && !newRead.IsCompleted);
player.HoldPlay.SetResult();
Check(Code(await beforeRefresh) == "OK" && Code(await newRead) == "OK");
player.HoldPlay = null;
player.Pause = true;
var revokeRead = Send("queue");
player.Disconnect();
Check(Code(await revokeRead) == "AUTH_REQUIRED");
player.Pause = false;
queue = await Send("queue");
router.Invalidate();
Check(Code(await Send("play", Item(queue))) == "STALE_MEDIA");
var stale = Item(await Send("queue"));
player.Pause = true;
var hanging = Send("queue");
snapshot = snapshot with { Selected = "spotify" };
router.Selected(snapshot.Selected);
Check(Code(await hanging) == "STALE_STATE");
Check(Code(await Send("play", stale)) == "STALE_MEDIA");
Check(Code(await Send("queue")) == "OK" && spotify.Reads == 1);
var independent = Item(await Send("queue"));
google.Disconnect();
Check(Code(await Send("play", independent)) == "OK");
snapshot = snapshot with { Selected = null };
Check(Code(await Send("queue", target: "launch:spotify")) == "OK");
using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
try { await Send("queue", target: "launch:spotify", session: cancelled.Token); throw new Exception("not cancelled"); }
catch (OperationCanceledException) { Check(true); }
Check(!Protocol.Encode(snapshot).Contains("夜跑"));
Check(!google.Connected && store.Data == null);
await Fails(() => detail.Items[0].Play!(ct), "STALE_MEDIA");
await Fails(() => lists.More!(ct), "STALE_MEDIA");
for (int i = 0; i < 90; i++) await Send("queue", target: "launch:spotify");
Check(Code(await Send("queue", target: "launch:spotify")) == "RATE_LIMIT");

// Deletion retries stay local. Even an existing valid grant is ignored while marked.
var failed = new MemoryStore { Data = seed, FailDelete = true, FailMarker = true };
GooglePlaylists LoadGoogle() => new(failed, (_, _) => throw new Exception("unexpected playback"),
    new HttpClient(new FakeGoogle()), _ => throw new Exception("unexpected OAuth"));
using (var blocked = LoadGoogle())
{
    Check(blocked.Connected);
    blocked.Disconnect();
    Check(!blocked.Connected && failed.Data == seed && blocked.Removal == RemovalState.Unconfirmed);
    failed.FailMarker = false;
    blocked.Disconnect();
    Check(blocked.Removal == RemovalState.Pending && failed.Marked);
}
using (var retry = LoadGoogle())
{
    Check(!retry.Connected && retry.Removal == RemovalState.Pending && failed.Reads == 1);
    await Fails(() => retry.PlaylistsAsync(ct), "AUTH_REQUIRED");
    failed.FailDelete = false;
    failed.FailMarker = true;
    retry.Disconnect();
    Check(failed.Data == null && failed.Marked && retry.Removal == RemovalState.Pending);
    failed.FailMarker = false;
    retry.Disconnect();
    Check(!failed.Marked && retry.Removal == RemovalState.None);
}
failed.Data = seed;
failed.DenyInspect = true;
using (var unknown = LoadGoogle())
    Check(!unknown.Connected && unknown.Removal == RemovalState.Unconfirmed && failed.Reads == 1);

// No DPAPI or personal data is involved. A directory in the credential slot
// makes real File.Delete fail consistently on both Linux and Windows.
var temp = Directory.CreateTempSubdirectory("soundlink-removal-");
try
{
    var files = new LibraryStore(temp.FullName);
    var grantPath = Path.Combine(temp.FullName, "google.dpapi");
    Directory.CreateDirectory(grantPath);
    var pending = new StoredAuthorization(files, "google");
    pending.Remove();
    Check(pending.Removal == RemovalState.Pending && files.HasRemovalMarker("google"));
    Check(!files.HasRemovalMarker("spotify") && !files.HasRemovalMarker("youtube"));
    Directory.Delete(grantPath);
    File.WriteAllText(grantPath, "dummy");
    var restart = new StoredAuthorization(new LibraryStore(temp.FullName), "google");
    Check(restart.Load() == null && restart.Removal == RemovalState.Pending);
    await Fails(() => { restart.Save("dummy"); return Task.CompletedTask; }, "FAILED");
    restart.Remove();
    Check(restart.Removal == RemovalState.None && !File.Exists(grantPath) && !files.HasRemovalMarker("google"));
}
finally { temp.Delete(recursive: true); }

// A late refresh after disconnect must not restore the just-revoked account.
var delayStore = new MemoryStore { Data = seed };
var delayed = new FakeGoogle { HoldRefresh = new(TaskCreationOptions.RunContinuationsAsynchronously) };
using (var inFlight = new GooglePlaylists(delayStore, (_, _) => throw new Exception(), new HttpClient(delayed)))
{
    var first = inFlight.PlaylistsAsync(ct);
    await delayed.RefreshStarted.Task.WaitAsync(ct);
    var waiting = inFlight.PlaylistsAsync(ct);
    inFlight.Disconnect();
    delayed.HoldRefresh.SetResult();
    foreach (var request in new[] { first, waiting })
    {
        try { await request; throw new Exception("revoked request completed"); }
        catch (OperationCanceledException) { Check(!ct.IsCancellationRequested); }
        catch (LibraryException e) { Check(e.Code == "STALE_MEDIA"); }
    }
    Check(!inFlight.Connected && delayed.TokenCalls == 1 && delayStore.Data == null);
}
Console.WriteLine($"Google and library router: {checks} checks passed");

sealed class Player : IPlaybackLibrary
{
    public bool Connected => true;
    public int Reads, Plays;
    public bool Pause;
    private CancellationTokenSource _account = new();
    public CancellationToken Authorization => _account.Token;
    public TaskCompletionSource? HoldPlay;
    public async Task<LibraryPage> QueueAsync(CancellationToken ct)
    {
        Reads++;
        if (Pause) await Task.Delay(-1, ct);
        return new([new("Song", Play: async token =>
        {
            if (HoldPlay != null) await HoldPlay.Task.WaitAsync(token);
            Plays++;
        })]);
    }
    public Task<LibraryPage> PlaylistsAsync(CancellationToken ct) => throw new Exception();
    public void Disconnect()
    {
        var old = _account;
        _account = new();
        old.Cancel();
    }
    public void Dispose() {}
}
sealed class MemoryStore : ILibraryStore
{
    public string? Data;
    public int Reads;
    public bool FailDelete, FailMarker, Marked, DenyInspect;
    public bool HasRemovalMarker(string name) => DenyInspect ? throw new UnauthorizedAccessException() : Marked;
    public void SetRemovalMarker(string name, bool pending)
    {
        if (FailMarker) throw new UnauthorizedAccessException();
        Marked = pending;
    }
    public string? Read(string name)
    {
        ++Reads;
        return name == "google" ? Data : null;
    }
    public void Write(string name, string? value)
    {
        if (value == null && FailDelete) throw new IOException();
        Data = value;
    }
}

sealed class FakeGoogle : HttpMessageHandler
{
    public int TokenCalls;
    public bool RejectAlways;
    public TaskCompletionSource? HoldRefresh;
    public readonly TaskCompletionSource RefreshStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string? Challenge;
    public HttpStatusCode? NextError;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (uri.AbsoluteUri == "https://oauth2.googleapis.com/token")
        {
            TokenCalls++;
            var body = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (body["client_secret"] != "offline-value") throw new Exception();
            if (body["grant_type"] == "authorization_code")
            {
                string proof = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(body["code_verifier"].ToString())));
                if (proof != Challenge || body["code"] != "accepted" || body["grant_type"] != "authorization_code") throw new Exception();
                return Json("""{"access_token":"bearer-token","refresh_token":"refresh-token","expires_in":3600}""");
            }
            if (body["refresh_token"] != "refresh-token" || body["grant_type"] != "refresh_token") throw new Exception();
            if (HoldRefresh != null)
            {
                RefreshStarted.SetResult();
                await HoldRefresh.Task;
                return Json("""{"access_token":"bearer-token","refresh_token":"rotated","expires_in":3600}""");
            }
            return Json("""{"access_token":"bearer-token","expires_in":3600}""");
        }
        if (uri.Host != "www.googleapis.com" || uri.Scheme != "https" ||
            request.Headers.Authorization?.ToString() != "Bearer bearer-token") throw new Exception();
        if (NextError is { } error) { NextError = null; return new(error); }
        if (RejectAlways) return new(HttpStatusCode.Unauthorized);
        var query = QueryHelpers.ParseQuery(uri.Query);
        if (uri.AbsolutePath == "/youtube/v3/playlists" && query["mine"] == "true")
            return query.GetValueOrDefault("pageToken") == "next-token"
                ? Json("""{"items":[{"id":"PL00002","snippet":{"title":"下一页"}}]}""")
                : Json("""{"nextPageToken":"next-token","items":[{"id":"PL00001","snippet":{"title":"夜跑"},"contentDetails":{"itemCount":2}}]}""");
        if (uri.AbsolutePath == "/youtube/v3/playlistItems" && query["playlistId"] == "PL00001")
            return Json("""{"items":[{"snippet":{"title":"Song","videoOwnerChannelTitle":"歌手"},"contentDetails":{"videoId":"abcD_12-345"}},{"snippet":{"title":"Deleted video"},"contentDetails":{"videoId":"deleted0001"}}]}""");
        throw new Exception();
    }
    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
}
