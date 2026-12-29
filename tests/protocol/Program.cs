using System.Text.Json;
using System.Text.Json.Nodes;
using SoundLink;
using SoundLink.Media;

// This suite links the actual WPF message handler. Only the OS/media callbacks are fake.
var cases = new (string Name, Func<Fixture, Task> Run)[]
{
    ("Hello transmits the selected media and capabilities", Hello),
    ("Hello reflects updated state and no available source", Empty),
    ("Catalog and playlist use stable IDs, not local paths", PlaylistState),
    ("Only a v1 hello can opt in to local queue references", QueueNegotiation),
    ("A shared broadcast reuses only the requesting connection's unchanged local queue", QueueBroadcast),
    ("New hellos and late broadcasts cannot establish an outdated queue", QueueResync),
    ("Queue selection requires a bounded item ID and no positional argument", QueueCommand),
    ("Only the selected artwork can be requested", Artwork),
    ("Artwork payload limit is inclusive at 512 KiB", ArtworkSize),
    ("Reject malformed, deeply nested or oversized packets", InvalidPackets),
    ("Check message version and command identity", Envelope),
    ("Only read-only library operations can bypass the control queue", LibraryReads),
    ("A stale epoch cannot issue commands or recover cached replies", Epoch),
    ("Play, pause, previous and next target the requested source", Playback),
    ("Playback carries the media ID for stale-track checks", PlaybackIdentity),
    ("Seek requires source, media ID and nonnegative integer milliseconds", Seek),
    ("Source changes require an explicit supported mode", Select),
    ("System volume accepts 0 through 100 inclusive", Volume),
    ("Volume commands cannot target a different endpoint", VolumeIdentity),
    ("Revocation stops queued and in-flight commands", Revocation),
    ("Cancelling a duplicate keeps the original request alive", CancelDuplicate),
    ("Concurrent identical requests execute once", InFlight),
    ("Duplicate ID with different command body is rejected", Conflict),
    ("Completed replies are reused with their original sequence", Replay),
    ("Translate media errors to wire codes", ErrorCodes),
    ("Callback exceptions do not break the next command", Failure)
};

foreach (var test in cases)
{
    await test.Run(new Fixture()).WaitAsync(TimeSpan.FromSeconds(5));
    Console.WriteLine("PASS " + test.Name);
}
Console.WriteLine($"Passed {cases.Length}/{cases.Length} protocol checks.");

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}, got {actual}");
}

static void Result(JsonElement reply, string? id, string code, long seq = 8)
{
    Equal(1, reply.GetProperty("v").GetInt32());
    Equal("result", reply.GetProperty("type").GetString());
    Equal(id, reply.GetProperty("id").GetString());
    Equal(code == "OK" ? "ok" : "error", reply.GetProperty("status").GetString());
    Equal(code, reply.GetProperty("code").GetString());
    Equal(seq, reply.GetProperty("seq").GetInt64());
}

static string Command(string action, string? target = "alpha", string? media = null,
    object? value = null, string? mode = null, string? id = "cmd", string? epoch = "run-1",
    string? volumeEpoch = null) =>
    JsonSerializer.Serialize(new { v = 1, type = "command", id, action, target, mediaId = media,
        value, mode, epoch, volumeEpoch });

static Task LibraryReads(Fixture _)
{
    const string prefix = """{"v":1,"type":"library","id":"req","target":"player","action":""";
    foreach (string action in new[] { "queue", "playlists", "open", "more" })
    {
        var read = Protocol.Inspect(prefix + JsonSerializer.Serialize(action) + "}").Read
            ?? throw new InvalidOperationException(action);
        using var packet = JsonDocument.Parse(read.RateLimited());
        var data = packet.RootElement;
        Equal(1, data.GetProperty("v").GetInt32());
        Equal("library", data.GetProperty("type").GetString());
        Equal("req", data.GetProperty("id").GetString());
        Equal("player", data.GetProperty("target").GetString());
        Equal(action, data.GetProperty("action").GetString());
        Equal("RATE_LIMIT", data.GetProperty("code").GetString());
        Equal("error", data.GetProperty("status").GetString());
        Equal(0, data.GetProperty("items").GetArrayLength());
    }
    foreach (var message in new[] { "null", "{", Command("pause"), prefix + "\"play\"}",
        prefix + "\"queue\",\"action\":\"play\"}", prefix + "\"open\",\"type\":\"command\"}",
        prefix + "\"open\",\"v\":2}", prefix + "\"open\",\"id\":null}" })
        Equal(null, Protocol.Inspect(message).Read);
    return Task.CompletedTask;
}

static async Task Hello(Fixture f)
{
    var response = await f.Read(Fixture.HelloPacket);
    Equal("state", response.GetProperty("type").GetString());
    Equal(1, response.GetProperty("v").GetInt32());
    Equal("run-1", response.GetProperty("epoch").GetString());
    Equal(8L, response.GetProperty("seq").GetInt64());
    Equal("alpha", response.GetProperty("selected").GetString());
    Equal(31, response.GetProperty("volume").GetInt32());
    Equal("speaker", response.GetProperty("volumeEpoch").GetString());
    var sources = response.GetProperty("sources");
    Equal(2, sources.GetArrayLength());
    var song = sources[0];
    foreach (var (key, value) in new[] { ("id", "alpha"), ("app", "Spotify"), ("mediaId", "song"),
        ("title", "夜航"), ("artist", "南岸"), ("artId", "cover"), ("playback", "playing") })
        Equal(value, song.GetProperty(key).GetString());
    Equal(1500L, song.GetProperty("positionMs").GetInt64());
    Equal(180000L, song.GetProperty("durationMs").GetInt64());
    Equal(1.25, song.GetProperty("rate").GetDouble());
    foreach (string key in new[] { "canPause", "canSeek", "canNext", "canPrevious" })
        Equal(true, song.GetProperty(key).GetBoolean());
    Equal(false, song.GetProperty("canPlay").GetBoolean());
    Equal(true, sources[1].GetProperty("isIcon").GetBoolean());
    Equal(JsonValueKind.Null, sources[1].GetProperty("durationMs").ValueKind);
    Equal(0, f.ArtReads);
    Equal(0, f.Commands.Count);
}

static async Task Empty(Fixture f)
{
    f.State = new MediaState { Epoch = "restart", Seq = 9 };
    var reply = await f.Read(Fixture.HelloPacket);
    Equal("restart", reply.GetProperty("epoch").GetString());
    Equal(9L, reply.GetProperty("seq").GetInt64());
    Equal(JsonValueKind.Null, reply.GetProperty("selected").ValueKind);
    Equal(0, reply.GetProperty("sources").GetArrayLength());
    Equal(-1, reply.GetProperty("volume").GetInt32());
}

static async Task PlaylistState(Fixture f)
{
    const string id = "launch:local";
    f.State = f.State with
    {
        Launchers = [new Launcher(id, "本地音乐", "hint")],
        Selected = id,
        Sources = [new MediaSource
        {
            Id = id, App = "本地音乐", LauncherId = id,
            Queue = [new QueueItem("opaque", "夜航", "南岸", true), new QueueItem("next", "朝阳", null, false)]
        }]
    };
    var state = await f.Read(Fixture.HelloPacket);
    var app = state.GetProperty("launchers")[0];
    Equal(3, app.EnumerateObject().Count());
    Equal(id, app.GetProperty("id").GetString());
    Equal("hint", app.GetProperty("hint").GetString());
    var source = state.GetProperty("sources")[0];
    Equal(id, source.GetProperty("launcherId").GetString());
    var queue = source.GetProperty("queue");
    Equal(2, queue.GetArrayLength());
    Equal(4, queue[0].EnumerateObject().Count());
    Equal("opaque", queue[0].GetProperty("id").GetString());
    Equal(true, queue[0].GetProperty("current").GetBoolean());
    Equal("朝阳", queue[1].GetProperty("title").GetString());
}

static async Task QueueNegotiation(Fixture f)
{
    const string hello = """{"v":1,"type":"hello","queueRefs":true}""";
    Equal(true, Protocol.Inspect(hello).QueueRefs);
    foreach (var message in new[] { Fixture.HelloPacket, """{"v":1,"type":"hello","queueRefs":false}""",
        """{"v":1,"type":"hello","queueRefs":"true"}""", """{"v":1,"type":"hello","queueRefs":1}""",
        """{"v":2,"type":"hello","queueRefs":true}""", """{"v":1,"type":"command","queueRefs":true}""",
        """{"v":1,"type":"hello","type":"library","queueRefs":true}""", "null", "{" })
        Equal(false, Protocol.Inspect(message).QueueRefs);
    await PlaylistState(f);
    Equal((await f.Read(Fixture.HelloPacket)).GetRawText(), (await f.Read(hello)).GetRawText());
}

static void CheckFrame(Protocol.StateBroadcast frame, Protocol.QueueHistory? history, bool reuse)
{
    var actual = JsonNode.Parse(frame.Bytes(history).Span)!.AsObject();
    if (reuse) Equal(true, actual["reuseLocalQueue"]!.GetValue<bool>());
    Equal(reuse, actual.Remove("reuseLocalQueue"));
    var expected = frame.State;
    if (reuse)
        expected = expected with { Sources = expected.Sources.Select(s =>
            s.Id == "launch:local" ? s with { Queue = [] } : s).ToArray() };
    // No other fields, including other sources' queues, may change on the wire.
    Equal(true, JsonNode.DeepEquals(JsonNode.Parse(Protocol.Encode(expected)), actual));
}

static async Task QueueBroadcast(Fixture f)
{
    await PlaylistState(f);
    var local = f.State.Sources[0];
    var external = new MediaSource { Id = "web", App = "Other", Queue = [new("web-1", "other", null, true)] };
    var history = new Protocol.QueueHistory();
    history.Enable(Protocol.Encode(f.State));
    var newcomer = new Protocol.QueueHistory();
    newcomer.Enable(Protocol.Encode(f.State with { Sources = [] }));
    void Deliver(MediaSource? source, bool reuse)
    {
        f.State = f.State with { Seq = f.State.Seq + 1, Selected = external.Id,
            Sources = source == null ? [external] : [external, source] };
        var frame = new Protocol.StateBroadcast(f.State);
        CheckFrame(frame, history, reuse);
        CheckFrame(frame, null, false);
        CheckFrame(frame, newcomer, false); // A failed or unsent frame can't advance this connection.
        history.Sent(frame);
    }
    Deliver(local, true);
    Deliver(local with { PositionMs = 500 }, true);
    Deliver(local with { Queue = local.Queue.ToArray() }, true);
    local = local with { Queue = local.Queue.Select(q => q with { Current = !q.Current }).ToArray() };
    Deliver(local, false);
    local = local with { Queue = local.Queue.Reverse().ToArray() };
    Deliver(local, false);
    Deliver(local with { Queue = [] }, false);
    Deliver(local, false);
    Deliver(null, false);
    Deliver(local, false);
    f.State = f.State with { Epoch = "restart", Seq = 0 };
    Deliver(local, false);
    Deliver(local, true);

    var hundred = new MediaSource
    {
        Id = "launch:local", App = "本地音乐", PositionMs = 500,
        Queue = Enumerable.Range(1, 100).Select(i => new QueueItem(i.ToString(), $"Track {i}", "Artist", i == 1)).ToArray()
    };
    var first = new MediaState { Selected = hundred.Id, Seq = 1, Sources = [hundred] };
    history.Sent(new Protocol.StateBroadcast(first));
    var progress = new Protocol.StateBroadcast(first with { Seq = 2, Sources = [hundred with { PositionMs = 1000 }] });
    CheckFrame(progress, history, true);
    int full = progress.Bytes(null).Length, compact = progress.Bytes(history).Length;
    Equal(true, compact < full);
    Console.WriteLine($"100 test tracks, progress update: {full} -> {compact} UTF-8 bytes");
}

static async Task QueueResync(Fixture f)
{
    await PlaylistState(f);
    var hello = Protocol.Encode(f.State);
    var delayed = new Protocol.StateBroadcast(f.State with { Seq = 7 });
    var pending = new Protocol.QueueHistory();
    pending.Enable(hello);
    CheckFrame(delayed, pending, false);
    pending.Sent(delayed);
    var next = new Protocol.StateBroadcast(f.State with { Seq = 9 });
    CheckFrame(next, pending, true);
    pending.Sent(next);
    var resync = new Protocol.QueueHistory();
    var newer = new Protocol.StateBroadcast(f.State with { Seq = 11, Sources = [] });
    CheckFrame(newer, resync, false);
    resync.Sent(newer); // A newer state was delivered while the hello reply was still pending.
    resync.Enable(hello);
    resync.Sent(next); // An older broadcast, ignored by Android, must not restore the old queue.
    var restored = new Protocol.StateBroadcast(f.State with { Seq = 12 });
    CheckFrame(restored, resync, false);
    resync.Sent(restored);
    CheckFrame(new Protocol.StateBroadcast(f.State with { Seq = 13 }), resync, true);
}

static async Task QueueCommand(Fixture f)
{
    foreach (string? id in new[] { null, "", new string('q', 97) })
        Result(await f.Read(Command("playQueue", media: id)), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("playQueue", media: "item", value: 2)), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("playQueue", media: "item", mode: "autoPlay")), "cmd", "INVALID_ARGUMENT");
    Equal(0, f.Commands.Count);
    Result(await f.Read(Command("playQueue", "launch:local", "item")), "cmd", "OK");
    Equal(new Call("playQueue", "launch:local", "item", null, null), f.Commands.Single());
}

static async Task Artwork(Fixture f)
{
    foreach (string id in new[] { "icon", "nonexistent" })
        Equal(JsonValueKind.Null, (await f.Art(id)).GetProperty("data").ValueKind);
    Result(await f.Art(""), null, "INVALID_ARGUMENT");
    Equal(0, f.ArtReads);
    var cover = await f.Art("cover");
    Equal("art", cover.GetProperty("type").GetString());
    Equal("cover", cover.GetProperty("artId").GetString());
    Equal(true, cover.GetProperty("data").GetBytesFromBase64().SequenceEqual(f.Bytes!));
    f.State = f.State with { Selected = "beta" };
    Equal(JsonValueKind.Null, (await f.Art("cover")).GetProperty("data").ValueKind);
    f.Bytes = null;
    Equal(JsonValueKind.Null, (await f.Art("icon")).GetProperty("data").ValueKind);
    Equal(2, f.ArtReads);
}

static async Task ArtworkSize(Fixture f)
{
    f.Bytes = new byte[512 * 1024];
    Equal(f.Bytes.Length, (await f.Art("cover")).GetProperty("data").GetBytesFromBase64().Length);
    f.Bytes = new byte[512 * 1024 + 1];
    Equal(JsonValueKind.Null, (await f.Art("cover")).GetProperty("data").ValueKind);
}

static async Task InvalidPackets(Fixture f)
{
    foreach (var packet in new[] { "", "{", "null", "[]", "123", "[[[[[[[[[0]]]]]]]]]",
        Fixture.HelloPacket.PadRight(16385) })
        Result(await f.Read(packet), null, "INVALID_ARGUMENT");
    Equal("state", (await f.Read(Fixture.HelloPacket.PadRight(16384))).GetProperty("type").GetString());
    Equal(0, f.Commands.Count);
}

static async Task Envelope(Fixture f)
{
    Result(await f.Read("""{"v":2,"type":"hello","id":"q"}"""), "q", "VERSION_MISMATCH");
    Result(await f.Read("""{"v":1,"type":"bad"}"""), null, "UNSUPPORTED");
    Result(await f.Read(Command("play", id: null)), null, "INVALID_ARGUMENT");
    Result(await f.Read(Command("play", id: " ")), " ", "INVALID_ARGUMENT");
    Result(await f.Read(Command("play", id: new string('x', 97))), null, "INVALID_ARGUMENT");
    Result(await f.Read(Command("unrecognized")), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("next", target: null)), "cmd", "INVALID_ARGUMENT");
    Equal(0, f.Commands.Count);
    string id = new('x', 96);
    Result(await f.Read(Command("play", id: id)), id, "OK");
}

static async Task Epoch(Fixture f)
{
    Result(await f.Read(Command("next", epoch: null)), "cmd", "STALE_EPOCH");
    Result(await f.Read(Command("next", epoch: "old")), "cmd", "STALE_EPOCH");
    Equal(0, f.Commands.Count);
    Result(await f.Read(Command("next")), "cmd", "OK");
    f.State = f.State with { Epoch = "run-2" };
    Result(await f.Read(Command("next")), "cmd", "STALE_EPOCH");
    Equal(1, f.Commands.Count);
}

static async Task Playback(Fixture f)
{
    foreach (var action in new[] { "play", "pause", "previous", "next" })
    {
        Result(await f.Read(Command(action, id: action)), action, "OK");
        Equal(new Call(action, "alpha", null, null, null), f.Commands[^1]);
    }
    Equal(4, f.Commands.Count);
}

static async Task PlaybackIdentity(Fixture f)
{
    foreach (var action in new[] { "play", "pause", "previous", "next" })
    {
        Result(await f.Read(Command(action, id: action, media: "song")), action, "OK");
        Equal(new Call(action, "alpha", "song", null, null), f.Commands[^1]);
    }
}

static async Task Seek(Fixture f)
{
    foreach (var v in new object?[] { null, -1, 2.5, "0", true, 2147483648L })
        Result(await f.Read(Command("seek", media: "song", value: v)), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("seek", target: null, media: "song", value: 5)), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("seek", value: 5)), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("seek", media: "", value: 5)), "cmd", "INVALID_ARGUMENT");
    Equal(0, f.Commands.Count);
    foreach (int ms in new[] { 0, 45000 })
    {
        Result(await f.Read(Command("seek", media: "song", value: ms, id: $"s{ms}")), $"s{ms}", "OK");
        Equal(new Call("seek", "alpha", "song", ms, null), f.Commands[^1]);
    }
}

static async Task Select(Fixture f)
{
    foreach (var mode in new string?[] { null, "", "play" })
        Result(await f.Read(Command("selectSource", "beta", mode: mode)), "cmd", "INVALID_ARGUMENT");
    Equal(0, f.Commands.Count);
    foreach (var mode in new[] { "autoPlay", "selectOnly" })
    {
        Result(await f.Read(Command("selectSource", "beta", mode: mode, id: mode)), mode, "OK");
        Equal(new Call("selectSource", "beta", null, null, mode), f.Commands[^1]);
    }
}

static async Task Volume(Fixture f)
{
    foreach (var v in new object?[] { null, -1, 101, "50", 0.5 })
        Result(await f.Read(Command("setVolume", target: null, value: v, volumeEpoch: "speaker")), "cmd", "INVALID_ARGUMENT");
    Equal(0, f.Commands.Count);
    foreach (int level in new[] { 0, 50, 100 })
    {
        var id = "v" + level;
        Result(await f.Read(Command("setVolume", target: null, value: level, id: id, volumeEpoch: "speaker")), id, "OK");
        Equal(new Call("setVolume", null, null, level, null, "speaker"), f.Commands[^1]);
    }
}

static async Task VolumeIdentity(Fixture f)
{
    Result(await f.Read("""{"v":1,"type":"command","id":"cmd","epoch":"run-1","action":"setVolume","value":42}"""),
        "cmd", "STALE_VOLUME");
    foreach (var endpoint in new string?[] { null, "", " ", "other" })
        Result(await f.Read(Command("setVolume", null, value: 42, volumeEpoch: endpoint)), "cmd", "STALE_VOLUME");
    Equal(0, f.Commands.Count);
    string packet = Command("setVolume", null, value: 42, volumeEpoch: "speaker");
    Result(await f.Read(packet), "cmd", "OK");
    f.State = f.State with { VolumeEpoch = "headset" };
    Result(await f.Read(packet), "cmd", "STALE_VOLUME");
    Result(await f.Read(Command("setVolume", null, value: 42, id: "new", volumeEpoch: "headset")), "new", "OK");
    Equal(2, f.Commands.Count);
}

static async Task ExpectCancellation(Task task)
{
    try { await task; }
    catch (OperationCanceledException) when (task.IsCanceled) { return; }
    throw new InvalidOperationException("Expected cancellation");
}

static async Task Revocation(Fixture f)
{
    string packet = Command("next");
    using var queued = new CancellationTokenSource();
    queued.Cancel();
    await ExpectCancellation(f.Read(packet, queued.Token));
    Equal(0, f.Commands.Count);
    using var running = new CancellationTokenSource();
    var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Execute = () => gate.Task;
    Task result = f.Read(packet, running.Token);
    Equal(false, result.IsCompleted);
    Equal(1, f.Commands.Count);
    running.Cancel();
    await ExpectCancellation(result);
    f.Execute = () => Task.FromResult("ok");
    Result(await f.Read(packet), "cmd", "OK");
    Equal(2, f.Commands.Count);
}

static async Task CancelDuplicate(Fixture f)
{
    using var duplicate = new CancellationTokenSource();
    var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Execute = () => gate.Task;
    var original = f.Read(Command("pause"));
    var repeated = f.Read(Command("pause"), duplicate.Token);
    duplicate.Cancel();
    await ExpectCancellation(repeated);
    Equal(false, original.IsCompleted);
    gate.SetResult("ok");
    Result(await original, "cmd", "OK");
    Equal(1, f.Commands.Count);
}

static async Task InFlight(Fixture f)
{
    var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Execute = () => gate.Task;
    var first = f.Read(Command("next"));
    var repeated = f.Read(Command("next"));
    Equal(false, repeated.IsCompleted);
    Result(await f.Read(Command("previous")), "cmd", "INVALID_ARGUMENT");
    Equal(1, f.Commands.Count);
    f.State = f.State with { Seq = 9 };
    gate.SetResult("ok");
    Result(await first, "cmd", "OK", 9);
    Result(await repeated, "cmd", "OK", 9);
    Equal(1, f.Commands.Count);
}

static async Task Conflict(Fixture f)
{
    Result(await f.Read(Command("setVolume", null, value: 25, volumeEpoch: "speaker")), "cmd", "OK");
    Result(await f.Read(Command("setVolume", null, value: 70, volumeEpoch: "speaker")), "cmd", "INVALID_ARGUMENT");
    Result(await f.Read(Command("play")), "cmd", "INVALID_ARGUMENT");
    Equal(1, f.Commands.Count);
}

static async Task Replay(Fixture f)
{
    var packet = Command("pause");
    Result(await f.Read(packet), "cmd", "OK");
    f.State = f.State with { Seq = 17 };
    Result(await f.Read(packet), "cmd", "OK");
    Result(await f.Read(Command("pause", id: "new")), "new", "OK", 17);
    Equal(2, f.Commands.Count);
}

static async Task ErrorCodes(Fixture f)
{
    foreach (var (raw, wire) in new[] { ("volumeUnavailable", "NO_VOLUME"), ("staleVolume", "STALE_VOLUME"),
        ("staleSelection", "STALE_STATE"), ("staleMedia", "STALE_MEDIA"),
        ("sourceGone", "SOURCE_GONE"), ("ambiguousPlayback", "AMBIGUOUS_PLAYBACK"),
        ("pauseFailed", "PAUSE_FAILED"), ("playFailed", "PLAY_FAILED"), ("timeout", "TIMEOUT") })
    {
        f.Execute = () => Task.FromResult(raw);
        Result(await f.Read(Command("play", id: raw)), raw, wire);
    }
}

static async Task Failure(Fixture f)
{
    f.Execute = () => throw new InvalidOperationException("temporary provider failure");
    Result(await f.Read(Command("play")), "cmd", "COMMAND_FAILED");
    f.Execute = () => Task.FromResult("ok");
    Result(await f.Read(Command("play", id: "retry")), "retry", "OK");
}

sealed record Call(string Action, string? Target, string? Media, int? Value, string? Mode, string? VolumeEpoch = null);

sealed class Fixture
{
    public const string HelloPacket = """{"v":1,"type":"hello"}""";
    public MediaState State = new()
    {
        Epoch = "run-1", Seq = 8, Selected = "alpha", Volume = 31, VolumeEpoch = "speaker",
        Sources =
        [
            new() { Id = "alpha", App = "Spotify", Title = "夜航", Artist = "南岸", MediaId = "song",
                ArtId = "cover", Playback = "playing", PositionMs = 1500, DurationMs = 180000, Rate = 1.25,
                CanPause = true, CanNext = true, CanPrevious = true, CanSeek = true },
            new() { Id = "beta", App = "Chrome", ArtId = "icon", IsIcon = true, Playback = "paused" }
        ]
    };
    public int ArtReads;
    public byte[]? Bytes = [0, 1, 2, 255];
    public List<Call> Commands { get; } = [];
    public Func<Task<string>> Execute = () => Task.FromResult("ok");
    private readonly Protocol _protocol;
    public Fixture()
    {
        _protocol = new Protocol(() => State, _ => { ArtReads++; return Bytes; },
            (action, target, media, value, mode, volumeEpoch, cancellation) =>
            {
                Commands.Add(new(action, target, media, value, mode, volumeEpoch));
                return Execute().WaitAsync(cancellation);
            });
    }
    public Task<JsonElement> Art(string artId) =>
        Read(JsonSerializer.Serialize(new { v = 1, type = "getArt", artId }));
    public async Task<JsonElement> Read(string packet, CancellationToken cancellation = default) =>
        JsonSerializer.Deserialize<JsonElement>(await _protocol.HandleAsync(packet, cancellation));
}
