using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SoundLink.Media;

internal readonly record struct VolumeReading(string? DeviceId, int Percent);

// All operations originate on the media dispatcher. Only the blocking endpoint
// calls go to workers. A gesture is valid for one observed endpoint lifetime.
internal sealed class VolumeControl(
    Func<VolumeReading> read, Func<string, int, CancellationToken, VolumeReading> write)
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private VolumeReading _current = new(null, -1);
    private readonly Dictionary<long, CancellationToken> _pending = new();
    private long _request, _applied;
    public int Percent => _current.Percent;
    public string Epoch { get; private set; } = Guid.NewGuid().ToString("N");

    private bool Update(VolumeReading next)
    {
        if (next == _current) return false;
        // Never put OS endpoint IDs on the wire. A -> B -> A also invalidates
        // the first gesture, even if all three readings had the same volume.
        if (next.DeviceId != _current.DeviceId) Epoch = Guid.NewGuid().ToString("N");
        _current = next;
        return true;
    }

    public async Task<bool> PollAsync()
    {
        if (!_serial.Wait(0)) return false;
        try
        {
            try { return Update(await Task.Run(read)); }
            catch (Exception) { return Update(new(null, -1)); }
        }
        finally { _serial.Release(); }
    }

    public async Task<string> WriteAsync(int percent, string? expectedEpoch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (percent is < 0 or > 100) return "invalidArgument";
        if (expectedEpoch != Epoch) return "staleVolume";
        if (_current.DeviceId is not string device) return "volumeUnavailable";
        long request = ++_request;
        _pending.Add(request, ct);
        try { await _serial.WaitAsync(ct); }
        finally { _pending.Remove(request); }
        try
        {
            ct.ThrowIfCancellationRequested();
            if (expectedEpoch != Epoch) return "staleVolume";
            // A cancelled remote gesture must not discard a queued local write.
            if (request < _applied || _pending.Any(x => x.Key > request && !x.Value.IsCancellationRequested))
                return "ok";
            var actual = await Task.Run(() => write(device, percent, ct), ct);
            _applied = request;
            Update(actual);
            if (actual.DeviceId == null) return "volumeUnavailable";
            return actual.DeviceId == device ? "ok" : "staleVolume";
        }
        finally { _serial.Release(); }
    }
}
