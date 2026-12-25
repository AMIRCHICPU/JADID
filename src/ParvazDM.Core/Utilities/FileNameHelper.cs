using System.Text;

namespace ParvazDM.Core.Utilities;

/// <summary>File name cleanup and collision handling using Windows rules on every platform.</summary>
public static class FileNameHelper
{
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public const int MaxFileNameLength = 200;
    public const string FallbackName = "download";

    /// <summary>Replace characters Windows does not allow, trim trailing dots and spaces, avoid reserved device names and cap the length.</summary>
    public static string Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return FallbackName;

        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Normalize(NormalizationForm.FormC))
        {
            if (c < 32 || Array.IndexOf(InvalidChars, c) >= 0) sb.Append('_');
            else sb.Append(c);
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0 || cleaned.All(ch => ch == '_' || ch == '.')) cleaned = FallbackName;

        string stem = Path.GetFileNameWithoutExtension(cleaned);
        string ext = Path.GetExtension(cleaned);
        if (ReservedNames.Contains(stem)) stem = "_" + stem;

        if (ext.Length > 20) ext = ext[..20];
        int maxStem = MaxFileNameLength - ext.Length;
        if (stem.Length > maxStem) stem = stem[..maxStem].TrimEnd('.', ' ');
        if (stem.Length == 0) stem = FallbackName;
        return stem + ext;
    }

    /// <summary>
    /// Return a name in <paramref name="directory"/> that collides neither with an existing file, an in-progress
    /// part file, nor any name in <paramref name="reserved"/> (names owned by other downloads).
    /// Pattern: "name (1).ext", "name (2).ext", ...
    /// </summary>
    public static string MakeUnique(string directory, string fileName, Func<string, bool>? reserved = null, string partSuffix = ".pdmpart")
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = fileName;
        for (int i = 1; ; i++)
        {
            string full = Path.Combine(directory, candidate);
            bool taken = File.Exists(full) || File.Exists(full + partSuffix) || System.IO.Directory.Exists(full)
                         || (reserved?.Invoke(full) ?? false);
            if (!taken) return candidate;
            candidate = $"{stem} ({i}){ext}";
        }
    }

    /// <summary>Last path segment of a URL, percent-decoded, or empty.</summary>
    public static string FromUrl(Uri uri)
    {
        string last = uri.Segments.Length > 0 ? uri.Segments[^1] : string.Empty;
        last = Uri.UnescapeDataString(last.Trim('/'));
        return last;
    }
}
