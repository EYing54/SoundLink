using SoundLink;
using SoundLink.Media;
using SoundLink.Providers;

// Do not involve accounts, desktop players or external HTTP. Everything above
// the provider boundary, including per-WebSocket handles, is production code.
internal sealed class LibraryProbe : IDisposable
{
    private MediaState _state = new()
    {
        Selected = "music", Volume = 20,
        Sources =
        [
            new MediaSource { Id = "music", App = "Spotify", LauncherId = "launch:spotify" },
            new MediaSource { Id = "video", App = "YouTube Music", LauncherId = "launch:ytmusic" }
        ]
    };
    private readonly LibraryRouter _router;
    private readonly List<string> _plays = [];
    public string Plays => string.Join(',', _plays);
    private readonly Protocol _protocol;
    // Mirror the production dispatcher's single-threaded execution of
    // synchronous sections without blocking it across provider awaits.
    private readonly ConcurrentExclusiveSchedulerPair _dispatcher = new();
    public Task<string> HandleAsync(string text, CancellationToken ct) =>
        Task.Factory.StartNew(() => _protocol.HandleAsync(text, ct), ct,
            TaskCreationOptions.DenyChildAttach, _dispatcher.ExclusiveScheduler).Unwrap();

    public sealed class PendingList
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private PendingList? _next;
    public PendingList HoldList() => _next = new PendingList();

    private async Task WaitForListAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _next, null) is not { } pending) return;
        pending.Started.SetResult();
        try { await pending.Release.Task.WaitAsync(ct); }
        finally { pending.Finished.SetResult(ct.IsCancellationRequested); }
    }

    public LibraryProbe()
    {
        _router = new(() => _state, new Library("Spotify", _plays, WaitForListAsync),
            new Library("YouTube Music", _plays, WaitForListAsync));
        _protocol = new Protocol(() => _state, _ => null, (action, target, _, value, mode, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (action == "pause" && target == _state.Selected || action == "setVolume")
            {
                _state = _state with { Volume = value ?? _state.Volume, Seq = _state.Seq + 1 };
                return Task.FromResult("ok");
            }
            if (action != "selectSource" || mode != "selectOnly" ||
                !_state.Sources.Any(source => source.Id == target)) return Task.FromResult("unsupported");
            _state = _state with { Selected = target, Seq = _state.Seq + 1 };
            _router.Selected(target);
            return Task.FromResult("ok");
        }, _router.HandleAsync);
    }

    public void Dispose()
    {
        _router.Dispose();
        _dispatcher.Complete();
    }

    private sealed class Library(string name, List<string> plays,
        Func<CancellationToken, Task> waitForList) : IPlaybackLibrary
    {
        public bool Connected => true;
        public void Disconnect() { }
        public void Dispose() { }

        private LibraryRow Track(string title, bool current = false) =>
            new(title, name, current, Play: ct =>
            {
                ct.ThrowIfCancellationRequested();
                plays.Add(name + "/" + title);
                return Task.CompletedTask;
            });

        public Task<LibraryPage> QueueAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new LibraryPage([Track("夜航", true), Track("雨声")],
                More: _ => Task.FromResult(new LibraryPage([Track("清晨")])), Hint: "已加载队列"));
        }

        public async Task<LibraryPage> PlaylistsAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (name == "YouTube Music")
                throw new LibraryException("AUTH_REQUIRED", "请先授权自建歌单。");
            await waitForList(ct);
            return new LibraryPage([
                new LibraryRow("收藏歌单", Open: _ => Task.FromResult(new LibraryPage([
                    Track("星河"), new LibraryRow("已下架")
                ])))
            ]);
        }
    }
}
