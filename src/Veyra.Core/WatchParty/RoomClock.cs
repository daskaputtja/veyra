using System.Diagnostics;

namespace Veyra.Core.WatchParty;

/// <summary>
/// Estimates the server's clock from ping/pong samples, as Silo's players do: the offset of the
/// lowest-round-trip sample among the last eight, discarding stale samples and starting over when
/// the clock steps.
/// </summary>
public sealed class RoomClock(TimeProvider? time = null)
{
    private const int MaxSamples = 8;
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _lock = new();
    private readonly List<Sample> _samples = [];
    private long _monoAnchor = Stopwatch.GetTimestamp();
    private DateTimeOffset _wallAnchor = (time ?? TimeProvider.System).GetUtcNow();

    private readonly record struct Sample(TimeSpan Offset, TimeSpan Rtt, DateTimeOffset At);

    public bool IsSynced
    {
        get
        {
            lock (_lock)
            {
                return _samples.Count > 0;
            }
        }
    }

    /// <summary>Accepted samples since the last reset (Silo's players ping faster until four).</summary>
    public int SampleCount
    {
        get
        {
            lock (_lock)
            {
                return _samples.Count;
            }
        }
    }

    /// <summary>Server minus local time; null until the first good sample.</summary>
    public TimeSpan? Offset
    {
        get
        {
            lock (_lock)
            {
                Prune(_time.GetUtcNow());
                if (_samples.Count == 0)
                {
                    return null;
                }

                Sample best = _samples[0];
                foreach (Sample s in _samples)
                {
                    if (s.Rtt <= best.Rtt)
                    {
                        best = s; // newest wins ties
                    }
                }

                return best.Offset;
            }
        }
    }

    /// <summary>The server's current time, or null before the clock is synchronised.</summary>
    public DateTimeOffset? ServerNow => Offset is { } offset ? _time.GetUtcNow() + offset : null;

    /// <summary>Adds a pong: t0 client sent, t1 server received, t2 server sent, t3 client received.</summary>
    public bool AddSample(DateTimeOffset t0, DateTimeOffset t1, DateTimeOffset t2, DateTimeOffset t3)
    {
        TimeSpan hold = t2 - t1;
        TimeSpan rtt = t3 - t0 - hold;
        if (hold < TimeSpan.Zero || rtt < TimeSpan.FromMilliseconds(-2) || rtt > TimeSpan.FromSeconds(5))
        {
            return false;
        }

        if (rtt < TimeSpan.Zero)
        {
            rtt = TimeSpan.Zero;
        }

        TimeSpan offset = ((t1 - t0) + (t2 - t3)) / 2;
        lock (_lock)
        {
            DetectWallClockJump();
            if (_samples.Count > 0)
            {
                Sample best = _samples.MinBy(s => s.Rtt);
                // A step bigger than both samples' uncertainty means the clock moved: start again.
                if (Math.Abs((offset - best.Offset).TotalMilliseconds) * 2 > (rtt + best.Rtt).TotalMilliseconds + 100)
                {
                    _samples.Clear();
                }
            }

            _samples.Add(new Sample(offset, rtt, t3));
            if (_samples.Count > MaxSamples)
            {
                _samples.RemoveAt(0);
            }
        }

        return true;
    }

    public void Reset()
    {
        lock (_lock)
        {
            _samples.Clear();
        }
    }

    private void Prune(DateTimeOffset now) => _samples.RemoveAll(s => now - s.At > MaxAge);

    /// <summary>A local wall-clock change (e.g. time sync) invalidates every sample.</summary>
    private void DetectWallClockJump()
    {
        long mono = Stopwatch.GetTimestamp();
        DateTimeOffset wall = _time.GetUtcNow();
        TimeSpan monoElapsed = Stopwatch.GetElapsedTime(_monoAnchor, mono);
        TimeSpan wallElapsed = wall - _wallAnchor;
        if (Math.Abs((wallElapsed - monoElapsed).TotalSeconds) > 1 && ReferenceEquals(_time, TimeProvider.System))
        {
            _samples.Clear();
        }

        _monoAnchor = mono;
        _wallAnchor = wall;
    }
}
