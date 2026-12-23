using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Folder = System.Environment.SpecialFolder;

namespace SoundLink.Media;

internal sealed class WindowsAudio : ILocalAudio
{
    public static LocalPlayer CreatePlayer(Action changed) => new(changed,
        Path.Combine(Environment.GetFolderPath(Folder.MyMusic, Environment.SpecialFolderOption.DoNotVerify), "SoundLink"),
        Path.Combine(Environment.GetFolderPath(Folder.LocalApplicationData), "SoundLink", "resume.txt"),
        () => new WindowsAudio(), LoadCoverAsync);

    private static async Task<Artwork?> LoadCoverAsync(Track track, CancellationToken ct)
    {
        if (!MediaFiles.Available(track)) return null;
        var file = await StorageFile.GetFileFromPathAsync(track.Path).AsTask(ct);
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 1280,
            ThumbnailOptions.ResizeThumbnail).AsTask(ct);
        if (thumbnail == null || thumbnail.Type != ThumbnailType.Image) return null;
        return await ArtworkLoader.LoadAsync(RandomAccessStreamReference.CreateFromStream(thumbnail),
            false, ct);
    }

    private readonly MediaPlayer _player = new() { Volume = 1 };
    private readonly TaskCompletionSource<bool> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public event Action? Failed;
    public event Action? Ended;

    public long PositionMs
    {
        get => (long)_player.Position.TotalMilliseconds;
        set => _player.Position = TimeSpan.FromMilliseconds(value);
    }

    public long DurationMs => _player.NaturalDuration.HasTimeSpan
        ? (long)_player.NaturalDuration.TimeSpan.TotalMilliseconds : 0;

    public Task<bool> OpenAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _player.MediaOpened += (_, _) => _opened.TrySetResult(_player.HasAudio);
        _player.MediaFailed += (_, _) => { _opened.TrySetResult(false); Failed?.Invoke(); };
        _player.MediaEnded += (_, _) => Ended?.Invoke();
        _player.Open(new Uri(path, UriKind.Absolute));
        return _opened.Task;
    }

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();

    public void Dispose()
    {
        _opened.TrySetResult(false);
        Failed = Ended = null;
        _player.Close();
    }
}
