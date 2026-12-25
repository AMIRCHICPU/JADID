using System.Text.RegularExpressions;

namespace ParvazDM.Core.Utilities;

/// <summary>Finds downloadable http(s) links in pasted text, dropped text or clipboard content.</summary>
public static partial class LinkParser
{
    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    public static IReadOnlyList<Uri> Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Uri>();
        foreach (Match m in UrlRegex().Matches(text))
        {
            string raw = m.Value.TrimEnd('.', ',', ';', ')', ']', '}', '>');
            if (TryParse(raw, out var uri) && seen.Add(uri.AbsoluteUri)) result.Add(uri);
        }
        return result;
    }

    public static bool TryParse(string? text, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrEmpty(u.Host)) return false;
        uri = u;
        return true;
    }
}
