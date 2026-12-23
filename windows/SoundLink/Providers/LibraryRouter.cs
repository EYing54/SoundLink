using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SoundLink.Media;

namespace SoundLink.Providers;

// Dispatcher-owned. A ticket belongs to a single authenticated WebSocket,
// selection and authorization. No account data is included in broadcasts.
internal sealed class LibraryRouter(Func<MediaState> snapshot, IPlaybackLibrary spotify,
    IPlaybackLibrary youtube, GooglePlaylists? google = null) : IDisposable
{
    private sealed record Ticket(string Target, CancellationToken Session, long Expiry,
        LibraryRow? Row, Func<CancellationToken, Task<LibraryPage>>? More);
    private readonly Dictionary<string, Ticket> _tickets = new();
    private readonly Queue<string> _ticketOrder = new();
    private readonly Dictionary<(CancellationToken Session, string Id), string> _plays = new();
    private readonly Queue<(CancellationToken Session, string Id)> _playOrder = new();
    private readonly Queue<long> _calls = new();
    private CancellationTokenSource _selection = new();
    private string? _target;
    private bool _disposed;
    private readonly SemaphoreSlim _serial = new(1, 1);

    internal void Selected(string? target)
    {
        if (_target == target) return;
        _target = target;
        Invalidate();
    }

    internal void Invalidate()
    {
        _tickets.Clear();
        _ticketOrder.Clear();
        _plays.Clear();
        _playOrder.Clear();
        var old = _selection;
        if (!_disposed) _selection = new();
        old.Cancel();
        old.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Invalidate();
    }

    private static string? Text(JsonElement q, string field) =>
        q.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string? Resolve(MediaState state, string target)
    {
        if (state.Selected == target)
        {
            var row = state.Sources.FirstOrDefault(s => s.Id == target);
            return row?.LauncherId;
        }
        // With no media session a phone can still display a pinned launcher.
        if (state.Selected == null && state.Launchers.Any(l => l.Id == target)) return target;
        return null;
    }

    internal async Task<string> HandleAsync(JsonElement request, CancellationToken session)
    {
        session.ThrowIfCancellationRequested();
        string? id = Text(request, "id"), action = Text(request, "action"),
            target = Text(request, "target"), key = Text(request, "key");
        string Error(string code, string? hint = null) => JsonSerializer.Serialize(new
        {
            v = 1, type = "library", id, target, action, status = "error", code, hint, items = Array.Empty<object>()
        });
        if (_disposed || id is not { Length: > 0 and <= 96 } || target is not { Length: > 0 and <= 96 } ||
            action is not ("queue" or "playlists" or "open" or "more" or "play") ||
            (action is "open" or "more" or "play" ? key?.Length != 32 : key != null))
            return Error("INVALID_ARGUMENT");

        var state = snapshot();
        if (Text(request, "epoch") != state.Epoch) return Error("STALE_STATE");
        Selected(state.Selected);
        string? providerId = Resolve(state, target);
        var provider = providerId switch
        {
            "launch:spotify" => spotify,
            "launch:ytmusic" => youtube,
            _ => null
        };
        if (provider == null) return Error("STALE_STATE");
        if (action == "play" && _plays.TryGetValue((session, id), out var prior))
            return prior == key ? Success() : Error("INVALID_ARGUMENT");

        long now = Environment.TickCount64;
        while (_calls.TryPeek(out var first) && now - first >= 60_000) _calls.Dequeue();
        if (_calls.Count >= 90) return Error("RATE_LIMIT");
        _calls.Enqueue(now);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session, _selection.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        bool acquired = false;
        try
        {
            await _serial.WaitAsync(ct);
            acquired = true;
            ct.ThrowIfCancellationRequested();
            if (Resolve(snapshot(), target) != providerId) return Error("STALE_STATE");
            var time = Environment.TickCount64;
            foreach (var old in _tickets.Where(p => p.Value.Expiry <= time || p.Value.Session.IsCancellationRequested)
                         .Select(p => p.Key).ToArray()) _tickets.Remove(old);
            var ticket = key == null ? null : _tickets.GetValueOrDefault(key);
            if (key != null && (ticket == null || ticket.Session != session || ticket.Target != target))
                return Error("STALE_MEDIA");

            if (action == "play")
            {
                if (_plays.TryGetValue((session, id), out var completed))
                    return completed == key ? Success() : Error("INVALID_ARGUMENT");
                if (ticket?.Row?.Play is not { } play) return Error("UNSUPPORTED");
                await play(ct);
                ct.ThrowIfCancellationRequested();
                if (_playOrder.Count >= 512) _plays.Remove(_playOrder.Dequeue());
                _playOrder.Enqueue((session, id));
                _plays[(session, id)] = key!;
                return Success();
            }

            LibraryPage result = action switch
            {
                "queue" => await provider.QueueAsync(ct),
                "playlists" when provider == youtube && google != null => await google.PlaylistsAsync(ct),
                "playlists" => await provider.PlaylistsAsync(ct),
                "open" when ticket?.Row?.Open is { } open => await open(ct),
                "more" when ticket?.More is { } more => await more(ct),
                _ => throw new LibraryException("UNSUPPORTED")
            };
            ct.ThrowIfCancellationRequested();
            if (Resolve(snapshot(), target) != providerId) return Error("STALE_STATE");
            if (result.Items.Count > 500) return Error("FAILED");
            string Issue(LibraryRow? row, Func<CancellationToken, Task<LibraryPage>>? next)
            {
                if (_ticketOrder.Count >= 4096) _tickets.Remove(_ticketOrder.Dequeue());
                string token = Guid.NewGuid().ToString("N");
                _ticketOrder.Enqueue(token);
                _tickets[token] = new Ticket(target, session, Environment.TickCount64 + 900_000, row, next);
                return token;
            }
            var items = result.Items.Select(row => new
            {
                id = Issue(row, null), title = Clip(row.Title, 512), artist = Clip(row.Artist, 256),
                current = row.Current, canPlay = row.Play != null, canOpen = row.Open != null
            }).ToArray();
            return JsonSerializer.Serialize(new
            {
                v = 1, type = "library", id, target, action, status = "ok", code = "OK",
                hint = Clip(result.Hint, 512), items, more = result.More == null ? null : Issue(null, result.More)
            });
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return Error(_disposed || Resolve(snapshot(), target) != providerId ? "STALE_STATE" : "TIMEOUT"); }
        catch (LibraryException e) { return Error(e.Code, Clip(e.Hint, 512)); }
        catch (System.Net.Http.HttpRequestException) { return Error("OFFLINE"); }
        catch (Exception) { return Error("FAILED"); }
        finally { if (acquired) _serial.Release(); }

        string Success() => JsonSerializer.Serialize(new
        {
            v = 1, type = "library", id, target, action, status = "ok", code = "OK", items = Array.Empty<object>()
        });
    }

    private static string? Clip(string? value, int size) =>
        value != null && value.Length > size ? value[..size] : value;
}
