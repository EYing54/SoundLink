using SoundLink;
using SoundLink.Media;

// Drive the real Protocol -> MediaControl path. A controllable player keeps
// either the remote pause or a preceding local command in flight.
sealed class DelayedMedia
{
    private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> _actions = [];
    private readonly Task<string>? _local;
    public Protocol Protocol { get; }

    public DelayedMedia(bool queued)
    {
        var control = new MediaControl(new Dictionary<string, IPlayer>
        {
            ["a"] = new Player("a", true, _actions, _release.Task),
            ["b"] = new Player("b", false, _actions, Task.CompletedTask)
        });
        control.Reconcile("a");
        if (queued)
            _local = control.ExecuteAsync("next", "a", "track", null, null, CancellationToken.None);
        var state = new MediaState { Epoch = "test", Selected = "a" };
        Protocol = new Protocol(() => state, _ => null, async (action, target, media, value, mode, _, ct) =>
        {
            var command = control.ExecuteAsync(action, target, media, value, mode, ct);
            if (!command.IsCompleted) _arrived.TrySetResult();
            try { return await command; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _cancelled.TrySetResult();
                throw;
            }
        });
    }

    public async Task<string> Arrived()
    {
        await _arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return string.Join(' ', _actions);
    }

    public async Task<string> Finish()
    {
        // Cancellation must unblock the remote command even if the local
        // player has not yet responded. The local operation must survive.
        await _cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _release.SetResult();
        if (_local != null && await _local.WaitAsync(TimeSpan.FromSeconds(5)) != "ok")
            throw new InvalidOperationException("Revocation cancelled a local command");
        return string.Join(' ', _actions);
    }

    private sealed class Player(string id, bool playing, List<string> actions, Task delay) : IPlayer
    {
        private MediaSource _state = new()
        {
            Id = id, App = id, MediaId = "track", Playback = playing ? "playing" : "paused",
            CanPause = true, CanPlay = true, CanNext = true
        };

        public MediaSource Read() => _state;
        public async Task<bool> SendAsync(string action, int? value, CancellationToken ct)
        {
            actions.Add(id + "." + action);
            await delay.WaitAsync(ct);
            if (action is "pause" or "play")
                _state = _state with { Playback = action == "play" ? "playing" : "paused" };
            return true;
        }
    }
}
