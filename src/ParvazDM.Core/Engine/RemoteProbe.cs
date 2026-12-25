using System.Net;
using System.Net.Http.Headers;
using ParvazDM.Core.Models;

namespace ParvazDM.Core.Engine;

/// <summary>What the server says about the resource before the transfer starts.</summary>
public sealed record RemoteFileInfo(
    Uri FinalUri,
    long Length,
    bool AcceptsRanges,
    string? ETag,
    bool ETagIsWeak,
    string? LastModified,
    string? SuggestedFileName,
    string? ContentType);

public static class RemoteProbe
{
    /// <summary>
    /// Ask for byte 0 only. A 206 with Content-Range proves range support and gives the full size;
    /// a 200 means ranges are not honored. HEAD is not used because many servers answer it differently from GET.
    /// </summary>
    public static async Task<RemoteFileInfo> ProbeAsync(HttpClient client, Uri uri, string? referrer, TimeSpan timeout, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Range = new RangeHeaderValue(0, 0);
        if (referrer is not null && Uri.TryCreate(referrer, UriKind.Absolute, out var r)) req.Headers.Referrer = r;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        HttpResponseMessage resp;
        try
        {
            resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TransientDownloadException("Timed out connecting to the server.");
        }
        catch (HttpRequestException ex)
        {
            throw new TransientDownloadException(ex.Message, ex, ex.StatusCode is null ? null : (int)ex.StatusCode);
        }

        using (resp)
        {
            // Empty file: "bytes=0-0" cannot be satisfied and the server answers 416 with "bytes */0".
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && resp.Content.Headers.ContentRange?.Length == 0)
            {
                return new RemoteFileInfo(resp.RequestMessage?.RequestUri ?? uri, 0, false, resp.Headers.ETag?.Tag,
                    resp.Headers.ETag?.IsWeak ?? false, resp.Content.Headers.LastModified?.ToString("R"),
                    ParseFileName(resp.Content.Headers.ContentDisposition), resp.Content.Headers.ContentType?.MediaType);
            }

            ThrowForStatus(resp);

            var finalUri = resp.RequestMessage?.RequestUri ?? uri;
            var content = resp.Content.Headers;
            long length = -1;
            bool ranges = false;

            if (resp.StatusCode == HttpStatusCode.PartialContent && content.ContentRange is { HasLength: true } cr)
            {
                length = cr.Length!.Value;
                ranges = true;
            }
            else if (resp.StatusCode == HttpStatusCode.OK)
            {
                length = content.ContentLength ?? -1;
                ranges = false;
            }
            else if (resp.StatusCode == HttpStatusCode.PartialContent)
            {
                // 206 without total length (Content-Range: bytes 0-0/*). Treat as unknown size, single connection.
                ranges = false;
            }

            // A zero-byte file answers 416 to "bytes=0-0" on some servers; handled in ThrowForStatus.
            string? etag = resp.Headers.ETag?.Tag;
            bool weak = resp.Headers.ETag?.IsWeak ?? false;
            string? lastModified = content.LastModified?.ToString("R");

            return new RemoteFileInfo(
                finalUri, length, ranges && length > 0, etag, weak, lastModified,
                ParseFileName(content.ContentDisposition), content.ContentType?.MediaType);
        }
    }

    internal static string? ParseFileName(ContentDispositionHeaderValue? cd)
    {
        if (cd is null) return null;
        string? name = cd.FileNameStar ?? cd.FileName;
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim().Trim('"');
        // Some servers send percent-encoded names in the plain filename parameter.
        if (name.Contains('%'))
        {
            try { name = Uri.UnescapeDataString(name); } catch (UriFormatException) { }
        }
        return Path.GetFileName(name.Replace('\\', '/'));
    }

    /// <summary>Classify a non-success response as transient (retry) or fatal.</summary>
    internal static void ThrowForStatus(HttpResponseMessage resp)
    {
        int code = (int)resp.StatusCode;
        if (resp.IsSuccessStatusCode) return;
        if (code == 408 || code == 429 || code >= 500)
            throw new TransientDownloadException($"Server returned {code} {resp.ReasonPhrase}.", null, code);
        if (code == 416)
            throw new DownloadException(DownloadErrorKind.RemoteFileChanged, "The server rejected the requested byte range; the file may have changed.", null, code);
        throw new DownloadException(DownloadErrorKind.Http, $"Server returned {code} {resp.ReasonPhrase}.", null, code);
    }
}
