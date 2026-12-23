using SoundLink;
using SoundLink.Media;
using SoundLink.Providers;

// Do not involve accounts, desktop players or external HTTP. Everything above
// the provider boundary, including per-WebSocket handles, is production code.
internal sealed class LibraryProbe : IDisposable
{
    private MediaState _state = new()
    {
        Selected = "music",
        Sources =
        [
            new MediaSource { Id = "music", App = "Spotify", LauncherId = "launch:spotify" },
            new MediaSource { Id = "video", App = "YouTube Music", LauncherId = "launch:ytmusic" }
        ]
    };
    private readonly LibraryRouter _router;
    private readonly List<string> _plays = [];
    public string Plays => string.Join(',', _plays);
    public Protocol Protocol { get; }

    public LibraryProbe()
    {
        _router = new(() => _state, new Library("Spotify", _plays), new Library("YouTube Music", _plays));
        Protocol = new Protocol(() => _state, _ => null, (action, target, _, _, mode, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (action != "selectSource" || mode != "selectOnly" ||
                !_state.Sources.Any(source => source.Id == target)) return Task.FromResult("unsupported");
            _state = _state with { Selected = target, Seq = _state.Seq + 1 };
            _router.Selected(target);
            return Task.FromResult("ok");
        }, _router.HandleAsync);
    }

    public void Dispose() => _router.Dispose();

    private sealed class Library(string name, List<string> plays) : IPlaybackLibrary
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

        public Task<LibraryPage> PlaylistsAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (name == "YouTube Music")
                throw new LibraryException("AUTH_REQUIRED", "请先授权自建歌单。");
            return Task.FromResult(new LibraryPage([
                new LibraryRow("收藏歌单", Open: _ => Task.FromResult(new LibraryPage([
                    Track("星河"), new LibraryRow("已下架")
                ])))
            ]));
        }
    }
}
