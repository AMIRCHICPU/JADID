using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ParvazDM.Core.Tests.Infrastructure;

/// <summary>Behavior of one file served by <see cref="TestFileServer"/>. Mutable so tests can change the file mid-way.</summary>
public sealed class ServedFile
{
    public required byte[] Data { get; set; }
    public bool AcceptRanges { get; set; } = true;
    public string? ETag { get; set; } = "\"v1\"";
    public DateTimeOffset LastModified { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public bool SendContentLength { get; set; } = true;
    public string? ContentDispositionName { get; set; }
    /// <summary>When positive, responses are aborted after this many body bytes while <see cref="DropsRemaining"/> > 0.</summary>
    public int DropAfterBytes { get; set; }
    public int DropsRemaining;
    /// <summary>Delay between 16 KB chunks, to make transfers slow enough to pause.</summary>
    public int ChunkDelayMs { get; set; }
    /// <summary>Delay per chunk for responses whose range starts at 0 only (makes the first segment the slowest).</summary>
    public int FirstSegmentChunkDelayMs { get; set; }
    public int ForceStatus { get; set; }
}

public sealed class TestFileServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, ServedFile> _files = new();
    private int _concurrent;
    private int _peakConcurrent;
    private int _requests;

    public int PeakConcurrentRequests => Volatile.Read(ref _peakConcurrent);
    public int RequestCount => Volatile.Read(ref _requests);
    public Uri BaseUri { get; private set; } = null!;

    private TestFileServer(WebApplication app) => _app = app;

    public static async Task<TestFileServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var server = new TestFileServer(app);
        app.Run(server.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.BaseUri = new Uri(address.Replace("[::]", "127.0.0.1"));
        return server;
    }

    public Uri Add(string name, ServedFile file)
    {
        _files[name] = file;
        return new Uri(BaseUri, "/f/" + string.Join("/", name.Split('/').Select(Uri.EscapeDataString)));
    }

    public static byte[] RandomBytes(int size, int seed = 42)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private async Task HandleAsync(HttpContext ctx)
    {
        Interlocked.Increment(ref _requests);
        int now = Interlocked.Increment(ref _concurrent);
        int peak;
        while (now > (peak = Volatile.Read(ref _peakConcurrent)) && Interlocked.CompareExchange(ref _peakConcurrent, now, peak) != peak) { }
        try
        {
            await ServeAsync(ctx);
        }
        finally
        {
            Interlocked.Decrement(ref _concurrent);
        }
    }

    private async Task ServeAsync(HttpContext ctx)
    {
        string path = ctx.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/f/", StringComparison.Ordinal) || !_files.TryGetValue(Uri.UnescapeDataString(path[3..]), out var f))
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        if (f.ForceStatus != 0)
        {
            ctx.Response.StatusCode = f.ForceStatus;
            return;
        }

        byte[] data = f.Data;
        long from = 0, to = data.Length - 1;
        bool partial = false;
        string? range = ctx.Request.Headers.Range;

        if (f.AcceptRanges && !string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.Ordinal))
        {
            string? ifRange = ctx.Request.Headers.IfRange;
            bool conditionOk = string.IsNullOrEmpty(ifRange)
                || (ifRange.StartsWith('"') ? ifRange == f.ETag : DateTimeOffset.TryParse(ifRange, CultureInfo.InvariantCulture, out var d) && d == f.LastModified);
            if (conditionOk)
            {
                var parts = range[6..].Split('-');
                long a = long.Parse(parts[0], CultureInfo.InvariantCulture);
                long b = parts[1].Length == 0 ? data.Length - 1 : Math.Min(long.Parse(parts[1], CultureInfo.InvariantCulture), data.Length - 1);
                if (a >= data.Length)
                {
                    ctx.Response.StatusCode = 416;
                    ctx.Response.Headers.ContentRange = $"bytes */{data.Length}";
                    return;
                }
                from = a;
                to = b;
                partial = true;
            }
        }

        if (f.ETag is not null) ctx.Response.Headers.ETag = f.ETag;
        ctx.Response.Headers.LastModified = f.LastModified.ToString("R", CultureInfo.InvariantCulture);
        if (f.AcceptRanges) ctx.Response.Headers.AcceptRanges = "bytes";
        if (f.ContentDispositionName is not null)
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"fallback.bin\"; filename*=UTF-8''{Uri.EscapeDataString(f.ContentDispositionName)}";
        ctx.Response.ContentType = "application/octet-stream";

        if (partial)
        {
            ctx.Response.StatusCode = 206;
            ctx.Response.Headers.ContentRange = $"bytes {from}-{to}/{data.Length}";
        }
        else
        {
            ctx.Response.StatusCode = 200;
        }
        long length = to - from + 1;
        if (f.SendContentLength) ctx.Response.ContentLength = length;

        int sent = 0;
        int delay = from == 0 && f.FirstSegmentChunkDelayMs > 0 ? f.FirstSegmentChunkDelayMs : f.ChunkDelayMs;
        const int chunk = 16 * 1024;
        for (long pos = from; pos <= to; pos += chunk)
        {
            int n = (int)Math.Min(chunk, to - pos + 1);
            if (f.DropAfterBytes > 0 && sent >= f.DropAfterBytes && Interlocked.Decrement(ref f.DropsRemaining) >= 0)
            {
                await ctx.Response.Body.FlushAsync();
                ctx.Abort();
                return;
            }
            try
            {
                await ctx.Response.Body.WriteAsync(data.AsMemory((int)pos, n), ctx.RequestAborted);
                if (delay > 0)
                {
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    await Task.Delay(delay, ctx.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                return;
            }
            sent += n;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>A temp folder deleted at the end of the test.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "parvaz-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>In-memory store recording every save (used where SQLite is not under test).</summary>
public sealed class MemoryStore : Engine.IDownloadStore
{
    public int Saves;
    public IReadOnlyList<Models.SegmentSnapshot> LastSegments { get; private set; } = [];

    public Task SaveAsync(Models.DownloadItem item, IReadOnlyList<Models.SegmentSnapshot> segments, CancellationToken ct = default)
    {
        Interlocked.Increment(ref Saves);
        LastSegments = segments;
        return Task.CompletedTask;
    }
}
