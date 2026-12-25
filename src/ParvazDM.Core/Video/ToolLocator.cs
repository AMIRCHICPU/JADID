namespace ParvazDM.Core.Video;

/// <summary>
/// Finds yt-dlp, FFmpeg and Deno. Search order: explicit folder, "tools" next to the app, %LOCALAPPDATA%\ParvazDM\tools, PATH.
/// </summary>
public sealed class ToolLocator(string? preferredFolder = null)
{
    public string? PreferredFolder { get; } = preferredFolder;

    public static string UserToolsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParvazDM", "tools");

    public string? YtDlp => Find("yt-dlp");
    public string? FFmpeg => Find("ffmpeg");
    public string? Deno => Find("deno");

    public IEnumerable<string> SearchFolders()
    {
        if (!string.IsNullOrEmpty(PreferredFolder)) yield return PreferredFolder;
        yield return Path.Combine(AppContext.BaseDirectory, "tools");
        yield return UserToolsFolder;
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return p;
    }

    public string? Find(string tool)
    {
        string[] names = OperatingSystem.IsWindows() ? [tool + ".exe"] : [tool, tool + ".sh"];
        foreach (var folder in SearchFolders())
        {
            foreach (var n in names)
            {
                try
                {
                    string candidate = Path.Combine(folder, n);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry.
                }
            }
        }
        return null;
    }
}
