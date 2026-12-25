namespace ParvazDM.Core.Models;

/// <summary>Lifecycle state of a download.</summary>
public enum DownloadStatus
{
    Queued = 0,
    Connecting = 1,
    Downloading = 2,
    Paused = 3,
    Retrying = 4,
    Verifying = 5,
    Completed = 6,
    Error = 7,
    /// <summary>Post-processing after the transfer (merging audio and video, converting audio).</summary>
    Processing = 8,
}

public enum DownloadPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
}

public enum FileCategory
{
    Video = 0,
    Music = 1,
    Documents = 2,
    Programs = 3,
    Compressed = 4,
    Other = 5,
}

public enum HashKind
{
    None = 0,
    MD5 = 1,
    SHA256 = 2,
}

/// <summary>Why a download stopped with <see cref="DownloadStatus.Error"/>. UI maps each to a localized message.</summary>
public enum DownloadErrorKind
{
    None = 0,
    Network = 1,
    Http = 2,
    RemoteFileChanged = 3,
    ResumeNotSupported = 4,
    InsufficientDiskSpace = 5,
    Io = 6,
    HashMismatch = 7,
    LinkMismatch = 8,
    InvalidUrl = 9,
    Unknown = 10,
    DrmProtected = 11,
    ToolMissing = 12,
    MediaFailed = 13,
}

/// <summary>Non-fatal facts the UI should tell the user about.</summary>
public enum DownloadNotice
{
    None = 0,
    /// <summary>Server does not accept HTTP Range; downloading with one connection and pause will restart from zero.</summary>
    NoRangeSupport = 1,
    /// <summary>Server did not report the size.</summary>
    UnknownSize = 2,
}

public enum DownloadKind
{
    /// <summary>Plain HTTP(S) file handled by the segmented engine.</summary>
    File = 0,
    /// <summary>Video or audio from a web page, handled by yt-dlp.</summary>
    Media = 1,
}
