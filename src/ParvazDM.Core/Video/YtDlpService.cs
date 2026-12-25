using System.Diagnostics;
using System.Text;
using ParvazDM.Core.Engine;

namespace ParvazDM.Core.Video;

/// <summary>Runs yt-dlp as a child process. Never uses a shell; arguments are passed as a list.</summary>
public sealed class YtDlpService(ToolLocator tools)
{
    public ToolLocator Tools { get; } = tools;

    /// <summary>Optional proxy URL handed to yt-dlp (e.g. http://user:pass@host:port).</summary>
    public string? ProxyUrl { get; set; }

    public bool IsAvailable => Tools.YtDlp is not null;

    /// <summary>Common arguments: tool locations and the Deno JavaScript runtime YouTube needs.</summary>
    public List<string> BaseArguments()
    {
        var args = new List<string> { "--no-colors", "--encoding", "utf-8", "--ignore-config" };
        if (Tools.FFmpeg is { } ff) args.AddRange(["--ffmpeg-location", ff]);
        if (Tools.Deno is { } deno) args.AddRange(["--js-runtimes", "deno:" + deno]);
        if (!string.IsNullOrWhiteSpace(ProxyUrl)) args.AddRange(["--proxy", ProxyUrl]);
        return args;
    }

    public async Task<MediaInfo> GetInfoAsync(string url, CancellationToken ct)
    {
        var args = BaseArguments();
        args.AddRange(["-J", "--flat-playlist", "--no-warnings", "--", url]);
        var result = await RunToEndAsync(args, ct).ConfigureAwait(false);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StdOut))
        {
            string error = ExtractError(result.StdErr);
            throw new MediaToolException(error, drm: YtDlpParser.LooksLikeDrm(error));
        }
        var info = YtDlpParser.ParseInfo(result.StdOut);
        if (info.IsDrmProtected) throw new MediaToolException("DRM protected content is not supported.", drm: true);
        return info;
    }

    public async Task<string> GetVersionAsync(CancellationToken ct)
    {
        var r = await RunToEndAsync(["--version"], ct).ConfigureAwait(false);
        return r.StdOut.Trim();
    }

    /// <summary>Self-update of the standalone yt-dlp.exe ("yt-dlp -U"). Returns the tool's own output.</summary>
    public async Task<string> UpdateAsync(CancellationToken ct)
    {
        var args = new List<string> { "-U" };
        if (!string.IsNullOrWhiteSpace(ProxyUrl)) args.AddRange(["--proxy", ProxyUrl]);
        var r = await RunToEndAsync(args, ct).ConfigureAwait(false);
        string text = (r.StdOut + "\n" + r.StdErr).Trim();
        if (r.ExitCode != 0) throw new MediaToolException(ExtractError(text));
        return text;
    }

    public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

    public async Task<ProcessResult> RunToEndAsync(IEnumerable<string> args, CancellationToken ct)
    {
        using var process = Start(args);
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
        return new ProcessResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    /// <summary>Start yt-dlp with redirected UTF-8 output.</summary>
    public Process Start(IEnumerable<string> args)
    {
        string exe = Tools.YtDlp ?? throw new MediaToolException("yt-dlp was not found.", toolMissing: true);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        return Process.Start(psi) ?? throw new MediaToolException("yt-dlp could not be started.", toolMissing: true);
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>The last "ERROR:" line, without the prefix; or the last non-empty line.</summary>
    public static string ExtractError(string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var error = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal));
        if (error is not null) return error["ERROR:".Length..].Trim();
        return lines.LastOrDefault() ?? "yt-dlp failed.";
    }
}

/// <summary>Creates <see cref="MediaDownloadJob"/> runners for the download manager.</summary>
public sealed class MediaRunnerFactory(YtDlpService service) : IMediaRunnerFactory
{
    public IDownloadRunner Create(Models.DownloadItem item, IDownloadStore store) => new MediaDownloadJob(item, service, store);
}
