using ParvazDM.Core.Models;

namespace ParvazDM.Core.Engine;

public static class SegmentPlanner
{
    /// <summary>
    /// Split a file of <paramref name="length"/> bytes into at most <paramref name="connections"/> equal parts,
    /// none smaller than <paramref name="minSegmentBytes"/> (except when the whole file is smaller).
    /// </summary>
    public static List<Segment> CreateInitial(long length, int connections, long minSegmentBytes)
    {
        if (length < 0) return [new Segment(0, 0, -1)];
        if (length == 0) return [];

        connections = DownloadOptions.ClampConnections(connections);
        long minSeg = Math.Max(1, minSegmentBytes);
        int count = (int)Math.Max(1, Math.Min(connections, length / minSeg));

        var list = new List<Segment>(count);
        long baseSize = length / count;
        long extra = length % count;
        long start = 0;
        for (int i = 0; i < count; i++)
        {
            long size = baseSize + (i < extra ? 1 : 0);
            list.Add(new Segment(i, start, start + size - 1));
            start += size;
        }
        return list;
    }

    /// <summary>The active segment with the most unclaimed bytes, i.e. the best one to help.</summary>
    public static Segment? PickSplitCandidate(IEnumerable<Segment> segments, long minSegmentBytes)
    {
        Segment? best = null;
        long bestRemaining = 0;
        foreach (var s in segments)
        {
            if (s.IsUnbounded || s.IsComplete) continue;
            long rem = s.UnclaimedRemaining;
            if (rem >= minSegmentBytes * 2 && rem > bestRemaining)
            {
                best = s;
                bestRemaining = rem;
            }
        }
        return best;
    }
}
