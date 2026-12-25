using ParvazDM.Core.Models;

namespace ParvazDM.Core.Engine;

/// <summary>Tunables for one download run.</summary>
public sealed record DownloadOptions
{
    public const int MinConnections = 1;
    public const int MaxConnections = 16;

    /// <summary>Segments are never split below this size.</summary>
    public long MinSegmentBytes { get; init; } = 512 * 1024;

    /// <summary>Retries per connection after a transient failure before the download fails. 0 means retry forever.</summary>
    public int MaxRetries { get; init; } = 30;

    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A connection that delivers no byte for this long is dropped and retried.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often progress is raised. Keeps the UI to a few updates per second.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How often segment state is flushed to the store so a crash or reboot loses at most this much.</summary>
    public TimeSpan PersistInterval { get; init; } = TimeSpan.FromSeconds(2);

    public int BufferSize { get; init; } = 64 * 1024;

    public bool CheckDiskSpace { get; init; } = true;

    public static int ClampConnections(int n) => Math.Clamp(n, MinConnections, MaxConnections);
}

/// <summary>Live numbers for the UI.</summary>
public sealed record DownloadProgress(
    Guid Id,
    long DownloadedBytes,
    long TotalBytes,
    double BytesPerSecond,
    TimeSpan? Eta,
    int ActiveConnections,
    IReadOnlyList<SegmentSnapshot> Segments)
{
    public double Fraction => TotalBytes > 0 ? Math.Clamp((double)DownloadedBytes / TotalBytes, 0, 1) : 0;
}

public sealed class DownloadStatusChangedEventArgs(DownloadItem item, DownloadStatus oldStatus, DownloadStatus newStatus) : EventArgs
{
    public DownloadItem Item { get; } = item;
    public DownloadStatus OldStatus { get; } = oldStatus;
    public DownloadStatus NewStatus { get; } = newStatus;
}

/// <summary>Where the engine saves item state. Implemented by the SQLite repository.</summary>
public interface IDownloadStore
{
    /// <summary>Save the item together with the given segment snapshot (taken before the file was flushed, so it never claims unflushed bytes).</summary>
    Task SaveAsync(DownloadItem item, IReadOnlyList<SegmentSnapshot> segments, CancellationToken ct = default);
}

/// <summary>Base class for failures that end a download with a specific <see cref="DownloadErrorKind"/>.</summary>
public class DownloadException(DownloadErrorKind kind, string message, Exception? inner = null, int? httpStatus = null)
    : Exception(message, inner)
{
    public DownloadErrorKind Kind { get; } = kind;
    public int? HttpStatus { get; } = httpStatus;
}

/// <summary>Raised for errors that a retry may fix (connection reset, timeout, 5xx, 408, 429).</summary>
internal sealed class TransientDownloadException(string message, Exception? inner = null, int? httpStatus = null)
    : Exception(message, inner)
{
    public int? HttpStatus { get; } = httpStatus;
}

/// <summary>Something that drives one download item to completion: the HTTP engine or the media (yt-dlp) runner.</summary>
public interface IDownloadRunner
{
    DownloadItem Item { get; }
    event EventHandler<DownloadProgress>? ProgressChanged;
    event EventHandler<DownloadStatusChangedEventArgs>? StatusChanged;
    /// <summary>Cancelling the token pauses; the item ends Paused, Completed or Error.</summary>
    Task RunAsync(CancellationToken ct);
}

/// <summary>Creates runners for <see cref="DownloadKind.Media"/> items (implemented in the Video namespace).</summary>
public interface IMediaRunnerFactory
{
    IDownloadRunner Create(DownloadItem item, IDownloadStore store);
}
