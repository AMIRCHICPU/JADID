namespace ParvazDM.Core.Models;

/// <summary>
/// A byte range of the target file handled by one connection at a time.
/// <para>
/// <see cref="Committed"/> counts bytes durably written from <see cref="Start"/>.
/// <see cref="Claimed"/> counts bytes a worker has reserved (written or being written); a dynamic split
/// always cuts after the claimed position so two connections never own the same byte.
/// </para>
/// <para>For an unknown-length download <see cref="End"/> is -1.</para>
/// </summary>
public sealed class Segment
{
    private readonly Lock _gate = new();
    private long _end;
    private long _committed;
    private long _claimed;

    public Segment(int index, long start, long end, long committed = 0)
    {
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
        if (end != -1 && end < start - 1) throw new ArgumentOutOfRangeException(nameof(end));
        Index = index;
        Start = start;
        _end = end;
        _committed = committed;
        _claimed = committed;
    }

    public int Index { get; }
    public long Start { get; }

    public long End { get { lock (_gate) return _end; } }
    public long Committed { get { lock (_gate) return _committed; } }

    /// <summary>True when a worker currently owns this segment (in-memory only).</summary>
    public bool IsActive { get; internal set; }

    public bool IsUnbounded => End == -1;

    public long Length { get { lock (_gate) return _end == -1 ? -1 : _end - Start + 1; } }

    public bool IsComplete
    {
        get { lock (_gate) return _end != -1 && Start + _committed > _end; }
    }

    /// <summary>Bytes not yet claimed by a worker (0 for unbounded segments).</summary>
    public long UnclaimedRemaining
    {
        get { lock (_gate) return _end == -1 ? 0 : Math.Max(0, _end - (Start + _claimed) + 1); }
    }

    public long NextOffset { get { lock (_gate) return Start + _committed; } }

    /// <summary>Reserve up to <paramref name="available"/> bytes at the claimed position. Returns how many may be written and where.</summary>
    internal (long Offset, int Count) Claim(int available)
    {
        lock (_gate)
        {
            long pos = Start + _claimed;
            long allowed = _end == -1 ? available : Math.Min(available, _end - pos + 1);
            if (allowed <= 0) return (pos, 0);
            _claimed += allowed;
            return (pos, (int)allowed);
        }
    }

    internal void Commit(int count)
    {
        lock (_gate)
        {
            _committed += count;
            if (_claimed < _committed) _claimed = _committed;
        }
    }

    /// <summary>Undo claims that were not written (after a failed write or a dropped connection).</summary>
    internal void RollbackClaims()
    {
        lock (_gate) _claimed = _committed;
    }

    /// <summary>Restart the segment from its first byte (used when the server cannot resume a range).</summary>
    internal void Reset()
    {
        lock (_gate)
        {
            _committed = 0;
            _claimed = 0;
        }
    }

    /// <summary>When the size becomes known for an unbounded single segment.</summary>
    internal void SetEnd(long end)
    {
        lock (_gate) _end = end;
    }

    /// <summary>
    /// Split off the second half of the unclaimed remainder into a new segment.
    /// Returns null when the remainder is smaller than <paramref name="minSplitBytes"/> * 2.
    /// </summary>
    internal Segment? SplitHalf(int newIndex, long minSplitBytes)
    {
        lock (_gate)
        {
            if (_end == -1) return null;
            long claimedPos = Start + _claimed;
            long remaining = _end - claimedPos + 1;
            if (remaining < minSplitBytes * 2) return null;
            long mid = claimedPos + remaining / 2;
            var tail = new Segment(newIndex, mid, _end);
            _end = mid - 1;
            return tail;
        }
    }

    public SegmentSnapshot Snapshot()
    {
        lock (_gate) return new SegmentSnapshot(Index, Start, _end, _committed);
    }

    public override string ToString() => $"#{Index} [{Start}..{End}] {Committed}";
}

/// <summary>Immutable copy for persistence and UI.</summary>
public readonly record struct SegmentSnapshot(int Index, long Start, long End, long Committed)
{
    public long Length => End == -1 ? -1 : End - Start + 1;
    public double Fraction => Length <= 0 ? 0 : Math.Clamp((double)Committed / Length, 0, 1);
}
