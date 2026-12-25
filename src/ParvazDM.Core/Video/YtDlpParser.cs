using System.Globalization;
using System.Text.Json;

namespace ParvazDM.Core.Video;

/// <summary>Turns yt-dlp JSON and progress lines into models. Pure functions, unit tested with fixtures.</summary>
public static class YtDlpParser
{
    public const string ProgressPrefix = "[PDM]";
    public const string PostProcessPrefix = "[PDMPP]";
    public const string FilePrefix = "[PDMFILE]";

    /// <summary>Progress template passed to yt-dlp; fields are separated by '|' and "NA" means unknown.</summary>
    public const string ProgressTemplate =
        "download:" + ProgressPrefix + "%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s";

    public const string PostProcessTemplate = "postprocess:" + PostProcessPrefix + "%(progress.status)s|%(progress.postprocessor)s";

    private static readonly int[] StandardHeights = [4320, 2160, 1440, 1080, 720, 480, 360, 240, 144];

    public static MediaInfo ParseInfo(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string type = Str(root, "_type") ?? "video";

        if (type is "playlist" or "multi_video")
        {
            var entries = new List<PlaylistEntry>();
            if (root.TryGetProperty("entries", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var e in arr.EnumerateArray())
                {
                    i++;
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    string? url = Str(e, "webpage_url") ?? Str(e, "url");
                    string id = Str(e, "id") ?? i.ToString(CultureInfo.InvariantCulture);
                    if (url is null) continue;
                    if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && Str(e, "ie_key") == "Youtube")
                        url = "https://www.youtube.com/watch?v=" + url;
                    entries.Add(new PlaylistEntry(i, id, Str(e, "title") ?? id, url, Seconds(e, "duration"), BestThumbnail(e)));
                }
            }
            return new MediaInfo
            {
                Id = Str(root, "id") ?? string.Empty,
                Title = Str(root, "title") ?? Str(root, "id") ?? "Playlist",
                WebpageUrl = Str(root, "webpage_url") ?? Str(root, "original_url") ?? string.Empty,
                Uploader = Str(root, "uploader") ?? Str(root, "channel"),
                Thumbnail = BestThumbnail(root) ?? entries.FirstOrDefault()?.Thumbnail,
                Extractor = Str(root, "extractor_key"),
                IsPlaylist = true,
                Entries = entries,
                Qualities = GenericQualities(),
            };
        }

        var formats = new List<JsonElement>();
        if (root.TryGetProperty("formats", out var fmts) && fmts.ValueKind == JsonValueKind.Array)
            formats.AddRange(fmts.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object));

        bool drm = formats.Count > 0 && formats.All(f => Bool(f, "has_drm"));
        var usable = formats.Where(f => !Bool(f, "has_drm")).ToList();

        var subs = new List<SubtitleTrack>();
        if (root.TryGetProperty("subtitles", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            foreach (var lang in s.EnumerateObject())
            {
                if (lang.Name == "live_chat") continue;
                string name = lang.Value.ValueKind == JsonValueKind.Array && lang.Value.GetArrayLength() > 0
                    ? Str(lang.Value[0], "name") ?? lang.Name : lang.Name;
                subs.Add(new SubtitleTrack(lang.Name, name, false));
            }
        }

        return new MediaInfo
        {
            Id = Str(root, "id") ?? string.Empty,
            Title = Str(root, "title") ?? Str(root, "id") ?? "video",
            WebpageUrl = Str(root, "webpage_url") ?? Str(root, "original_url") ?? string.Empty,
            Uploader = Str(root, "uploader") ?? Str(root, "channel"),
            Thumbnail = Str(root, "thumbnail") ?? BestThumbnail(root),
            Duration = Seconds(root, "duration"),
            Extractor = Str(root, "extractor_key"),
            IsDrmProtected = drm,
            Qualities = drm ? [] : BuildQualities(usable),
            Subtitles = subs.OrderBy(t => t.Language, StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>One choice per available height (best stream at that height plus best audio), then audio-only MP3 and M4A.</summary>
    public static IReadOnlyList<MediaQuality> BuildQualities(IReadOnlyList<JsonElement> formats)
    {
        var video = formats.Where(f => Str(f, "vcodec") is { } vc && vc != "none" && Int(f, "height") is > 0).ToList();
        var audioOnly = formats.Where(f => Str(f, "vcodec") == "none" && Str(f, "acodec") is { } ac && ac != "none").ToList();

        var bestAudio = audioOnly.OrderByDescending(f => Num(f, "abr") ?? Num(f, "tbr") ?? 0).FirstOrDefault();
        long? audioSize = bestAudio.ValueKind == JsonValueKind.Object ? Size(bestAudio) : null;
        var m4aAudio = audioOnly.Where(f => Str(f, "ext") == "m4a").OrderByDescending(f => Num(f, "abr") ?? 0).FirstOrDefault();
        long? m4aSize = m4aAudio.ValueKind == JsonValueKind.Object ? Size(m4aAudio) : audioSize;

        var result = new List<MediaQuality>();
        foreach (var group in video.GroupBy(f => Int(f, "height")!.Value).OrderByDescending(g => g.Key))
        {
            var best = group.OrderByDescending(f => Num(f, "fps") ?? 0).ThenByDescending(f => Num(f, "tbr") ?? 0).First();
            int h = group.Key;
            bool progressive = Str(best, "acodec") is { } a && a != "none";
            long? size = Size(best);
            if (!progressive && size is not null && audioSize is not null) size += audioSize;
            double fps = Num(best, "fps") ?? 0;
            string label = h + "p" + (fps > 30.5 ? ((int)Math.Round(fps)).ToString(CultureInfo.InvariantCulture) : string.Empty);
            result.Add(new MediaQuality("v" + h, label, $"bv*[height<={h}]+ba/b[height<={h}]", null, h, size, ShortCodec(Str(best, "vcodec"))));
        }

        if (result.Count == 0 && formats.Count > 0)
            result.Add(new MediaQuality("best", "Best", "bv*+ba/b", null, null, formats.Select(Size).Max(), null));

        if (audioOnly.Count > 0 || video.Any(f => Str(f, "acodec") is { } ac && ac != "none"))
        {
            result.Add(new MediaQuality("mp3", "MP3", "ba/b", "mp3", null, audioSize, "mp3"));
            result.Add(new MediaQuality("m4a", "M4A", "ba[ext=m4a]/ba/b", "m4a", null, m4aSize, "aac"));
        }
        return result;
    }

    /// <summary>Choices for playlists, where formats of each entry are not known ahead of time.</summary>
    public static IReadOnlyList<MediaQuality> GenericQualities()
    {
        var list = new List<MediaQuality> { new("best", "Best", "bv*+ba/b", null, null, null, null) };
        foreach (int h in StandardHeights.Where(h => h <= 2160))
            list.Add(new MediaQuality("v" + h, h + "p", $"bv*[height<={h}]+ba/b[height<={h}]", null, h, null, null));
        list.Add(new MediaQuality("mp3", "MP3", "ba/b", "mp3", null, null, "mp3"));
        list.Add(new MediaQuality("m4a", "M4A", "ba[ext=m4a]/ba/b", "m4a", null, null, "aac"));
        return list;
    }

    public static bool TryParseProgress(string line, out MediaProgressLine progress)
    {
        progress = default;
        int at = line.IndexOf(ProgressPrefix, StringComparison.Ordinal);
        if (at < 0) return false;
        var parts = line[(at + ProgressPrefix.Length)..].Trim().Split('|');
        if (parts.Length < 5) return false;
        long? downloaded = ParseLong(parts[0]);
        if (downloaded is null) return false;
        long? total = ParseLong(parts[1]) ?? ParseLong(parts[2]);
        progress = new MediaProgressLine(downloaded.Value, total, ParseDouble(parts[3]), ParseDouble(parts[4]));
        return true;
    }

    public static bool TryParsePostProcess(string line, out string status, out string processor)
    {
        status = processor = string.Empty;
        int at = line.IndexOf(PostProcessPrefix, StringComparison.Ordinal);
        if (at < 0) return false;
        var parts = line[(at + PostProcessPrefix.Length)..].Trim().Split('|');
        status = parts[0];
        processor = parts.Length > 1 ? parts[1] : string.Empty;
        return true;
    }

    public static bool TryParseFinalFile(string line, out string path)
    {
        path = string.Empty;
        int at = line.IndexOf(FilePrefix, StringComparison.Ordinal);
        if (at < 0) return false;
        path = line[(at + FilePrefix.Length)..].Trim();
        return path.Length > 0;
    }

    public static bool LooksLikeDrm(string errorText) =>
        errorText.Contains("DRM", StringComparison.OrdinalIgnoreCase);

    private static string? ShortCodec(string? codec) => codec is null ? null : codec.Split('.')[0] switch
    {
        "avc1" => "H.264",
        "hev1" or "hvc1" => "H.265",
        "vp09" or "vp9" => "VP9",
        "av01" => "AV1",
        var other => other,
    };

    private static long? Size(JsonElement f) => ParseLongElement(f, "filesize") ?? ParseLongElement(f, "filesize_approx");

    private static string? BestThumbnail(JsonElement e)
    {
        if (Str(e, "thumbnail") is { } t) return t;
        if (e.TryGetProperty("thumbnails", out var th) && th.ValueKind == JsonValueKind.Array && th.GetArrayLength() > 0)
            return th.EnumerateArray().Select(x => Str(x, "url")).LastOrDefault(u => u is not null);
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() == "maybe"));

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static long? ParseLongElement(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : null;

    private static TimeSpan? Seconds(JsonElement e, string name) =>
        Num(e, name) is { } s && s > 0 ? TimeSpan.FromSeconds(Math.Round(s)) : null;

    private static long? ParseLong(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? (long)d : null;

    private static double? ParseDouble(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
}
