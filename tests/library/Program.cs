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
snapshot = snapshot with { Selected = null };
Check(Code(await Send("queue", target: "launch:spotify")) == "OK");
using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
try { await Send("queue", target: "launch:spotify", session: cancelled.Token); throw new Exception("not cancelled"); }
catch (OperationCanceledException) { Check(true); }
Check(!Protocol.Encode(snapshot).Contains("夜跑"));
google.Disconnect();
Check(!google.Connected && store.Data == null);
await Fails(() => detail.Items[0].Play!(ct), "STALE_MEDIA");
await Fails(() => lists.More!(ct), "STALE_MEDIA");
for (int i = 0; i < 90; i++) await Send("queue", target: "launch:spotify");
Check(Code(await Send("queue", target: "launch:spotify")) == "RATE_LIMIT");
Console.WriteLine($"Google and library router: {checks} checks passed");

sealed class Player : IPlaybackLibrary
{
    public bool Connected => true;
    public int Reads, Plays;
    public bool Pause;
    public async Task<LibraryPage> QueueAsync(CancellationToken ct)
    {
        Reads++;
        if (Pause) await Task.Delay(-1, ct);
        return new([new("Song", Play: _ => { Plays++; return Task.CompletedTask; })]);
    }
    public Task<LibraryPage> PlaylistsAsync(CancellationToken ct) => throw new Exception();
    public void Disconnect() {}
    public void Dispose() {}
}
sealed class MemoryStore : ILibraryStore
{
    public string? Data;
    public string? Read(string name) => name == "google" ? Data : null;
    public void Write(string name, string? value) => Data = value;
}

sealed class FakeGoogle : HttpMessageHandler
{
    public int TokenCalls;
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
            if (TokenCalls == 1)
            {
                string proof = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(body["code_verifier"].ToString())));
                if (proof != Challenge || body["code"] != "accepted" || body["grant_type"] != "authorization_code") throw new Exception();
                return Json("""{"access_token":"bearer-token","refresh_token":"refresh-token","expires_in":3600}""");
            }
            if (body["refresh_token"] != "refresh-token" || body["grant_type"] != "refresh_token") throw new Exception();
            return Json("""{"access_token":"bearer-token","expires_in":3600}""");
        }
        if (uri.Host != "www.googleapis.com" || uri.Scheme != "https" ||
            request.Headers.Authorization?.ToString() != "Bearer bearer-token") throw new Exception();
        if (NextError is { } error) { NextError = null; return new(error); }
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
