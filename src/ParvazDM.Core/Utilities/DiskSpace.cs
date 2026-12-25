namespace ParvazDM.Core.Utilities;

public sealed class InsufficientDiskSpaceException(long required, long available, string drive)
    : IOException($"Not enough disk space on {drive}: {required} bytes required, {available} bytes available.")
{
    public long Required { get; } = required;
    public long Available { get; } = available;
    public string Drive { get; } = drive;
}

public static class DiskSpace
{
    /// <summary>Extra room kept free so the system drive is never filled to zero.</summary>
    public const long SafetyMarginBytes = 50L * 1024 * 1024;

    /// <summary>Free bytes on the volume holding <paramref name="directory"/>, or null if it cannot be determined.</summary>
    public static long? GetAvailableBytes(string directory)
    {
        try
        {
            string full = Path.GetFullPath(directory);
            // Walk up to an existing folder so DriveInfo resolves the right mount point.
            string? probe = full;
            while (probe is not null && !Directory.Exists(probe)) probe = Path.GetDirectoryName(probe);
            probe ??= Path.GetPathRoot(full) ?? full;

            // Pick the longest drive root that prefixes the path (handles mount points on any OS).
            DriveInfo? best = null;
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    string root = d.RootDirectory.FullName;
                    if (probe.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                        && (best is null || root.Length > best.RootDirectory.FullName.Length))
                        best = d;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return best?.AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Throws <see cref="InsufficientDiskSpaceException"/> if fewer than <paramref name="requiredBytes"/> + margin are free.</summary>
    public static void EnsureAvailable(string directory, long requiredBytes)
    {
        if (requiredBytes <= 0) return;
        long? free = GetAvailableBytes(directory);
        if (free is null) return; // Unknown volume: let the write itself report a failure.
        long needed = requiredBytes + SafetyMarginBytes;
        if (free.Value < needed)
            throw new InsufficientDiskSpaceException(needed, free.Value, Path.GetPathRoot(Path.GetFullPath(directory)) ?? directory);
    }
}
