using System.Diagnostics;

namespace ParvazDM.Core.Utilities;

/// <summary>Sliding-window transfer rate. Thread-safe.</summary>
public sealed class SpeedMeter(TimeSpan? window = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromSeconds(4);
    private readonly Queue<(long Ticks, long Bytes)> _samples = new();
    private readonly Lock _gate = new();

    /// <summary>Record the cumulative byte count at the current time.</summary>
    public void Sample(long totalBytes) => Sample(totalBytes, Stopwatch.GetTimestamp());

    public void Sample(long totalBytes, long timestamp)
    {
        lock (_gate)
        {
            _samples.Enqueue((timestamp, totalBytes));
            long minTicks = timestamp - (long)(_window.TotalSeconds * Stopwatch.Frequency);
            while (_samples.Count > 2 && _samples.Peek().Ticks < minTicks) _samples.Dequeue();
        }
    }

    /// <summary>Bytes per second over the window.</summary>
    public double BytesPerSecond
    {
        get
        {
            lock (_gate)
            {
                if (_samples.Count < 2) return 0;
                var first = _samples.Peek();
                var last = _samples.Last();
                double seconds = (last.Ticks - first.Ticks) / (double)Stopwatch.Frequency;
                if (seconds <= 0) return 0;
                return Math.Max(0, (last.Bytes - first.Bytes) / seconds);
            }
        }
    }

    public void Reset()
    {
        lock (_gate) _samples.Clear();
    }

    /// <summary>Estimated time left, or null when unknown.</summary>
    public static TimeSpan? Eta(long remainingBytes, double bytesPerSecond)
    {
        if (remainingBytes < 0 || bytesPerSecond < 1) return null;
        double s = remainingBytes / bytesPerSecond;
        return s > TimeSpan.MaxValue.TotalSeconds / 2 ? null : TimeSpan.FromSeconds(Math.Ceiling(s));
    }
}
