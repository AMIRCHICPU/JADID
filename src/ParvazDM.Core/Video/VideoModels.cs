namespace ParvazDM.Core.Video;

/// <summary>One selectable download choice shown in the video dialog.</summary>
public sealed record MediaQuality(
    string Id,
    /// <summary>Short label such as "1080p60", "Best", "MP3".</summary>
    string Label,
    /// <summary>yt-dlp -f selector, or null for audio extraction choices.</summary>
    string? FormatSelector,
    /// <summary>"mp3" or "m4a" for audio-only choices.</summary>
    string? AudioFormat,
    int? Height,
    /// <summary>Approximate size in bytes, or null when the site does not report it.</summary>
    long? ApproximateBytes,
    string? Codec)
{
    public bool IsAudioOnly => AudioFormat is not null;
}

public sealed record SubtitleTrack(string Language, string Name, bool IsAutomatic);

public sealed record PlaylistEntry(int Index, string Id, string Title, string Url, TimeSpan? Duration, string? Thumbnail);

public sealed record MediaInfo
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string WebpageUrl { get; init; }
    public string? Uploader { get; init; }
    public string? Thumbnail { get; init; }
    public TimeSpan? Duration { get; init; }
    public string? Extractor { get; init; }
    public bool IsPlaylist { get; init; }
    public IReadOnlyList<PlaylistEntry> Entries { get; init; } = [];
    public IReadOnlyList<MediaQuality> Qualities { get; init; } = [];
    public IReadOnlyList<SubtitleTrack> Subtitles { get; init; } = [];
    /// <summary>True when every format is DRM protected. Such content is not supported.</summary>
    public bool IsDrmProtected { get; init; }
}

/// <summary>Progress parsed from one yt-dlp progress line.</summary>
public readonly record struct MediaProgressLine(long Downloaded, long? Total, double? Speed, double? Eta);

public sealed class MediaToolException(string message, bool drm = false, bool toolMissing = false) : Exception(message)
{
    public bool IsDrm { get; } = drm;
    public bool IsToolMissing { get; } = toolMissing;
}
