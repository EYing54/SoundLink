using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace SoundLink.Media;

internal sealed class WindowsPlayer : IPlayer, IDisposable
{
    private Session Native { get; }
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public Artwork? Image => _details.Image;
    private readonly Dispatcher _dispatcher;
    private readonly Action _changed;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _metadataRead;
    private string _app;
    private readonly string _appId;
    private string? _rejectedSeek;
    private readonly MediaDetails _details = new();
    private readonly TimelineClock _clock = new();
    private string _playback = "stopped";
    private bool _disposed;

    public WindowsPlayer(Session session, Dispatcher dispatcher, Action changed)
    {
        Native = session;
        _dispatcher = dispatcher;
        _changed = changed;
        string appId = _appId = session.SourceAppUserModelId ?? "";
        _app = ArtworkLoader.AppName(appId);
        try
        {
            Native.MediaPropertiesChanged += OnMetadata;
            Native.PlaybackInfoChanged += OnPlayback;
            Native.TimelinePropertiesChanged += OnTimeline;
        }
        catch
        {
            Dispose();
            throw;
        }
        _ = ResolveAppAsync(appId);
        _ = RefreshMetadataAsync(_details.Invalidate());
    }

    // WinRT projections of a single object can be distinct managed wrappers.
    // Compare the canonical IUnknown while holding both WinRT references alive.
    // AUMID would merge separate sessions and alias a restarted application.
    public bool Matches(Session? other)
    {
        if (other == null) return false;
        if (ReferenceEquals(Native, other)) return true;
        IntPtr a = IntPtr.Zero, b = IntPtr.Zero;
        var iid = new Guid("00000000-0000-0000-C000-000000000046");
        try
        {
            return Marshal.QueryInterface(((WinRT.IWinRTObject)Native).NativeObject.ThisPtr,
                       in iid, out a) == 0 &&
                   Marshal.QueryInterface(((WinRT.IWinRTObject)other).NativeObject.ThisPtr,
                       in iid, out b) == 0 && a == b;
        }
        catch (Exception) { return false; }
        finally
        {
            if (a != IntPtr.Zero) Marshal.Release(a);
            if (b != IntPtr.Zero) Marshal.Release(b);
            GC.KeepAlive(Native);
            GC.KeepAlive(other);
        }
    }

    private void OnMetadata(Session sender, MediaPropertiesChangedEventArgs args)
    {
        int version = _details.Invalidate();
        Post(() => _ = RefreshMetadataAsync(version));
    }

    private void OnPlayback(Session sender, PlaybackInfoChangedEventArgs args) => Post(_changed);
    private void OnTimeline(Session sender, TimelinePropertiesChangedEventArgs args) => Post(_changed);

    private void Post(Action action)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.InvokeAsync(() => { if (!_disposed) action(); });
    }

    private async Task ResolveAppAsync(string appId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        try
        {
            var (name, icon) = await Task.Run(() => ArtworkLoader.ResolveAppAsync(appId, ct), ct).WaitAsync(ct);
            if (_disposed) return;
            _app = name;
            _details.Icon = icon;
            _changed();
        }
        catch (Exception) { /* Fall back to the normalized app ID and a generic UI icon. */ }
    }

    private async Task RefreshMetadataAsync(int version)
    {
        if (!_details.Begin(version)) return;
        _clock.MetadataChanged();
        _metadataRead?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _metadataRead = request;
        var ct = request.Token;
        _changed();
        try
        {
            var metadata = await _details.LoadAsync<GlobalSystemMediaTransportControlsSessionMediaProperties>(
                version, async token => await Native.TryGetMediaPropertiesAsync().AsTask(token), ct);
            if (_disposed || metadata == null) return;
            if (!_details.SetText(version, Text(metadata.Title),
                Text(metadata.Artist) ?? Text(metadata.AlbumArtist) ?? Text(metadata.Subtitle))) return;
            _changed();
            var reference = metadata.Thumbnail;
            if (reference == null) return;
            request.CancelAfter(TimeSpan.FromSeconds(6));
            var cover = await Task.Run(() => ArtworkLoader.LoadAsync(reference, false, ct), ct).WaitAsync(ct);
            if (!_disposed && _details.SetCover(version, cover)) _changed();
        }
        catch (Exception) { /* A player may supply controls but no usable metadata or image. */ }
        finally
        {
            if (ReferenceEquals(request, _metadataRead)) _metadataRead = null;
        }
    }

    private static string? Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        return value.Length > 512 ? value[..512] : value;
    }

    private MediaTimeline? Timeline(double rate, bool boundsOnly = false)
    {
        try
        {
            var t = Native.GetTimelineProperties();
            if (t == null) return null;
            var sample = new TimelineSample((long)t.StartTime.TotalMilliseconds, (long)t.EndTime.TotalMilliseconds,
                (long)t.Position.TotalMilliseconds, (long)t.MinSeekTime.TotalMilliseconds,
                (long)t.MaxSeekTime.TotalMilliseconds, t.LastUpdatedTime);
            return boundsOnly ? sample.Bounds : _clock.Read(sample, _playback == "playing", rate,
                Environment.TickCount64, DateTimeOffset.UtcNow);
        }
        catch (Exception) { return null; }
    }

    public MediaSource Read()
    {
        string? mediaId = _details.MediaId;
        var image = Image;
        var basic = new MediaSource
        {
            Id = Id, App = _app, MediaId = mediaId, LauncherId = DesktopLaunchers.Identify(_appId, _app),
            Title = mediaId == null ? null : _details.Title, Artist = mediaId == null ? null : _details.Artist,
            ArtId = image?.Id, IsIcon = image != null && ReferenceEquals(image, _details.Icon), Playback = _playback
        };
        try
        {
            var info = Native.GetPlaybackInfo();
            if (info == null) return basic;
            _playback = info.PlaybackStatus switch
            {
                Status.Playing => "playing",
                Status.Paused => "paused",
                Status.Changing => _playback,
                _ => "stopped"
            };
            double rate = info.PlaybackRate ?? 1;
            if (!double.IsFinite(rate)) rate = 1;
            var timeline = Timeline(rate);
            var controls = info.Controls;
            bool toggle = controls.IsPlayPauseToggleEnabled;
            return basic with
            {
                Playback = _playback, Rate = rate,
                DurationMs = timeline?.DurationMs, PositionMs = timeline?.PositionMs,
                CanPlay = controls.IsPlayEnabled || toggle, CanPause = controls.IsPauseEnabled || toggle,
                CanPrevious = controls.IsPreviousEnabled, CanNext = controls.IsNextEnabled,
                CanSeek = mediaId != null && timeline?.CanRequestSeek(controls.IsPlaybackPositionEnabled,
                    Browser, _rejectedSeek == mediaId) == true
            };
        }
        catch (Exception) { return basic; }
    }

    private bool Browser => _appId.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
        _app.Equals("Google Chrome", StringComparison.OrdinalIgnoreCase) ||
        _app.Equals("Chrome", StringComparison.OrdinalIgnoreCase);

    public bool Confirms(bool playing)
    {
        try
        {
            var status = Native.GetPlaybackInfo()?.PlaybackStatus;
            return playing ? status == Status.Playing : status is Status.Paused or Status.Stopped or Status.Closed;
        }
        catch (Exception) { return false; }
    }

    public async Task<bool> SendAsync(string action, int? value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed) return false;
        var info = Native.GetPlaybackInfo();
        var controls = info.Controls;
        var timeline = action == "seek" ? Timeline(0, boundsOnly: true) : null;
        string? media = _details.MediaId;
        ct.ThrowIfCancellationRequested();
        var request = action switch
        {
            "play" when controls.IsPlayEnabled => Native.TryPlayAsync(),
            "pause" when controls.IsPauseEnabled => Native.TryPauseAsync(),
            "play" when controls.IsPlayPauseToggleEnabled && info.PlaybackStatus is Status.Stopped or Status.Paused
                => Native.TryTogglePlayPauseAsync(),
            "pause" when controls.IsPlayPauseToggleEnabled && info.PlaybackStatus == Status.Playing
                => Native.TryTogglePlayPauseAsync(),
            "next" when controls.IsNextEnabled => Native.TrySkipNextAsync(),
            "previous" when controls.IsPreviousEnabled => Native.TrySkipPreviousAsync(),
            "seek" when media != null && timeline is { } range && value.HasValue &&
                range.CanRequestSeek(controls.IsPlaybackPositionEnabled, Browser, _rejectedSeek == media)
                => Native.TryChangePlaybackPositionAsync(range.SeekTicks(value.Value)),
            _ => null
        };
        bool ok;
        try { ok = request != null && await request.AsTask(ct).WaitAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException && action == "seek" && Browser &&
                                   !controls.IsPlaybackPositionEnabled)
        {
            _rejectedSeek = media;
            return false;
        }
        if (action != "seek" || controls.IsPlaybackPositionEnabled || !Browser ||
            timeline is not { } bounds || value is not { } position) return ok;

        // A dispatched message need not have a listener on this page.
        // Avoid showing a successful seek solely because Windows accepted it.
        long expected = Math.Clamp(position, bounds.MinMs, bounds.MaxMs);
        for (int i = 0; ok && i < 10 && !_disposed && media == _details.MediaId; i++)
        {
            await Task.Delay(100, ct);
            if (!_disposed && Read().PositionMs is { } reported && Math.Abs(reported - expected) <= 1600)
                return true;
        }
        _rejectedSeek = media;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        try { Native.MediaPropertiesChanged -= OnMetadata; } catch (Exception) { }
        try { Native.PlaybackInfoChanged -= OnPlayback; } catch (Exception) { }
        try { Native.TimelinePropertiesChanged -= OnTimeline; } catch (Exception) { }
    }
}
