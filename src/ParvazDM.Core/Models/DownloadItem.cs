namespace ParvazDM.Core.Models;

/// <summary>Persistent record of one download. The engine mutates it; the store saves it.</summary>
public sealed class DownloadItem
{
    private readonly Lock _segGate = new();
    private List<Segment> _segments = [];

    public Guid Id { get; init; } = Guid.NewGuid();
    public DownloadKind Kind { get; init; } = DownloadKind.File;
    public required string Url { get; set; }
    public string? Referrer { get; set; }

    /// <summary>Empty until the name is resolved from the server response or the URL.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Base folder chosen by the user. When <see cref="UseCategoryFolder"/> is true the category subfolder is appended when the name is resolved.</summary>
    public required string Directory { get; set; }

    public bool UseCategoryFolder { get; set; } = true;

    /// <summary>True once the final file name, category and folder have been decided (first successful probe).</summary>
    public bool IsResolved { get; set; }

    /// <summary>-1 when unknown.</summary>
    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }

    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public DownloadPriority Priority { get; set; } = DownloadPriority.Normal;
    public long QueueOrder { get; set; }
    public FileCategory Category { get; set; } = FileCategory.Other;

    /// <summary>Requested parallel connections, 1..16.</summary>
    public int Connections { get; set; } = 8;

    public bool SupportsRange { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }

    /// <summary>Set after the user replaces an expired link; the next start validates by size instead of ETag.</summary>
    public bool UrlReplaced { get; set; }

    public DownloadNotice Notice { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    public DownloadErrorKind ErrorKind { get; set; }
    public string? ErrorMessage { get; set; }
    public int? HttpStatusCode { get; set; }

    public HashKind HashKind { get; set; }
    public string? ExpectedHash { get; set; }
    public string? ActualHash { get; set; }

    /// <summary>yt-dlp format selector for media downloads (e.g. "bv*[height<=1080]+ba/b[height<=1080]").</summary>
    public string? MediaFormat { get; set; }
    /// <summary>"mp3" or "m4a" for audio-only media downloads; null for video.</summary>
    public string? MediaAudioFormat { get; set; }
    /// <summary>Comma-separated subtitle language codes to save next to the video.</summary>
    public string? MediaSubtitles { get; set; }
    public string? MediaTitle { get; set; }
    public string? ThumbnailUrl { get; set; }

    public string FullPath => Path.Combine(Directory, FileName);

    /// <summary>Temporary file the data is written into until completion.</summary>
    public string PartPath => FullPath + ".pdmpart";

    public bool HasProgress => DownloadedBytes > 0 || SegmentCount > 0;

    public int SegmentCount { get { lock (_segGate) return _segments.Count; } }

    public IReadOnlyList<Segment> GetSegments()
    {
        lock (_segGate) return _segments.ToArray();
    }

    public IReadOnlyList<SegmentSnapshot> SnapshotSegments()
    {
        lock (_segGate) return _segments.Select(s => s.Snapshot()).ToArray();
    }

    public void SetSegments(IEnumerable<Segment> segments)
    {
        lock (_segGate) _segments = segments.OrderBy(s => s.Start).ToList();
    }

    internal void AddSegment(Segment segment)
    {
        lock (_segGate) _segments.Add(segment);
    }

    internal int NextSegmentIndex()
    {
        lock (_segGate) return _segments.Count == 0 ? 0 : _segments.Max(s => s.Index) + 1;
    }

    public void ClearProgress()
    {
        lock (_segGate) _segments = [];
        DownloadedBytes = 0;
    }

    /// <summary>Sum of committed bytes over all segments.</summary>
    public long ComputeCommittedBytes()
    {
        lock (_segGate) return _segments.Sum(s => s.Committed);
    }
}
