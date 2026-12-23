using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Media;

internal interface IPlayer
{
    MediaSource Read();
    Task<bool> SendAsync(string action, int? value, CancellationToken ct);
    bool Confirms(bool playing) => (Read().Playback == "playing") == playing;
}

internal interface ILaunchTarget : IPlayer
{
    Launcher Descriptor { get; }
    Task<string> PrepareAsync(CancellationToken ct);
}

internal interface IQueuePlayer : IPlayer
{
    Task<bool> PlayItemAsync(string id, CancellationToken ct);
}

/// <summary>
/// One shared selection for paired phones. Only user commands initiate playback.
/// The engine owns the dictionary and mutates it on the same dispatcher as this class.
/// </summary>
internal sealed class MediaControl(IReadOnlyDictionary<string, IPlayer> players)
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Dictionary<long, CancellationToken> _queuedSelections = new();
    private long _intent, _lastSelection;
    private bool _userSelected, _switching;
    public string? Selected { get; private set; }

    public void Reconcile(string? current)
    {
        if (_userSelected && Selected != null && players.ContainsKey(Selected))
        {
            // Only follow the app the user explicitly requested. A different
            // app becoming current must not steal a pending selection.
            if (players[Selected] is ILaunchTarget)
                Selected = LaunchedSession(Selected)?.Read().Id ?? Selected;
            return;
        }
        _userSelected = false;
        IPlayer? system = current != null ? players.GetValueOrDefault(current) : null;
        Selected = (system?.Read().Playback == "playing" ? system :
            players.Values.FirstOrDefault(p => p.Read().Playback == "playing") ??
            system ?? players.Values.FirstOrDefault(p => p is not ILaunchTarget) ??
            // A prepared queue is a usable source even when paused. Never
            // implicitly select an unprepared launcher or open an application.
            players.Values.FirstOrDefault(p => p is IQueuePlayer && p.Read().MediaId != null))?.Read().Id;
    }

    private IPlayer? LaunchedSession(string launcher) =>
        players.Values.FirstOrDefault(p => p is not ILaunchTarget && p.Read().LauncherId == launcher);

    public async Task<string> ExecuteAsync(string action, string? target, string? mediaId,
        int? value, string? mode, CancellationToken ct)
    {
        if (action is not ("selectSource" or "play" or "pause" or "previous" or "next" or "seek" or "playQueue")
            || string.IsNullOrEmpty(target)) return "invalidArgument";
        if (!players.TryGetValue(target, out var player)) return "sourceGone";
        if (action == "selectSource" && mode is not (null or "autoPlay" or "selectOnly"))
            return "invalidArgument";
        if (action == "seek" && (value is null or < 0 || string.IsNullOrEmpty(mediaId)))
            return "invalidArgument";
        if (action == "playQueue" && string.IsNullOrWhiteSpace(mediaId)) return "invalidArgument";

        ct.ThrowIfCancellationRequested();
        bool selecting = action == "selectSource";
        bool replacingSwitch = _switching;
        long intent = selecting ? ++_intent : _intent;
        if (selecting) _queuedSelections.Add(intent, ct);
        try { await _serial.WaitAsync(ct); }
        finally { if (selecting) _queuedSelections.Remove(intent); }
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!Exists(target, player)) return "sourceGone";
            if (Superseded(intent)) return "staleSelection";
            if (player is ILaunchTarget launcher && (selecting || action == "play") &&
                (player is not IQueuePlayer || player.Read().MediaId == null || selecting))
            {
                if (!selecting && Selected != target && Selected != null) return "staleSelection";
                var live = LaunchedSession(target);
                if (live == null)
                {
                    string result = await launcher.PrepareAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (Superseded(intent)) return "staleSelection";
                    if (result != "ok") return result;
                    live = LaunchedSession(target);
                }
                if (player is not IQueuePlayer && live == null)
                {
                    Selected = target;
                    _userSelected = true;
                    if (selecting && mode != "autoPlay") return "ok";
                    // The old app continues playing until the target has a real
                    // session. Don't schedule a delayed play after a disconnect.
                    for (int i = 0; i < 28 && live == null; i++)
                    {
                        await Task.Delay(100, ct);
                        if (Superseded(intent)) return "staleSelection";
                        live = LaunchedSession(target);
                    }
                    if (live == null) return "sessionPending";
                }
                if (live != null)
                {
                    player = live;
                    target = live.Read().Id;
                    replacingSwitch = true;
                }
                if (!selecting)
                {
                    Selected = target;
                    _userSelected = true;
                }
            }
            if (selecting)
            {
                _lastSelection = intent;
                _switching = mode == "autoPlay";
                try { return await SelectAsync(target, player, !_switching, replacingSwitch, intent, ct); }
                finally { _switching = false; }
            }

            if (target != Selected) return "staleSelection";
            MediaSource s = player.Read();
            if (action == "playQueue")
            {
                if (player is not IQueuePlayer queue) return "unsupported";
                if (!s.Queue.Any(item => item.Id == mediaId)) return "staleMedia";
                bool started = await queue.PlayItemAsync(mediaId!, ct);
                ct.ThrowIfCancellationRequested();
                if (Superseded(intent)) return "staleSelection";
                return started ? "ok" : "playFailed";
            }
            if (mediaId != null && mediaId != s.MediaId) return "staleMedia";
            if ((action == "play" && s.Playback == "playing") ||
                (action == "pause" && s.Playback != "playing")) return "ok";
            if (!(action switch
            {
                "play" => s.CanPlay, "pause" => s.CanPause, "next" => s.CanNext,
                "previous" => s.CanPrevious, "seek" => s.CanSeek && value <= s.DurationMs,
                _ => false
            })) return "unsupported";
            ct.ThrowIfCancellationRequested();
            bool ok = await player.SendAsync(action, value, ct);
            ct.ThrowIfCancellationRequested();
            if (!Exists(target, player)) return "sourceGone";
            if (Superseded(intent)) return "staleSelection";
            if (action == "seek" && mediaId != player.Read().MediaId) return "staleMedia";
            if (!ok && action == "seek" && !player.Read().CanSeek) return "unsupported";
            return ok ? "ok" : "commandFailed";
        }
        finally
        {
            _serial.Release();
        }
    }

    private bool Exists(string id, IPlayer player) =>
        players.TryGetValue(id, out var live) && ReferenceEquals(live, player);

    // A phone disconnected while waiting in the queue must not supersede a
    // still-valid local operation. This collection is owned by the dispatcher.
    private bool Superseded(long intent) => intent < _lastSelection ||
        _queuedSelections.Any(s => s.Key > intent && !s.Value.IsCancellationRequested);

    private async Task<string> SelectAsync(string target, IPlayer next, bool only,
        bool replacingSwitch, long intent, CancellationToken ct)
    {
        // Returning to A while A -> B is still pausing A is a new playback
        // request, even though A may still be the selected control target.
        if (only || (Selected == target && !replacingSwitch))
        {
            Selected = target;
            _userSelected = true;
            return "ok";
        }

        var destination = next.Read();
        if (destination.Playback != "playing" && !destination.CanPlay) return "unsupported";
        // After selectOnly, selection and actual playback may differ. Never pause
        // an arbitrary application, or start another, if the old source is ambiguous.
        var playing = players.Values.Where(p => p != next && p.Read().Playback == "playing")
            .Take(2).ToArray();
        if (playing.Length > 1) return "ambiguousPlayback";
        IPlayer? old = playing.FirstOrDefault();

        if (old != null)
        {
            var previous = old.Read();
            if (!previous.CanPause) return "unsupported";
            ct.ThrowIfCancellationRequested();
            if (!await old.SendAsync("pause", null, ct) ||
                !await ConfirmAsync(previous.Id, old, false, ct))
                return Superseded(intent) ? "staleSelection" : "pauseFailed";
        }
        ct.ThrowIfCancellationRequested();
        if (Superseded(intent)) return "staleSelection";
        if (!Exists(target, next)) return "sourceGone";
        // A third party can start or resume playback while pause is in flight.
        if (players.Values.Any(p => p != next && p.Read().Playback == "playing"))
            return "ambiguousPlayback";
        ct.ThrowIfCancellationRequested();
        Selected = target;
        _userSelected = true;
        // Keep the intended target selected if it cannot start. Display the
        // real stopped state and let the user retry instead of replaying both.
        var now = next.Read();
        if (now.Playback == "playing") return "ok";
        if (!now.CanPlay) return "unsupported";
        ct.ThrowIfCancellationRequested();
        bool started = await next.SendAsync("play", null, ct) &&
            await ConfirmAsync(target, next, true, ct);
        ct.ThrowIfCancellationRequested();
        if (!Exists(target, next)) return "sourceGone";
        if (Superseded(intent)) return "staleSelection";
        return started ? "ok" : "playFailed";
    }

    private async Task<bool> ConfirmAsync(string id, IPlayer player, bool playing, CancellationToken ct)
    {
        // Even a superseded request must let an already-issued native action
        // settle before the next request inspects playback. Revocation still
        // cancels the wait immediately.
        for (int attempt = 0; attempt <= 16; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!Exists(id, player)) return !playing;
            if (player.Confirms(playing)) return true;
            if (attempt < 16) await Task.Delay(75, ct);
        }
        return false;
    }
}
