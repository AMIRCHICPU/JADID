using ParvazDM.Core.Models;

namespace ParvazDM.Core.Utilities;

/// <summary>Maps file extensions to categories and category subfolders.</summary>
public static class Categorizer
{
    private static readonly Dictionary<string, FileCategory> Map = Build();

    private static Dictionary<string, FileCategory> Build()
    {
        var d = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory c, params string[] exts) { foreach (var e in exts) d["." + e] = c; }

        Add(FileCategory.Video, "mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v", "mpg", "mpeg", "3gp", "ts", "m2ts", "vob", "ogv");
        Add(FileCategory.Music, "mp3", "m4a", "aac", "flac", "wav", "ogg", "oga", "opus", "wma", "alac", "aiff", "mid", "midi");
        Add(FileCategory.Documents, "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "txt", "rtf", "csv", "epub", "mobi", "md", "srt", "vtt");
        Add(FileCategory.Programs, "exe", "msi", "msix", "msixbundle", "appx", "appxbundle", "bat", "cmd", "apk", "dmg", "pkg", "deb", "rpm", "appimage");
        Add(FileCategory.Compressed, "zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz", "zst", "cab", "iso", "lz", "lzma");
        return d;
    }

    public static FileCategory FromFileName(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        // "archive.tar.gz" -> ".gz" is enough; mapped to Compressed.
        return Map.TryGetValue(ext, out var c) ? c : FileCategory.Other;
    }

    /// <summary>Folder name used on disk. Kept in English so paths stay stable when the UI language changes.</summary>
    public static string FolderName(FileCategory category) => category switch
    {
        FileCategory.Video => "Video",
        FileCategory.Music => "Music",
        FileCategory.Documents => "Documents",
        FileCategory.Programs => "Programs",
        FileCategory.Compressed => "Compressed",
        _ => "Other",
    };
}
