using System;
using System.Collections.Generic;

namespace SoundLink.Media;

/// <summary>A complete snapshot. Sequence numbers are meaningful only within an epoch.</summary>
public sealed record MediaState
{
    public string Epoch { get; init; } = Guid.NewGuid().ToString("N");
    public long Seq { get; init; }
    public string? Selected { get; init; }
    public IReadOnlyList<MediaSource> Sources { get; init; } = Array.Empty<MediaSource>();
    public IReadOnlyList<Launcher> Launchers { get; init; } = Array.Empty<Launcher>();
    public int Volume { get; init; } = -1;
    public string VolumeEpoch { get; init; } = Guid.NewGuid().ToString("N");
}

// Only display strings and opaque identifiers leave the computer.
public sealed record Launcher(string Id, string App, string Hint);
public sealed record QueueItem(string Id, string Title, string? Artist, bool Current);

public sealed record MediaSource
{
    public required string Id { get; init; }
    public required string App { get; init; }
    public string? LauncherId { get; init; }
    public IReadOnlyList<QueueItem> Queue { get; init; } = Array.Empty<QueueItem>();
    public string? MediaId { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? ArtId { get; init; }
    public bool IsIcon { get; init; }
    public string Playback { get; init; } = "stopped";
    public long? PositionMs { get; init; }
    public long? DurationMs { get; init; }
    public double Rate { get; init; } = 1;
    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public bool CanPrevious { get; init; }
    public bool CanNext { get; init; }
    public bool CanSeek { get; init; }
}

// Windows timestamps are absolute media times. Both clients display relative milliseconds.
internal readonly record struct MediaTimeline(long StartMs, long DurationMs, long PositionMs,
    long MinMs, long MaxMs)
{
    public bool Seekable => MaxMs > MinMs;

    // Chrome exposes the timeline and the position-change handler separately.
    // Try the native request for a bounded browser timeline even if the flag
    // is missing. Never manufacture duration or seek bounds for live content.
    public bool CanRequestSeek(bool advertised, bool browser, bool rejected) =>
        Seekable && (advertised || (browser && !rejected));

    public static MediaTimeline? Read(long start, long end, long position, long min, long max,
        double elapsedMs, double rate, bool playing)
    {
        // A missing timeline (common with live video) must not yield a 0:00 slider.
        if (end <= start || end - start is <= 0 or > int.MaxValue) return null;
        long duration = end - start;
        double offset = playing && double.IsFinite(elapsedMs) && double.IsFinite(rate)
            ? Math.Max(0, elapsedMs) * rate : 0;
        long shown = (long)Math.Clamp((double)position - start + offset, 0, duration);
        long lower = Math.Clamp(min, start, end) - start;
        long upper = Math.Clamp(max, start, end) - start;
        return new MediaTimeline(start, duration, shown, lower, upper);
    }

    public long SeekTicks(int relativeMs) =>
        TimeSpan.FromMilliseconds(StartMs + Math.Clamp((long)relativeMs, MinMs, MaxMs)).Ticks;
}

internal readonly record struct TimelineSample(
    long Start, long End, long Position, long Min, long Max, DateTimeOffset Updated)
{
    public MediaTimeline? Bounds => MediaTimeline.Read(Start, End, Position, Min, Max, 0, 0, false);
}

// Providers may report a position only at track start and after seeking.
// Wall time calibrates a new provider sample once. Between samples, accumulate
// only the intervals actually played, using the rate in effect in each interval.
internal sealed class TimelineClock
{
    private TimelineSample? _last;
    private long _anchor;
    private double _position, _speed;

    public void MetadataChanged()
    {
        // An artist or artwork change can arrive while paused. A timestamped
        // timeline retains its own identity until a fresh position arrives.
        if (_last is { } prior && prior.Updated <= DateTimeOffset.UnixEpoch) _last = null;
    }

    public MediaTimeline? Read(TimelineSample sample, bool playing, double rate,
        long nowMs, DateTimeOffset utcNow)
    {
        if (sample.Bounds is not { } range)
        {
            _last = null;
            return null;
        }
        double speed = playing && double.IsFinite(rate) ? rate : 0;
        if (_last is not { } prior || prior.Position != sample.Position || prior.Start != sample.Start ||
            prior.Updated != sample.Updated)
        {
            double age = sample.Updated > DateTimeOffset.UnixEpoch
                ? Math.Max(0, (utcNow - sample.Updated).TotalMilliseconds) : 0;
            _position = (double)sample.Position - sample.Start + age * speed;
        }
        else
        {
            _position += Math.Max(0, nowMs - _anchor) * _speed;
        }
        _position = Math.Clamp(_position, 0, range.DurationMs);
        _last = sample;
        _anchor = nowMs;
        _speed = speed;
        return range with { PositionMs = (long)_position };
    }
}
