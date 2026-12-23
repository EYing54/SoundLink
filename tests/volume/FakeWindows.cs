// Only the Windows API boundary is replaced. The real command parser, engine,
// endpoint guard and state publisher are compiled from the application.
namespace SoundLink.Media
{
    internal abstract class DesktopLaunchers
    {
        public static IEnumerable<ILaunchTarget> Installed() => [];
    }

    internal static class WindowsAudio
    {
        public static string Folder { get; set; } = "";
        public static LocalPlayer CreatePlayer(Action changed) => new(changed, Folder, "",
            () => new Decoder(), (_, _) => Task.FromResult<Artwork?>(null));

        private sealed class Decoder : ILocalAudio
        {
            public event Action? Failed { add { } remove { } }
            public event Action? Ended { add { } remove { } }
            public long PositionMs { get; set; }
            public long DurationMs => 120000;
            public Task<bool> OpenAsync(string path, CancellationToken ct) => Task.FromResult(File.Exists(path));
            public void Play() { }
            public void Pause() { }
            public void Dispose() { }
        }
    }

    internal static class SystemVolume
    {
        public static VolumeReading Current = new("speaker", 20);
        public static int Writes;
        public static VolumeReading Read() => Current;
        public static VolumeReading Write(string expected, int percent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (expected == Current.DeviceId)
            {
                Current = new(Current.DeviceId, percent);
                ++Writes;
            }
            return Current;
        }
    }
    internal sealed class WindowsPlayer : IPlayer
    {
        public WindowsPlayer(object session, object dispatcher, Action changed) => Id = (string)session;
        public string Id { get; }
        public Artwork? Image => null;
        public bool Matches(object? other) => other as string == Id;
        public MediaSource Read() => new() { Id = Id, App = "External", Playback = "paused" };
        public Task<bool> SendAsync(string action, int? value, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }
}

namespace System.Windows.Threading
{
    public enum DispatcherPriority { Background }
    public sealed class Dispatcher
    {
        public static Dispatcher CurrentDispatcher => new();
        public void VerifyAccess() { }
        public bool HasShutdownStarted => false;
        public void InvokeAsync(Action action, DispatcherPriority priority = default) => action();
    }
    public sealed class DispatcherTimer
    {
        public DispatcherTimer(DispatcherPriority priority, Dispatcher dispatcher) { }
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
    }
}

namespace Windows.Media.Control
{
    using Manager = global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
    public sealed class SessionsChangedEventArgs { }
    public sealed class CurrentSessionChangedEventArgs { }
    public sealed class GlobalSystemMediaTransportControlsSessionManager
    {
        public static Manager Latest { get; private set; } = null!;
        public static Manager RequestAsync() => Latest = new();
        public Task<Manager> AsTask(CancellationToken ct) => Task.FromResult(this);
        public event Action<Manager, SessionsChangedEventArgs>? SessionsChanged;
        public event Action<Manager, CurrentSessionChangedEventArgs>? CurrentSessionChanged { add { } remove { } }
        private string? _current;
        public void SetSession(string? id)
        {
            _current = id;
            SessionsChanged?.Invoke(this, new SessionsChangedEventArgs());
        }
        public List<object> GetSessions() => _current == null ? [] : [_current];
        public object? GetCurrentSession() => _current;
    }
}
