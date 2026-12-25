using CommunityToolkit.Mvvm.ComponentModel;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Presentation.Localization;

namespace ParvazDM.Presentation.ViewModels;

/// <summary>One row in the list and the content of the details panel. Updated on the UI thread only.</summary>
public sealed partial class DownloadItemViewModel : ObservableObject
{
    public const int SpeedHistoryLength = 60;

    private readonly Strings _strings;
    private readonly double[] _speedHistory = new double[SpeedHistoryLength];
    private int _speedCount;
    private double _bytesPerSecond;
    private TimeSpan? _eta;
    private int _activeConnections;

    public DownloadItemViewModel(DownloadItem item, Strings strings)
    {
        Item = item;
        _strings = strings;
        Segments = item.SnapshotSegments();
        Refresh();
    }

    public DownloadItem Item { get; }
    public Strings Strings => _strings;
    public Guid Id => Item.Id;

    [ObservableProperty] public partial string Name { get; private set; } = string.Empty;
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string SizeText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DownloadedText { get; private set; } = string.Empty;
    [ObservableProperty] public partial double ProgressValue { get; private set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; private set; }
    [ObservableProperty] public partial string PercentText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string SpeedText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string EtaText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string Glyph { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool CanPause { get; private set; }
    [ObservableProperty] public partial bool CanResume { get; private set; }
    [ObservableProperty] public partial bool IsCompleted { get; private set; }
    [ObservableProperty] public partial bool IsError { get; private set; }
    [ObservableProperty] public partial bool IsActive { get; private set; }
    [ObservableProperty] public partial bool IsPaused { get; private set; }
    [ObservableProperty] public partial string MessageText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool HasMessage { get; private set; }
    [ObservableProperty] public partial string PriorityText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string ConnectionsText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string AddedText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string CompletedText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string HashText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string LocationText { get; private set; } = string.Empty;

    /// <summary>Segments for the details panel bar.</summary>
    [ObservableProperty] public partial IReadOnlyList<SegmentSnapshot> Segments { get; private set; }

    /// <summary>Last <see cref="SpeedHistoryLength"/> speed samples, oldest first, in bytes per second.</summary>
    public IReadOnlyList<double> SpeedHistory
    {
        get
        {
            var result = new double[_speedCount];
            int start = (_speedCount == SpeedHistoryLength) ? _nextSpeed : 0;
            for (int i = 0; i < _speedCount; i++) result[i] = _speedHistory[(start + i) % SpeedHistoryLength];
            return result;
        }
    }
    private int _nextSpeed;

    public string Url => Item.Url;
    public bool IsMedia => Item.Kind == DownloadKind.Media;
    public FileCategory Category => Item.Category;
    public DownloadStatus Status => Item.Status;
    public long TotalBytes => Item.TotalBytes;
    public long QueueOrder => Item.QueueOrder;
    public DateTimeOffset CreatedAt => Item.CreatedAt;
    public double Fraction => Item.TotalBytes > 0 ? Math.Clamp((double)Item.DownloadedBytes / Item.TotalBytes, 0, 1) : (Item.Status == DownloadStatus.Completed ? 1 : 0);

    /// <summary>Apply a live progress sample (called at most a few times per second by the main view model).</summary>
    public void ApplyProgress(DownloadProgress p)
    {
        _bytesPerSecond = p.BytesPerSecond;
        _eta = p.Eta;
        _activeConnections = p.ActiveConnections;
        _speedHistory[_nextSpeed] = p.BytesPerSecond;
        _nextSpeed = (_nextSpeed + 1) % SpeedHistoryLength;
        if (_speedCount < SpeedHistoryLength) _speedCount++;
        if (p.Segments.Count > 0 || Item.SegmentCount == 0) Segments = p.Segments;
        Refresh();
        OnPropertyChanged(nameof(SpeedHistory));
    }

    /// <summary>Recompute every text from the item (also after a language switch).</summary>
    public void Refresh()
    {
        var s = _strings;
        var item = Item;
        bool running = item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Retrying
            or DownloadStatus.Verifying or DownloadStatus.Processing;
        if (!running)
        {
            _bytesPerSecond = 0;
            _eta = null;
            _activeConnections = 0;
        }

        Name = item.FileName.Length > 0 ? item.FileName : (item.MediaTitle ?? item.Url);
        StatusText = StatusName(item.Status, s);
        SizeText = item.TotalBytes >= 0 ? Formatter.Bytes(item.TotalBytes, s) : s.SizeUnknown;
        DownloadedText = Formatter.Bytes(item.DownloadedBytes, s);
        ProgressValue = Fraction * 100;
        IsIndeterminate = running && item.TotalBytes <= 0;
        PercentText = item.TotalBytes > 0 || item.Status == DownloadStatus.Completed ? Formatter.Percent(Fraction, s) : s.NotAvailable;
        SpeedText = running ? Formatter.Speed(_bytesPerSecond, s) : s.NotAvailable;
        EtaText = running ? Formatter.Duration(_eta, s) : s.NotAvailable;
        Glyph = GlyphFor(item);
        IsActive = running;
        IsPaused = item.Status == DownloadStatus.Paused;
        IsCompleted = item.Status == DownloadStatus.Completed;
        IsError = item.Status == DownloadStatus.Error;
        CanPause = running || item.Status == DownloadStatus.Queued;
        CanResume = item.Status is DownloadStatus.Paused or DownloadStatus.Error;
        PriorityText = item.Priority switch
        {
            DownloadPriority.High => s.PriorityHigh,
            DownloadPriority.Low => s.PriorityLow,
            _ => s.PriorityNormal,
        };
        int connections = item.Kind == DownloadKind.Media ? 1 : (item.SupportsRange ? item.Connections : 1);
        ConnectionsText = s.Format(nameof(Strings.ConnectionsFormat), _activeConnections, connections);
        AddedText = Formatter.Date(item.CreatedAt, s);
        CompletedText = Formatter.Date(item.CompletedAt, s);
        HashText = item.HashKind == HashKind.None ? s.NotAvailable : $"{item.HashKind}: {item.ActualHash ?? item.ExpectedHash}";
        LocationText = item.FileName.Length > 0 ? item.FullPath : item.Directory;

        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(TotalBytes));

        string message = item.Status == DownloadStatus.Error ? ErrorText(item, s) : NoticeText(item, s);
        MessageText = message;
        HasMessage = message.Length > 0;
    }

    public static string StatusName(DownloadStatus status, Strings s) => status switch
    {
        DownloadStatus.Queued => s.StatusQueued,
        DownloadStatus.Connecting => s.StatusConnecting,
        DownloadStatus.Downloading => s.StatusDownloading,
        DownloadStatus.Paused => s.StatusPaused,
        DownloadStatus.Retrying => s.StatusRetrying,
        DownloadStatus.Verifying => s.StatusVerifying,
        DownloadStatus.Completed => s.StatusCompleted,
        DownloadStatus.Processing => s.StatusProcessing,
        _ => s.StatusError,
    };

    public static string ErrorText(DownloadItem item, Strings s) => item.ErrorKind switch
    {
        DownloadErrorKind.Network => s.ErrorNetwork,
        DownloadErrorKind.Http => s.Format(nameof(Strings.ErrorHttp), item.HttpStatusCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"),
        DownloadErrorKind.RemoteFileChanged => s.ErrorRemoteFileChanged,
        DownloadErrorKind.ResumeNotSupported => s.ErrorResumeNotSupported,
        DownloadErrorKind.InsufficientDiskSpace => s.ErrorDiskSpace,
        DownloadErrorKind.Io => string.Format(System.Globalization.CultureInfo.InvariantCulture, s.ErrorIo, item.ErrorMessage),
        DownloadErrorKind.HashMismatch => s.ErrorHashMismatch,
        DownloadErrorKind.LinkMismatch => s.ErrorLinkMismatch,
        DownloadErrorKind.InvalidUrl => s.ErrorInvalidUrl,
        DownloadErrorKind.DrmProtected => s.ErrorDrm,
        DownloadErrorKind.ToolMissing => s.ErrorToolMissing,
        DownloadErrorKind.MediaFailed => string.Format(System.Globalization.CultureInfo.InvariantCulture, s.ErrorMedia, item.ErrorMessage),
        _ => string.Format(System.Globalization.CultureInfo.InvariantCulture, s.ErrorUnknown, item.ErrorMessage),
    };

    private static string NoticeText(DownloadItem item, Strings s) =>
        item.Status == DownloadStatus.Completed ? string.Empty : item.Notice switch
        {
            DownloadNotice.NoRangeSupport => s.NoticeNoRange,
            DownloadNotice.UnknownSize => s.NoticeUnknownSize,
            _ => string.Empty,
        };

    /// <summary>Segoe Fluent Icons glyphs per category.</summary>
    public static string GlyphFor(DownloadItem item) => item.Category switch
    {
        FileCategory.Video => "\uE714",
        FileCategory.Music => "\uE8D6",
        FileCategory.Documents => "\uE8A5",
        FileCategory.Programs => "\uE74C",
        FileCategory.Compressed => "\uF012",
        _ => item.Kind == DownloadKind.Media ? "\uE714" : "\uE7C3",
    };
}
