namespace MrDeX.Core.Companion;

/// <summary>Transfer speed over a short sliding window, and the time left at that speed.</summary>
public sealed class SpeedMeter
{
    private readonly Func<long> _nowMs;
    private readonly long _windowMs;
    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private readonly object _gate = new();
    private (long Time, long Bytes) _last;

    public SpeedMeter(Func<long>? nowMs = null, int windowMs = 4000)
    {
        _nowMs = nowMs ?? (() => Environment.TickCount64);
        _windowMs = windowMs;
    }

    public void Report(long bytesDone)
    {
        lock (_gate)
        {
            _last = (_nowMs(), bytesDone);
            _samples.Enqueue(_last);
            while (_samples.Count > 2 && _last.Time - _samples.Peek().Time > _windowMs)
            {
                _samples.Dequeue();
            }
        }
    }

    /// <summary>Zero until there are at least two samples a quarter of a second apart, so the first readings do not jump around.</summary>
    public double BytesPerSecond
    {
        get
        {
            lock (_gate)
            {
                if (_samples.Count < 2)
                {
                    return 0;
                }

                var first = _samples.Peek();
                var elapsedMs = _last.Time - first.Time;
                var bytes = _last.Bytes - first.Bytes;
                return elapsedMs < 250 || bytes <= 0 ? 0 : bytes * 1000.0 / elapsedMs;
            }
        }
    }

    /// <summary>Null when the speed is not known yet (or the transfer is stalled).</summary>
    public TimeSpan? Estimate(long bytesRemaining)
    {
        if (bytesRemaining <= 0)
        {
            return TimeSpan.Zero;
        }

        var speed = BytesPerSecond;
        if (speed <= 0)
        {
            return null;
        }

        var seconds = bytesRemaining / speed;
        return seconds > 99 * 3600 ? null : TimeSpan.FromSeconds(seconds);
    }
}
