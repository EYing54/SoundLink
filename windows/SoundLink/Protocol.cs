using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SoundLink.Media;

namespace SoundLink;

// The caller dispatches all inputs (including the first half of async handlers)
// to the UI dispatcher. The desktop UI never issues playback commands.
internal sealed class Protocol(Func<MediaState> snapshot, Func<string, byte[]?> artwork,
    Func<string, string?, string?, int?, string?, string?, CancellationToken, Task<string>> execute,
    Func<JsonElement, CancellationToken, Task<string>>? library = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, (string Body, Task<string> Reply)> _requests = new();
    private readonly Queue<string> _recent = new();

    private const string Local = "launch:local";

    private sealed class StatePacket(MediaState state, bool reuse)
    {
        public int V => 1;
        public string Type => "state";
        public string Epoch => state.Epoch;
        public long Seq => state.Seq;
        public string? Selected => state.Selected;
        public int Volume => state.Volume;
        public string VolumeEpoch => state.VolumeEpoch;
        public IReadOnlyList<MediaSource> Sources { get; } = !reuse ? state.Sources :
            state.Sources.Select(s => s.Id == Local ? s with { Queue = [] } : s).ToArray();
        public IReadOnlyList<Launcher> Launchers => state.Launchers;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ReuseLocalQueue { get; } = reuse;
    }

    // Hello always returns a complete snapshot, including on resynchronization.
    public static string Encode(MediaState s) => JsonSerializer.Serialize(new StatePacket(s, false), Json);

    // A broadcast can serve both legacy and opted-in sockets. Encode only the
    // variants that are actually needed, once each, directly from the snapshot.
    internal sealed class StateBroadcast(MediaState state)
    {
        internal MediaState State { get; } = state;
        internal IReadOnlyList<QueueItem>? LocalQueue { get; } =
            state.Sources.FirstOrDefault(s => s.Id == Local)?.Queue;
        private readonly Lazy<byte[]> _full = new(() =>
            JsonSerializer.SerializeToUtf8Bytes(new StatePacket(state, false), Json));
        private readonly Lazy<byte[]> _compact = new(() =>
            JsonSerializer.SerializeToUtf8Bytes(new StatePacket(state, true), Json));

        internal ReadOnlyMemory<byte> Bytes(QueueHistory? history) =>
            history?.CanReuse(this) == true ? _compact.Value : _full.Value;
    }

    // One instance per opted-in hello, accessed under the socket's send lock.
    // The queue array belongs to an immutable snapshot. Rescans can rebuild an
    // equivalent array, so compare the ordered records when references differ.
    internal sealed class QueueHistory
    {
        private string? _epoch;
        private long _seq;
        private bool _enabled;
        private IReadOnlyList<QueueItem>? _queue;

        internal void Enable(string helloReply)
        {
            using var doc = JsonDocument.Parse(helloReply);
            var reply = doc.RootElement;
            if (reply.ValueKind != JsonValueKind.Object || Text(reply, "type") != "state" ||
                Number(reply, "v") != 1 || Text(reply, "epoch") is not { } epoch ||
                !reply.TryGetProperty("seq", out var seq) || seq.ValueKind != JsonValueKind.Number ||
                !seq.TryGetInt64(out long value)) return;
            _enabled = true;
            // A newer full broadcast may have overtaken this reply. Otherwise
            // use the queue actually sent in hello so the first tick can reuse it.
            if (_epoch == epoch && _seq > value) return;
            _seq = value;
            _epoch = epoch;
            _queue = null;
            if (!reply.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array) return;
            foreach (var source in sources.EnumerateArray())
            {
                if (Text(source, "id") != Local || !source.TryGetProperty("queue", out var items) ||
                    items.ValueKind != JsonValueKind.Array) continue;
                _queue = items.Deserialize<QueueItem[]>(Json);
                break;
            }
        }

        internal bool CanReuse(StateBroadcast frame) =>
            _enabled && _epoch == frame.State.Epoch && _seq < frame.State.Seq &&
            _queue != null && frame.LocalQueue is { Count: > 0 } queue &&
            (ReferenceEquals(_queue, queue) || _queue.SequenceEqual(queue));

        internal void Sent(StateBroadcast frame)
        {
            if (_epoch == frame.State.Epoch && frame.State.Seq < _seq) return;
            _epoch = frame.State.Epoch;
            _seq = frame.State.Seq;
            _queue = frame.LocalQueue;
        }
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    private static int? Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Number &&
        item.TryGetInt32(out int v) ? v : null;

    internal readonly record struct LibraryRead(string Id, string Target, string Action)
    {
        internal string RateLimited() => JsonSerializer.Serialize(new
        {
            v = 1, type = "library", Id, Target, Action, status = "error",
            code = "RATE_LIMIT", items = Array.Empty<object>()
        }, Json);
    }

    internal readonly record struct Request(string? Type, bool QueueRefs = false, LibraryRead? Read = null);

    // Classify hello and the four concurrent read operations in one pass. Use the
    // same parser, field lookup and version checks as HandleAsync. In particular,
    // a duplicate field must never make a play look like a read to the socket.
    internal static Request Inspect(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 8 });
            var q = doc.RootElement;
            if (q.ValueKind != JsonValueKind.Object || Number(q, "v") != 1) return default;
            var type = Text(q, "type");
            if (type == "hello")
                return new Request(type, q.TryGetProperty("queueRefs", out var flag) && flag.ValueKind == JsonValueKind.True);
            if (type != "library" || Text(q, "id") is not { Length: > 0 and <= 96 } id ||
                Text(q, "target") is not { Length: > 0 and <= 96 } target) return new Request(type);
            var action = Text(q, "action");
            return action is "queue" or "playlists" or "open" or "more"
                ? new Request(type, Read: new LibraryRead(id, target, action)) : new Request(type);
        }
        catch (JsonException) { return default; }
    }

    private string Result(string? id, string code) => JsonSerializer.Serialize(new
    {
        v = 1, type = "result", id, status = code == "ok" ? "ok" : "error",
        code = code switch
        {
            "volumeUnavailable" => "NO_VOLUME",
            "staleSelection" => "STALE_STATE",
            _ => JsonNamingPolicy.SnakeCaseUpper.ConvertName(code)
        },
        snapshot().Seq
    }, Json);

    public async Task<string> HandleAsync(string message, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string? id = null;
        try
        {
            if (message.Length > 16384) return Result(null, "invalidArgument");
            using var doc = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 8 });
            var q = doc.RootElement;
            if (q.ValueKind != JsonValueKind.Object) return Result(null, "invalidArgument");
            id = Text(q, "id");
            if (id?.Length > 96) return Result(null, "invalidArgument");
            if (Number(q, "v") != 1) return Result(id, "versionMismatch");
            switch (Text(q, "type"))
            {
                case "hello": return Encode(snapshot());
                case "library" when library != null: return await library(q, cancellation);
                case "getArt":
                    var artId = Text(q, "artId");
                    if (string.IsNullOrEmpty(artId)) return Result(id, "invalidArgument");
                    var state = snapshot();
                    byte[]? data = null;
                    foreach (var src in state.Sources)
                        if (src.Id == state.Selected && src.ArtId == artId) { data = artwork(artId); break; }
                    if (data?.Length > 512 * 1024) data = null;
                    return JsonSerializer.Serialize(new { v = 1, type = "art", artId, data }, Json);
                case "command":
                    if (string.IsNullOrWhiteSpace(id)) return Result(id, "invalidArgument");
                    var current = snapshot();
                    if (Text(q, "epoch") != current.Epoch) return Result(id, "staleEpoch");
                    string? action = Text(q, "action"), mode = Text(q, "mode"), target = Text(q, "target");
                    string? volumeEpoch = Text(q, "volumeEpoch");
                    if (action == "setVolume" && (string.IsNullOrWhiteSpace(volumeEpoch) ||
                        volumeEpoch != current.VolumeEpoch)) return Result(id, "staleVolume");
                    if (_requests.TryGetValue(id, out var pending))
                        return pending.Body == message ? await pending.Reply.WaitAsync(cancellation)
                            : Result(id, "invalidArgument");
                    int? value = Number(q, "value");
                    if (action is not ("play" or "pause" or "previous" or "next" or "seek" or "selectSource" or "setVolume" or "playQueue")
                        || (action != "setVolume" && string.IsNullOrEmpty(target))
                        || target?.Length > 96
                        || (action == "playQueue" && (Text(q, "mediaId") is not { Length: > 0 and <= 96 }
                            || value != null || mode != null))
                        || (action == "setVolume" && value is not (>= 0 and <= 100))
                        || (action == "seek" && (value is not >= 0 || string.IsNullOrEmpty(Text(q,"mediaId"))))
                        || (action == "selectSource" && mode is not ("autoPlay" or "selectOnly")))
                        return Result(id, "invalidArgument");
                    if (_requests.Count >= 512) return Result(id, "busy");
                    var task = RunAsync(id, action, target, Text(q, "mediaId"), value, mode, volumeEpoch, cancellation);
                    _requests.Add(id, (message, task));
                    try { return await task; }
                    finally
                    {
                        if (task.IsCanceled) _requests.Remove(id);
                        else
                        {
                            _recent.Enqueue(id);
                            while (_recent.Count > 256) _requests.Remove(_recent.Dequeue());
                        }
                    }
                default: return Result(id, "unsupported");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (JsonException) { return Result(null, "invalidArgument"); }
        catch (Exception) { return Result(id, "commandFailed"); }
    }

    private async Task<string> RunAsync(string id, string action, string? target, string? mediaId,
        int? value, string? mode, string? volumeEpoch, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var code = await execute(action, target, mediaId, value, mode, volumeEpoch, cancellation);
        cancellation.ThrowIfCancellationRequested();
        return Result(id, code);
    }
}
