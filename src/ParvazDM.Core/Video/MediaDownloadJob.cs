using System.Diagnostics;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Utilities;

namespace ParvazDM.Core.Video;

/// <summary>
/// Downloads one video or audio with yt-dlp. Pausing kills the process; yt-dlp keeps its .part files and
/// "--continue" picks them up on the next start. Video and audio streams are merged by FFmpeg automatically.
/// </summary>
public sealed class MediaDownloadJob(DownloadItem item, YtDlpService service, IDownloadStore? store) : IDownloadRunner
{
    private readonly SpeedMeter _speed = new();
    private long _completedStreamsBytes;
    private long _lastStreamDownloaded;
    private long _lastStreamTotal;
    private long _lastRaise;
    private volatile string? _finalPath;

    public DownloadItem Item => item;
    public event EventHandler<DownloadProgress>? ProgressChanged;
    public event EventHandler<DownloadStatusChangedEventArgs>? StatusChanged;

    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Output template stem: the name chosen when the item was added (no extension until yt-dlp finishes).</summary>
    private string Stem => item.FileName.Length > 0 ? item.FileName : "video";

    public List<string> BuildArguments()
    {
        var args = service.BaseArguments();
        args.AddRange([
            "--newline", "--progress", "--quiet", "--no-warnings", "--no-playlist", "--no-mtime",
            "--progress-template", YtDlpParser.ProgressTemplate,
            "--progress-template", YtDlpParser.PostProcessTemplate,
            "--print", "after_move:" + YtDlpParser.FilePrefix + "%(filepath)s",
            "--retries", "infinite", "--fragment-retries", "infinite",
            "--concurrent-fragments", "4",
            "-o", Path.Combine(item.Directory, Stem + ".%(ext)s"),
        ]);
        args.Add(item.HasProgress ? "--continue" : "--no-continue");

        if (item.MediaAudioFormat is { Length: > 0 } audio)
        {
            args.AddRange(["-f", item.MediaFormat ?? "ba/b", "-x", "--audio-format", audio, "--audio-quality", "0"]);
        }
        else
        {
            args.AddRange(["-f", item.MediaFormat ?? "bv*+ba/b", "--merge-output-format", "mp4/mkv"]);
        }

        if (item.MediaSubtitles is { Length: > 0 } subs)
            args.AddRange(["--write-subs", "--sub-langs", subs, "--convert-subs", "srt"]);

        if (item.Referrer is { Length: > 0 } r) args.AddRange(["--referer", r]);
        args.AddRange(["--", item.Url]);
        return args;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        item.ErrorKind = DownloadErrorKind.None;
        item.ErrorMessage = null;
        SetStatus(DownloadStatus.Connecting);

        if (!service.IsAvailable)
        {
            await FailAsync(DownloadErrorKind.ToolMissing, "yt-dlp was not found. Reinstall the app or update yt-dlp from Settings.").ConfigureAwait(false);
            return;
        }

        Directory.CreateDirectory(item.Directory);
        Process process;
        try
        {
            process = service.Start(BuildArguments());
        }
        catch (Exception ex) when (ex is MediaToolException or System.ComponentModel.Win32Exception)
        {
            await FailAsync(DownloadErrorKind.ToolMissing, ex.Message).ConfigureAwait(false);
            return;
        }

        var stderr = new System.Text.StringBuilder();
        using (process)
        using (ct.Register(() => YtDlpService.Kill(process)))
        {
            var errTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    lock (stderr) stderr.AppendLine(line);
                    HandleLine(line);
                }
            }, CancellationToken.None);

            string? outLine;
            while ((outLine = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
                HandleLine(outLine);

            await errTask.ConfigureAwait(false);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

            if (ct.IsCancellationRequested)
            {
                SetStatus(DownloadStatus.Paused);
                await SaveAsync().ConfigureAwait(false);
                Raise(force: true);
                return;
            }

            if (process.ExitCode != 0 || _finalPath is not { } done || !File.Exists(done))
            {
                string text;
                lock (stderr) text = stderr.ToString();
                string error = YtDlpService.ExtractError(text);
                await FailAsync(YtDlpParser.LooksLikeDrm(error) ? DownloadErrorKind.DrmProtected : DownloadErrorKind.MediaFailed, error).ConfigureAwait(false);
                return;
            }
        }

        string finalPath = _finalPath!;
        item.FileName = Path.GetFileName(finalPath);
        item.Directory = Path.GetDirectoryName(finalPath) ?? item.Directory;
        item.TotalBytes = new FileInfo(finalPath).Length;
        item.DownloadedBytes = item.TotalBytes;
        item.Category = Categorizer.FromFileName(item.FileName);
        item.CompletedAt = DateTimeOffset.UtcNow;
        SetStatus(DownloadStatus.Completed);
        await SaveAsync().ConfigureAwait(false);
        Raise(force: true);
    }

    private void HandleLine(string line)
    {
        if (YtDlpParser.TryParseProgress(line, out var p))
        {
            if (item.Status is DownloadStatus.Connecting or DownloadStatus.Processing) SetStatus(DownloadStatus.Downloading);
            lock (_speed)
            {
                // A drop in the counter means the next stream (e.g. audio after video) started.
                if (p.Downloaded + 1024 < _lastStreamDownloaded)
                    _completedStreamsBytes += Math.Max(_lastStreamTotal, _lastStreamDownloaded);
                _lastStreamDownloaded = p.Downloaded;
                if (p.Total is { } t) _lastStreamTotal = t;

                long done = _completedStreamsBytes + p.Downloaded;
                item.DownloadedBytes = done;
                long currentTotal = _completedStreamsBytes + (p.Total ?? 0);
                // The dialog's estimate covers all streams; never show less than what is already known.
                item.TotalBytes = Math.Max(item.TotalBytes, currentTotal);
                _speed.Sample(done);
            }
            Raise(force: false);
        }
        else if (YtDlpParser.TryParsePostProcess(line, out var status, out _))
        {
            if (status is "started" or "processing") SetStatus(DownloadStatus.Processing);
        }
        else if (YtDlpParser.TryParseFinalFile(line, out var path))
        {
            _finalPath = path;
        }
    }

    private void Raise(bool force)
    {
        long now = Stopwatch.GetTimestamp();
        if (!force && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastRaise), now) < ProgressInterval) return;
        Interlocked.Exchange(ref _lastRaise, now);
        double bps = item.Status == DownloadStatus.Downloading ? _speed.BytesPerSecond : 0;
        long total = item.TotalBytes;
        ProgressChanged?.Invoke(this, new DownloadProgress(item.Id, item.DownloadedBytes, total, bps,
            total > 0 ? SpeedMeter.Eta(total - item.DownloadedBytes, bps) : null, item.Status == DownloadStatus.Downloading ? 1 : 0, []));
    }

    private async Task FailAsync(DownloadErrorKind kind, string message)
    {
        item.ErrorKind = kind;
        item.ErrorMessage = message;
        SetStatus(DownloadStatus.Error);
        await SaveAsync().ConfigureAwait(false);
        Raise(force: true);
    }

    private async Task SaveAsync()
    {
        if (store is null) return;
        try { await store.SaveAsync(item, []).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private void SetStatus(DownloadStatus status)
    {
        var old = item.Status;
        if (old == status) return;
        item.Status = status;
        StatusChanged?.Invoke(this, new DownloadStatusChangedEventArgs(item, old, status));
    }
}
