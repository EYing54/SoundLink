using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace SoundLink.Media;

/// <summary>
/// Windows is the single writer for media state. Construct and access on the WPF dispatcher.
/// All authenticated phone commands go through ExecuteAsync.
/// </summary>
public sealed class MediaEngine : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, IPlayer> _players = new();
    private readonly MediaControl _control;
    private readonly LocalPlayer _local;
    private readonly VolumeControl _volume = new(SystemVolume.Read, SystemVolume.Write);
    private Manager? _manager;
    private int _ticks;
    private bool _publishingSoon, _started, _connecting, _disposed;
    public MediaState State { get; private set; }
    public event Action<MediaState>? Changed;

    public MediaEngine()
    {
        _local = WindowsAudio.CreatePlayer(SchedulePublish);
        var launchers = DesktopLaunchers.Installed().Cast<ILaunchTarget>().Append(_local).ToArray();
        foreach (var launcher in launchers) _players.Add(launcher.Descriptor.Id, launcher);
        State = new() { VolumeEpoch = _volume.Epoch, Launchers = launchers.Select(l => l.Descriptor).ToArray() };
        _control = new MediaControl(_players);
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += Tick;
    }

    public async Task StartAsync()
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;
        _timer.Start();
        await Task.WhenAll(ConnectAsync(), PollVolumeAsync());
        Publish();
    }

    public byte[]? GetArt(string artId)
    {
        _dispatcher.VerifyAccess();
        if (_local.Image is { } cover && cover.Id == artId) return cover.Bytes;
        foreach (var player in _players.Values.OfType<WindowsPlayer>())
            if (player.Image is { } image && image.Id == artId) return image.Bytes;
        return null;
    }

    public async Task<string> ExecuteAsync(string action, string? target = null,
        string? mediaId = null, int? value = null, string? mode = null,
        string? volumeEpoch = null, CancellationToken cancellation = default)
    {
        _dispatcher.VerifyAccess();
        if (!_started || _disposed) return "unavailable";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (action == "setVolume")
            {
                if (value is null or < 0 or > 100) return "invalidArgument";
                return await _volume.WriteAsync(value.Value, volumeEpoch, timeout.Token);
            }
            if (_manager == null && target != _local.Descriptor.Id) return "unavailable";
            return await _control.ExecuteAsync(action, target, mediaId, value, mode, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return _disposed ? "unavailable" : cancellation.IsCancellationRequested ? "cancelled" : "timeout";
        }
        catch (Exception)
        {
            // Session handles can be revoked between checking capabilities and dispatch.
            if (_disposed) return "unavailable";
            if (action == "setVolume") return "volumeUnavailable";
            RefreshSessions();
            return target != null && !_players.ContainsKey(target) ? "sourceGone" : "commandFailed";
        }
        finally { Publish(); }
    }

    private async Task ConnectAsync()
    {
        if (_disposed || _connecting || _manager != null) return;
        _connecting = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var manager = await Manager.RequestAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
            if (manager == null || _disposed) return;
            _manager = manager;
            manager.SessionsChanged += OnSessionsChanged;
            manager.CurrentSessionChanged += OnCurrentChanged;
            RefreshSessions();
        }
        catch (Exception) { Detach(); }
        finally { _connecting = false; }
    }

    private void OnSessionsChanged(Manager sender, SessionsChangedEventArgs args) => PostRefresh();
    private void OnCurrentChanged(Manager sender, CurrentSessionChangedEventArgs args)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || _manager == null) return;
            try
            {
                var current = _manager.GetCurrentSession();
                var preferred = _players.Values.OfType<WindowsPlayer>().FirstOrDefault(p => p.Matches(current));
                _control.Reconcile(preferred?.Id);
                SchedulePublish();
            }
            catch (Exception) { RefreshSessions(); }
        });
    }

    private void PostRefresh()
    {
        if (!_dispatcher.HasShutdownStarted) _dispatcher.InvokeAsync(RefreshSessions);
    }

    private void RefreshSessions()
    {
        if (_manager == null || _disposed) return;
        try
        {
            var sessions = _manager.GetSessions();
            var current = _manager.GetCurrentSession();
            var present = new HashSet<string>();
            string? preferred = null;
            foreach (var session in sessions)
            {
                try
                {
                    // Two media sessions can have the same application ID.
                    var entry = _players.Values.OfType<WindowsPlayer>()
                        .FirstOrDefault(p => p.Matches(session));
                    if (entry == null)
                    {
                        entry = new WindowsPlayer(session, _dispatcher, SchedulePublish);
                        _players.Add(entry.Id, entry);
                    }
                    present.Add(entry.Id);
                    if (entry.Matches(current)) preferred = entry.Id;
                }
                catch (Exception) { /* An app can close while its session is being enumerated. */ }
            }
            foreach (string id in _players.Values.OfType<WindowsPlayer>().Select(p => p.Id)
                .Where(k => !present.Contains(k)).ToArray())
            {
                ((WindowsPlayer)_players[id]).Dispose();
                _players.Remove(id);
            }
            _control.Reconcile(preferred);
            SchedulePublish();
        }
        catch (Exception)
        {
            // Windows can revoke a manager after a shell restart. Try again on a later tick.
            Detach();
            SchedulePublish();
        }
    }

    private void SchedulePublish()
    {
        if (_publishingSoon || _disposed) return;
        _publishingSoon = true;
        _dispatcher.InvokeAsync(() =>
        {
            _publishingSoon = false;
            Publish();
        }, DispatcherPriority.Background);
    }

    private void Publish()
    {
        if (_disposed) return;
        if (_control.Selected is { } selected && _players.GetValueOrDefault(selected) is DesktopLaunchers)
            _control.Reconcile(null);
        var sources = _players.Values.Where(p => p is not ILaunchTarget target ||
                target.Descriptor.Id == _control.Selected || (p == _local && _local.Read().Queue.Count > 0))
            .Select(p => p.Read()).ToArray();
        if (State.Selected == _control.Selected && State.Volume == _volume.Percent &&
            State.VolumeEpoch == _volume.Epoch &&
            State.Sources.SequenceEqual(sources)) return;
        State = State with
        {
            Seq = State.Seq + 1,
            Selected = _control.Selected,
            Sources = sources,
            Volume = _volume.Percent,
            VolumeEpoch = _volume.Epoch
        };
        Changed?.Invoke(State);
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_disposed) return;
        // Smooth progress even for providers that only report a timeline on seek.
        if (++_ticks % 10 == 0)
        {
            if (_ticks % 30 == 0 && _local.Read().Playback == "playing") _local.SavePosition();
            if (_manager == null) _ = ConnectAsync();
            // Events own membership. Periodic checks only recover a missed event
            // or a disconnected manager; they must never churn IDs on a timer.
            else
            {
                try
                {
                    if (_manager.GetSessions().Count != _players.Values.OfType<WindowsPlayer>().Count()) RefreshSessions();
                }
                catch (Exception) { Detach(); }
            }
        }
        Publish();
        _ = PollVolumeAsync();
    }

    private async Task PollVolumeAsync()
    {
        if (await _volume.PollAsync()) SchedulePublish();
    }

    private void Detach()
    {
        if (_manager != null)
        {
            try { _manager.SessionsChanged -= OnSessionsChanged; } catch (Exception) { }
            try { _manager.CurrentSessionChanged -= OnCurrentChanged; } catch (Exception) { }
            _manager = null;
        }
        foreach (var player in _players.Values.OfType<WindowsPlayer>().ToArray())
        {
            player.Dispose();
            _players.Remove(player.Id);
        }
        _control.Reconcile(null);
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        _shutdown.Cancel();
        _shutdown.Dispose();
        _local.Dispose();
        Detach();
        Changed = null;
    }
}
