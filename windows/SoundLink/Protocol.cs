using System;
using System.Collections.Generic;
using System.Text.Json;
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

    public static string Encode(MediaState s) => JsonSerializer.Serialize(new
    {
        v = 1, type = "state", s.Epoch, s.Seq, s.Selected, s.Volume, s.VolumeEpoch, s.Sources, s.Launchers
    }, Json);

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

    // Classify only the four read operations for concurrent dispatch. Use the
    // same parser, field lookup and version checks as HandleAsync. In particular,
    // a duplicate field must never make a play look like a read to the socket.
    internal static LibraryRead? GetLibraryRead(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 8 });
            var q = doc.RootElement;
            if (q.ValueKind != JsonValueKind.Object || Number(q, "v") != 1 || Text(q, "type") != "library" ||
                Text(q, "id") is not { Length: > 0 and <= 96 } id ||
                Text(q, "target") is not { Length: > 0 and <= 96 } target) return null;
            var action = Text(q, "action");
            return action is "queue" or "playlists" or "open" or "more"
                ? new LibraryRead(id, target, action) : null;
        }
        catch (JsonException) { return null; }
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
