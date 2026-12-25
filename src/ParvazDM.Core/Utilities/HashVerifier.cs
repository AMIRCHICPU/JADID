using System.Buffers;
using System.Security.Cryptography;
using ParvazDM.Core.Models;

namespace ParvazDM.Core.Utilities;

public static class HashVerifier
{
    /// <summary>Hash a file in a streaming fashion. Returns lowercase hex.</summary>
    public static async Task<string> ComputeAsync(string path, HashKind kind, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        HashAlgorithmName name = kind switch
        {
            HashKind.MD5 => HashAlgorithmName.MD5,
            HashKind.SHA256 => HashAlgorithmName.SHA256,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        using var hasher = IncrementalHash.CreateHash(name);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long total = fs.Length, done = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int read;
            while ((read = await fs.ReadAsync(buffer.AsMemory(0, 1 << 20), ct).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    /// <summary>Normalizes user-entered hashes (spaces, case, "sha256:" prefixes).</summary>
    public static string Normalize(string hash)
    {
        string h = hash.Trim();
        int colon = h.IndexOf(':');
        if (colon >= 0) h = h[(colon + 1)..];
        return new string(h.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
    }

    /// <summary>Guess the algorithm from the hex length (32 = MD5, 64 = SHA-256).</summary>
    public static HashKind Detect(string hash) => Normalize(hash).Length switch
    {
        32 => HashKind.MD5,
        64 => HashKind.SHA256,
        _ => HashKind.None,
    };
}
