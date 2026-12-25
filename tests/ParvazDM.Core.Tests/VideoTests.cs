using ParvazDM.Core.Models;
using ParvazDM.Core.Tests.Infrastructure;
using ParvazDM.Core.Video;

namespace ParvazDM.Core.Tests;

public class YtDlpParserTests
{
    private const string VideoJson = """
    {
      "_type": "video", "id": "abc123", "title": "نمونه ویدیو", "webpage_url": "https://www.youtube.com/watch?v=abc123",
      "uploader": "Channel", "thumbnail": "https://i.ytimg.com/vi/abc123/hq.jpg", "duration": 212.4, "extractor_key": "Youtube",
      "subtitles": { "fa": [{"ext": "vtt", "name": "Persian"}], "en": [{"ext": "vtt", "name": "English"}], "live_chat": [] },
      "formats": [
        {"format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 129.5, "filesize": 3400000},
        {"format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 140.1, "filesize": 3600000},
        {"format_id": "137", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "height": 1080, "fps": 30, "tbr": 4000, "filesize": 90000000},
        {"format_id": "299", "ext": "mp4", "vcodec": "avc1.64002a", "acodec": "none", "height": 1080, "fps": 60, "tbr": 6000, "filesize_approx": 120000000},
        {"format_id": "22", "ext": "mp4", "vcodec": "avc1.64001F", "acodec": "mp4a.40.2", "height": 720, "fps": 30, "tbr": 2000, "filesize": 50000000},
        {"format_id": "sb0", "ext": "mhtml", "vcodec": "none", "acodec": "none"}
      ]
    }
    """;

    [Fact]
    public void Parses_video_info_and_builds_qualities()
    {
        var info = YtDlpParser.ParseInfo(VideoJson);
        Assert.False(info.IsPlaylist);
        Assert.False(info.IsDrmProtected);
        Assert.Equal("نمونه ویدیو", info.Title);
        Assert.Equal(TimeSpan.FromSeconds(212), info.Duration);
        Assert.Equal(["en", "fa"], info.Subtitles.Select(s => s.Language));

        var q1080 = info.Qualities.Single(q => q.Height == 1080);
        Assert.Equal("1080p60", q1080.Label);
        Assert.Equal(120000000 + 3600000, q1080.ApproximateBytes); // video + best audio (opus 140 kbps)
        Assert.Equal("bv*[height<=1080]+ba/b[height<=1080]", q1080.FormatSelector);

        var q720 = info.Qualities.Single(q => q.Height == 720);
        Assert.Equal(50000000, q720.ApproximateBytes); // progressive: audio already inside

        Assert.Contains(info.Qualities, q => q.AudioFormat == "mp3");
        Assert.Equal(3400000, info.Qualities.Single(q => q.AudioFormat == "m4a").ApproximateBytes);
    }

    [Fact]
    public void Detects_drm_when_every_format_is_protected()
    {
        const string json = """{"id":"x","title":"t","formats":[{"format_id":"a","has_drm":true,"vcodec":"avc1","height":720}]}""";
        var info = YtDlpParser.ParseInfo(json);
        Assert.True(info.IsDrmProtected);
        Assert.Empty(info.Qualities);
        Assert.True(YtDlpParser.LooksLikeDrm("ERROR: [Netflix] This video is DRM protected"));
    }

    [Fact]
    public void Parses_flat_playlist()
    {
        const string json = """
        {"_type":"playlist","id":"PL1","title":"لیست","entries":[
          {"_type":"url","ie_key":"Youtube","id":"v1","url":"https://www.youtube.com/watch?v=v1","title":"One","duration":61},
          {"_type":"url","ie_key":"Youtube","id":"v2","url":"v2","title":"Two"}
        ]}
        """;
        var info = YtDlpParser.ParseInfo(json);
        Assert.True(info.IsPlaylist);
        Assert.Equal(2, info.Entries.Count);
        Assert.Equal("https://www.youtube.com/watch?v=v2", info.Entries[1].Url);
        Assert.Equal(2, info.Entries[1].Index);
        Assert.Contains(info.Qualities, q => q.Height == 1080);
    }

    [Theory]
    [InlineData("[PDM]1024|4096|NA|512.5|6", 1024L, 4096L, 512.5)]
    [InlineData("[PDM]2048|NA|10000|NA|NA", 2048L, 10000L, null)]
    public void Parses_progress_lines(string line, long downloaded, long total, double? speed)
    {
        Assert.True(YtDlpParser.TryParseProgress(line, out var p));
        Assert.Equal(downloaded, p.Downloaded);
        Assert.Equal(total, p.Total);
        Assert.Equal(speed, p.Speed);
    }

    [Fact]
    public void Parses_postprocess_and_final_file_and_errors()
    {
        Assert.True(YtDlpParser.TryParsePostProcess("[PDMPP]started|Merger", out var st, out var pp));
        Assert.Equal(("started", "Merger"), (st, pp));
        Assert.True(YtDlpParser.TryParseFinalFile("[PDMFILE]C:\\x\\a b.mp4", out var path));
        Assert.Equal("C:\\x\\a b.mp4", path);
        Assert.Equal("Unsupported URL: x", YtDlpService.ExtractError("WARNING: w\nERROR: Unsupported URL: x\n"));
        Assert.False(YtDlpParser.TryParseProgress("[download] 10%", out _));
    }
}

/// <summary>Runs <see cref="MediaDownloadJob"/> against a fake yt-dlp script (Linux/macOS test hosts only).</summary>
public sealed class MediaDownloadJobTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _tools;

    public MediaDownloadJobTests()
    {
        _tools = Path.Combine(_dir.Path, "tools");
        Directory.CreateDirectory(_tools);
    }

    public void Dispose() => _dir.Dispose();

    private void WriteFakeYtDlp(string body)
    {
        string path = Path.Combine(_tools, "yt-dlp");
        File.WriteAllText(path, "#!/bin/sh\n" + body.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private DownloadItem NewItem() => new()
    {
        Kind = DownloadKind.Media,
        Url = "https://video.example/watch?v=1",
        Directory = Path.Combine(_dir.Path, "out"),
        FileName = "My Video",
        MediaFormat = "bv*+ba/b",
        TotalBytes = 3000,
    };

    [Fact]
    public async Task Reports_progress_across_streams_and_completes()
    {
        if (OperatingSystem.IsWindows()) return;
        // Arguments: find the value after -o, replace %(ext)s with mp4, write the file, print progress for two streams.
        WriteFakeYtDlp("""
            out=""
            prev=""
            for a in "$@"; do
              if [ "$prev" = "-o" ]; then out="$a"; fi
              prev="$a"
            done
            file=$(echo "$out" | sed 's/%(ext)s/mp4/')
            echo "[PDM]1000|2000|NA|1000|1"
            echo "[PDM]2000|2000|NA|1000|0"
            echo "[PDM]500|1000|NA|1000|1"
            echo "[PDM]1000|1000|NA|1000|0"
            echo "[PDMPP]started|Merger"
            mkdir -p "$(dirname "$file")"
            printf 'merged-content' > "$file"
            echo "[PDMFILE]$file"
            exit 0
            """);

        var item = NewItem();
        var job = new MediaDownloadJob(item, new YtDlpService(new ToolLocator(_tools)), new MemoryStore()) { ProgressInterval = TimeSpan.Zero };
        var statuses = new List<DownloadStatus>();
        long maxDownloaded = 0;
        job.StatusChanged += (_, e) => { lock (statuses) statuses.Add(e.NewStatus); };
        job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > maxDownloaded) maxDownloaded = p.DownloadedBytes; };

        await job.RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal("My Video.mp4", item.FileName);
        Assert.Equal("merged-content", File.ReadAllText(item.FullPath));
        Assert.Contains(DownloadStatus.Processing, statuses);
        Assert.True(maxDownloaded >= 3000, $"max {maxDownloaded}");
        Assert.Equal(FileCategory.Video, item.Category);
    }

    [Fact]
    public async Task Audio_only_passes_extract_arguments()
    {
        var item = NewItem();
        item.MediaAudioFormat = "mp3";
        item.MediaSubtitles = "fa,en";
        var args = new MediaDownloadJob(item, new YtDlpService(new ToolLocator(_tools)), null).BuildArguments();
        Assert.Contains("-x", args);
        Assert.Equal("mp3", args[args.IndexOf("--audio-format") + 1]);
        Assert.Equal("fa,en", args[args.IndexOf("--sub-langs") + 1]);
        Assert.Equal(item.Url, args[^1]);
        Assert.Equal("--", args[^2]);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Drm_error_is_reported_as_unsupported()
    {
        if (OperatingSystem.IsWindows()) return;
        WriteFakeYtDlp("echo 'ERROR: [generic] This video is DRM protected' 1>&2\nexit 1\n");
        var item = NewItem();
        await new MediaDownloadJob(item, new YtDlpService(new ToolLocator(_tools)), null).RunAsync(CancellationToken.None);
        Assert.Equal(DownloadStatus.Error, item.Status);
        Assert.Equal(DownloadErrorKind.DrmProtected, item.ErrorKind);
    }

    [Fact]
    public async Task Cancel_kills_the_process_and_pauses()
    {
        if (OperatingSystem.IsWindows()) return;
        WriteFakeYtDlp("echo '[PDM]10|100|NA|10|9'\nsleep 30\n");
        var item = NewItem();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await new MediaDownloadJob(item, new YtDlpService(new ToolLocator(_tools)), null).RunAsync(cts.Token);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadStatus.Paused, item.Status);
        Assert.Equal(10, item.DownloadedBytes);
    }

    [Fact]
    public async Task Missing_tool_is_reported()
    {
        var item = NewItem();
        var locator = new ToolLocator(Path.Combine(_dir.Path, "none"));
        if (locator.YtDlp is not null) return; // a real yt-dlp on PATH; nothing to assert
        await new MediaDownloadJob(item, new YtDlpService(locator), null).RunAsync(CancellationToken.None);
        Assert.Equal(DownloadErrorKind.ToolMissing, item.ErrorKind);
    }
}
