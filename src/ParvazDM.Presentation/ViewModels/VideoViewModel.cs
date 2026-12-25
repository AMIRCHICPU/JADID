using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ParvazDM.Core.Models;
using ParvazDM.Core.Utilities;
using ParvazDM.Core.Video;
using ParvazDM.Presentation.Localization;

namespace ParvazDM.Presentation.ViewModels;

public sealed partial class QualityOption(MediaQuality quality, Strings strings) : ObservableObject
{
    public MediaQuality Quality { get; } = quality;
    public string Label => Quality.IsAudioOnly ? $"{strings.VideoAudioOnly} · {Quality.Label}" : Formatter.LocalizeDigits(Quality.Label, strings.IsRtl);
    public string SizeText => Quality.ApproximateBytes is { } b
        ? string.Format(System.Globalization.CultureInfo.InvariantCulture, strings.VideoApproxSize, Formatter.Bytes(b, strings))
        : strings.VideoSizeUnknown;
    public string Detail => Quality.Codec is null ? SizeText : $"{Quality.Codec} · {SizeText}";
}

public sealed partial class SelectableOption(string key, string label, bool selected) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    [ObservableProperty] public partial bool IsSelected { get; set; } = selected;
}

public sealed partial class PlaylistEntryOption(PlaylistEntry entry, string durationText) : ObservableObject
{
    public PlaylistEntry Entry { get; } = entry;
    public string Title => Entry.Title;
    public string DurationText { get; } = durationText;
    [ObservableProperty] public partial bool IsSelected { get; set; } = true;
}

public sealed partial class VideoViewModel : ObservableObject
{
    private readonly YtDlpService _ytDlp;
    private MediaInfo? _info;

    public VideoViewModel(Strings strings, YtDlpService ytDlp, string folder, bool categoryFolders, string initialUrl = "")
    {
        Strings = strings;
        _ytDlp = ytDlp;
        Folder = folder;
        UseCategoryFolders = categoryFolders;
        Url = initialUrl;
    }

    public Strings Strings { get; }

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FetchCommand))] public partial string Url { get; set; } = string.Empty;
    [ObservableProperty] public partial string Folder { get; set; }
    [ObservableProperty] public partial bool UseCategoryFolders { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownload))] public partial bool IsFetching { get; private set; }
    [ObservableProperty] public partial string ErrorText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool HasError { get; private set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownload))] public partial bool HasInfo { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; } = string.Empty;
    [ObservableProperty] public partial string? Thumbnail { get; private set; }
    [ObservableProperty] public partial string DurationText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string Uploader { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool IsPlaylist { get; private set; }
    [ObservableProperty] public partial string PlaylistText { get; private set; } = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownload))] public partial QualityOption? SelectedQuality { get; set; }
    [ObservableProperty] public partial bool HasSubtitles { get; private set; }

    public ObservableCollection<QualityOption> Qualities { get; } = [];
    public ObservableCollection<SelectableOption> Subtitles { get; } = [];
    public ObservableCollection<PlaylistEntryOption> Entries { get; } = [];

    public bool CanDownload => HasInfo && !IsFetching && SelectedQuality is not null;

    private bool CanFetch() => LinkParser.TryParse(Url, out _) && !IsFetching;

    [RelayCommand(CanExecute = nameof(CanFetch))]
    private async Task FetchAsync(CancellationToken ct)
    {
        IsFetching = true;
        HasError = false;
        ErrorText = string.Empty;
        HasInfo = false;
        FetchCommand.NotifyCanExecuteChanged();
        try
        {
            var info = await Task.Run(() => _ytDlp.GetInfoAsync(Url.Trim(), ct), ct);
            Populate(info);
        }
        catch (MediaToolException ex)
        {
            ShowError(ex.IsDrm ? Strings.ErrorDrm : ex.IsToolMissing ? Strings.ErrorToolMissing
                : string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.VideoFetchFailed, ex.Message));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or System.ComponentModel.Win32Exception or IOException)
        {
            ShowError(string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.VideoFetchFailed, ex.Message));
        }
        finally
        {
            IsFetching = false;
            FetchCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var e in Entries) e.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var e in Entries) e.IsSelected = false;
    }

    private void ShowError(string text)
    {
        ErrorText = text;
        HasError = true;
    }

    public void Populate(MediaInfo info)
    {
        _info = info;
        Title = info.Title;
        Thumbnail = info.Thumbnail;
        Uploader = info.Uploader ?? string.Empty;
        DurationText = info.Duration is null ? string.Empty : Formatter.Duration(info.Duration, Strings);
        IsPlaylist = info.IsPlaylist;
        PlaylistText = info.IsPlaylist ? Strings.Format(nameof(Strings.VideoPlaylistFormat), info.Entries.Count) : string.Empty;

        Qualities.Clear();
        foreach (var q in info.Qualities) Qualities.Add(new QualityOption(q, Strings));
        // Default: 1080p when present, otherwise the best video.
        SelectedQuality = Qualities.FirstOrDefault(q => q.Quality.Height == 1080) ?? Qualities.FirstOrDefault(q => !q.Quality.IsAudioOnly) ?? Qualities.FirstOrDefault();

        Subtitles.Clear();
        foreach (var t in info.Subtitles) Subtitles.Add(new SelectableOption(t.Language, $"{t.Name} ({t.Language})", false));
        HasSubtitles = Subtitles.Count > 0;

        Entries.Clear();
        foreach (var e in info.Entries) Entries.Add(new PlaylistEntryOption(e, e.Duration is null ? string.Empty : Formatter.Duration(e.Duration, Strings)));

        HasInfo = true;
    }

    /// <summary>Items to add to the queue: one for a single video, one per selected entry for a playlist.</summary>
    public IReadOnlyList<DownloadItem> CreateItems()
    {
        if (_info is null || SelectedQuality is null) return [];
        var q = SelectedQuality.Quality;
        string subs = string.Join(',', Subtitles.Where(s => s.IsSelected).Select(s => s.Key));
        var category = q.IsAudioOnly ? FileCategory.Music : FileCategory.Video;
        string dir = UseCategoryFolders ? Path.Combine(Folder, Categorizer.FolderName(category)) : Folder;

        IEnumerable<(string Url, string Title, string? Thumb)> sources = _info.IsPlaylist
            ? Entries.Where(e => e.IsSelected).Select(e => (e.Entry.Url, e.Entry.Title, e.Entry.Thumbnail))
            : [(string.IsNullOrEmpty(_info.WebpageUrl) ? Url.Trim() : _info.WebpageUrl, _info.Title, _info.Thumbnail)];

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<DownloadItem>();
        foreach (var (url, title, thumb) in sources)
        {
            string stem = FileNameHelper.Sanitize(title);
            string unique = stem;
            for (int i = 1; used.Contains(unique) || File.Exists(Path.Combine(dir, unique + ".mp4")) || File.Exists(Path.Combine(dir, unique + "." + (q.AudioFormat ?? "mkv"))); i++)
                unique = $"{stem} ({i})";
            used.Add(unique);

            items.Add(new DownloadItem
            {
                Kind = DownloadKind.Media,
                Url = url,
                Directory = dir,
                UseCategoryFolder = false,
                IsResolved = true,
                FileName = unique,
                Category = category,
                MediaTitle = title,
                ThumbnailUrl = thumb,
                MediaFormat = q.FormatSelector,
                MediaAudioFormat = q.AudioFormat,
                MediaSubtitles = subs.Length > 0 ? subs : null,
                TotalBytes = _info.IsPlaylist ? -1 : q.ApproximateBytes ?? -1,
                Connections = 1,
                Status = DownloadStatus.Queued,
            });
        }
        return items;
    }
}
