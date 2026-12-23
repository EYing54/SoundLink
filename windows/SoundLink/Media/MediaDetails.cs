using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Media;

internal sealed record Artwork(byte[] Bytes)
{
    public string Id { get; } = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
    public const int MaxBytes = 512 * 1024;
}

// A metadata event can arrive off-dispatcher, even while a seek is being
// prepared. Invalidate synchronously; apply results only on the dispatcher.
internal sealed class MediaDetails
{
    private int _requested;
    private int _active;
    private string? _mediaId;
    private Artwork? _cover;
    public Artwork? Icon { get; set; }
    public string? Title { get; private set; }
    public string? Artist { get; private set; }
    public string? MediaId => IsCurrent(_active) ? _mediaId : null;
    public Artwork? Image => MediaId == null ? Icon : _cover ?? Icon;

    public int Invalidate() => Interlocked.Increment(ref _requested);
    public bool IsCurrent(int version) => version == Volatile.Read(ref _requested);

    public bool Begin(int version)
    {
        if (!IsCurrent(version)) return false;
        _active = version;
        _mediaId = Guid.NewGuid().ToString("N");
        _cover = null;
        Title = Artist = null;
        return true;
    }

    // Some providers report the change before making the new properties
    // readable. Keep the same media ID and icon across a bounded retry.
    public async Task<T?> LoadAsync<T>(int version, Func<CancellationToken, Task<T?>> fetch,
        CancellationToken ct) where T : class
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(attempt == 1 ? 150 : 450, ct);
            ct.ThrowIfCancellationRequested();
            if (_active != version || !IsCurrent(version)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            T? result = null;
            try { result = await fetch(timeout.Token).WaitAsync(timeout.Token); }
            catch (Exception) when (!ct.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();
            if (_active != version || !IsCurrent(version)) return null;
            if (result != null) return result;
        }
        return null;
    }

    public bool SetText(int version, string? title, string? artist)
    {
        if (_active != version || !IsCurrent(version)) return false;
        Title = title;
        Artist = artist;
        return true;
    }

    public bool SetCover(int version, Artwork? cover)
    {
        if (_active != version || !IsCurrent(version)) return false;
        _cover = cover;
        return true;
    }
}
