using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Media;

internal interface ILocalAudio : IDisposable
{
    event Action? Failed;
    event Action? Ended;
    Task<bool> OpenAsync(string path, CancellationToken ct);
    long PositionMs { get; set; }
    long DurationMs { get; }
    void Play();
    void Pause();
}

// Queue membership and bookmarks are independent of the OS decoder.
internal sealed class LocalPlayer(Action changed, string directory, string resumePath,
    Func<ILocalAudio> createAudio, Func<Track, CancellationToken, Task<Artwork?>> loadCover)
    : ILaunchTarget, IQueuePlayer, IDisposable
{
    public Launcher Descriptor { get; } = new("launch:local", "本地音乐",
        "将音频放入电脑的「音乐\\SoundLink」文件夹，按文件名播放前 100 首，自动记住进度。");
    private Track[] _tracks = [];
    private QueueItem[] _queue = [];
    private int _index;
    private bool _playing, _ready, _disposed;
    private long _resumeMs, _durationMs;
    private string? _mediaId;
    private ILocalAudio? _player;
    private CancellationTokenSource? _art;
    public Artwork? Image { get; private set; }
    private Track? Track { get; set; }
    private long Position => _ready && _player != null ? _player.PositionMs : _resumeMs;

    public async Task<string> PrepareAsync(CancellationToken ct)
    {
        var tracks = await Task.Run(() => MediaFiles.Scan(directory, ct), ct).WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (_disposed) return "unavailable";
        string? previous = Track?.Id;
        string? wanted = previous;
        long position = Position;
        if (wanted == null)
        {
            try
            {
                if (Path.IsPathFullyQualified(resumePath) && new FileInfo(resumePath) is { Exists: true, Length: <= 128 })
                {
                    var parts = File.ReadAllText(resumePath).Split(' ');
                    if (parts.Length == 2 && long.TryParse(parts[1], out long ms) && ms is >= 0 and <= int.MaxValue)
                        (wanted, position) = (parts[0], ms);
                }
            }
            catch (Exception) { /* A bookmark is optional. */ }
        }
        _tracks = tracks;
        int found = Array.FindIndex(tracks, t => t.Id == wanted);
        // An explicit selectOnly can rescan while audio is running. Keep the
        // decoder and media ID, even if this file was removed from the folder.
        // In that case no row is current and next starts the refreshed queue.
        if (_playing || (found >= 0 && previous != null))
        {
            _index = found;
            UpdateQueue();
            return "ok";
        }
        if (previous != null || tracks.Length > 0)
        {
            CloseMedia(replacing: true);
            SetTrack(Math.Max(0, found), found >= 0 ? position : 0);
        }
        return tracks.Length == 0 ? "localEmpty" : "ok";
    }

    private void UpdateQueue() => _queue = _tracks.Select((track, i) =>
        new QueueItem(track.Id, track.Title, track.Artist, i == _index)).ToArray();

    private void SetTrack(int index, long resume)
    {
        _index = index;
        Track = _tracks.Length == 0 ? null : _tracks[index];
        _resumeMs = resume;
        _mediaId = Track == null ? null : Guid.NewGuid().ToString("N");
        _art?.Cancel();
        Image = null;
        UpdateQueue();
        if (Track != null) _ = LoadCoverAsync(Track);
        changed();
    }

    private async Task LoadCoverAsync(Track track)
    {
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _art = request;
        var ct = request.Token;
        try
        {
            var image = await Task.Run(() => loadCover(track, ct), ct).WaitAsync(ct);
            if (!_disposed && !ct.IsCancellationRequested && image != null && Track?.Id == track.Id)
            {
                Image = image;
                changed();
            }
        }
        catch (Exception) { /* Shell thumbnails are optional. */ }
        finally { if (ReferenceEquals(_art, request)) _art = null; }
    }

    public MediaSource Read() => new()
    {
        Id = Descriptor.Id, LauncherId = Descriptor.Id, App = Descriptor.App,
        Title = Track?.Title, Artist = Track?.Artist, MediaId = _mediaId, ArtId = Image?.Id,
        Queue = _queue, CanPlay = !_playing, CanPause = _playing,
        CanNext = _index + 1 < _tracks.Length, CanPrevious = _index > 0,
        Playback = _playing ? "playing" : _ready ? "paused" : "stopped",
        CanSeek = _ready && _durationMs is > 0 and <= int.MaxValue,
        DurationMs = _durationMs > 0 ? _durationMs : null, PositionMs = _ready ? Position : null
    };

    public Task<bool> PlayItemAsync(string id, CancellationToken ct) =>
        PlayAtAsync(Array.FindIndex(_tracks, t => t.Id == id), ct);

    public async Task<bool> SendAsync(string action, int? value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (action)
        {
            case "play" when !_ready: return await PlayAtAsync(_index, ct, _resumeMs);
            case "play" when _player != null:
                _player.Play();
                _playing = true;
                return true;
            case "pause" when _player != null:
                if (_ready) _player.Pause();
                else CloseMedia();
                _playing = false;
                SavePosition();
                return true;
            case "next": return await PlayAtAsync(_index + 1, ct);
            case "previous": return await PlayAtAsync(_index - 1, ct);
            case "seek" when _ready && _player != null && value is >= 0 && value <= _durationMs:
                _player.PositionMs = value.Value;
                SavePosition();
                return true;
            default: return false;
        }
    }

    private async Task<bool> PlayAtAsync(int index, CancellationToken ct, long resume = 0)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed || index < 0 || index >= _tracks.Length || !MediaFiles.Available(_tracks[index]))
            return false;
        CloseMedia(replacing: true);
        if (_index != index) SetTrack(index, resume);
        var player = _player = createAudio();
        player.Failed += () =>
        {
            if (_player == player) { CloseMedia(); changed(); }
        };
        player.Ended += () =>
        {
            if (_player == player && _playing) _ = AdvanceAsync(player);
        };
        try
        {
            _playing = true; // Allows pause to cancel an auto-advance still opening.
            bool opened = await player.OpenAsync(_tracks[index].Path, ct).WaitAsync(TimeSpan.FromSeconds(4), ct);
            ct.ThrowIfCancellationRequested();
            if (_player != player || !opened) return false;
            _durationMs = player.DurationMs;
            if (resume > 0 && resume < _durationMs - 1000) player.PositionMs = resume;
            player.Play();
            _ready = true;
            SavePosition();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
        finally
        {
            if (_player == player && !_ready) CloseMedia();
            if (!_disposed) changed();
        }
    }

    private async Task AdvanceAsync(ILocalAudio ended)
    {
        try
        {
            if (_index + 1 < _tracks.Length && await PlayAtAsync(_index + 1, CancellationToken.None)) return;
        }
        catch (Exception) { /* Leave the stopped track available for a retry. */ }
        if (_disposed || _player != ended) return;
        CloseMedia();
        _resumeMs = 0;
        SavePosition();
        changed();
    }

    public void SavePosition()
    {
        try
        {
            if (Track == null || _index < 0 || !Path.IsPathFullyQualified(resumePath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(resumePath)!);
            File.WriteAllText(resumePath, $"{Track.Id} {Position}");
        }
        catch (Exception) { /* Read-only profiles can still play audio. */ }
    }

    private void CloseMedia(bool replacing = false)
    {
        var old = _player;
        _player = null;
        _ready = _playing = false;
        _durationMs = 0;
        old?.Dispose();
        if (_index < 0 && !replacing && !_disposed) SetTrack(0, 0);
    }

    public void Dispose()
    {
        _disposed = true;
        _art?.Cancel();
        SavePosition();
        CloseMedia();
    }
}
