using System.Security.Cryptography;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Tests.Infrastructure;

namespace ParvazDM.Core.Tests;

public sealed class DownloadJobTests : IAsyncLifetime
{
    private TestFileServer _server = null!;
    private readonly TempDir _dir = new();
    private readonly HttpClient _client = HttpClientProvider.Create(new ProxySettings { Mode = ProxyMode.None });

    internal static readonly DownloadOptions FastOptions = new()
    {
        MinSegmentBytes = 16 * 1024,
        InitialRetryDelay = TimeSpan.FromMilliseconds(30),
        MaxRetryDelay = TimeSpan.FromMilliseconds(150),
        ReadTimeout = TimeSpan.FromSeconds(5),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        PersistInterval = TimeSpan.FromMilliseconds(150),
        MaxRetries = 10,
    };

    public async Task InitializeAsync() => _server = await TestFileServer.StartAsync();

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _client.Dispose();
        _dir.Dispose();
    }

    private DownloadItem NewItem(Uri url, int connections = 8) => new()
    {
        Url = url.AbsoluteUri,
        Directory = _dir.Path,
        Connections = connections,
        UseCategoryFolder = false,
    };

    private static void AssertSameContent(byte[] expected, string path)
    {
        Assert.True(File.Exists(path), $"missing {path}");
        Assert.Equal(SHA256.HashData(expected), SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task MultiSegment_download_matches_source_and_uses_parallel_connections()
    {
        var data = TestFileServer.RandomBytes(3 * 1024 * 1024 + 123);
        var url = _server.Add("big.bin", new ServedFile { Data = data, ChunkDelayMs = 1 });
        var item = NewItem(url, connections: 8);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(DownloadErrorKind.None, item.ErrorKind);
        Assert.Equal("big.bin", item.FileName);
        Assert.Equal(data.Length, item.TotalBytes);
        Assert.Equal(data.Length, item.DownloadedBytes);
        Assert.True(item.SupportsRange);
        AssertSameContent(data, item.FullPath);
        Assert.False(File.Exists(item.PartPath));
        Assert.True(_server.PeakConcurrentRequests >= 4, $"peak concurrency {_server.PeakConcurrentRequests}");
    }

    [Fact]
    public async Task Idle_connection_splits_the_largest_remaining_segment()
    {
        var data = TestFileServer.RandomBytes(1024 * 1024);
        // The first segment is slow, the others fast: finished connections must come back and help with segment 0.
        var url = _server.Add("uneven.bin", new ServedFile { Data = data, FirstSegmentChunkDelayMs = 40 });
        var item = NewItem(url, connections: 4);
        var job = new DownloadJob(item, _client, FastOptions);

        await job.RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        AssertSameContent(data, item.FullPath);
        Assert.True(job.PeakSegmentCount > 4, $"expected dynamic splits, peak segments = {job.PeakSegmentCount}");
    }

    [Fact]
    public async Task Server_without_range_falls_back_to_one_connection_and_reports_it()
    {
        var data = TestFileServer.RandomBytes(400 * 1024);
        var url = _server.Add("norange.bin", new ServedFile { Data = data, AcceptRanges = false });
        var item = NewItem(url, connections: 8);
        var job = new DownloadJob(item, _client, FastOptions);

        await job.RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.False(item.SupportsRange);
        Assert.Equal(DownloadNotice.NoRangeSupport, item.Notice);
        Assert.Equal(1, job.PeakSegmentCount);
        Assert.Equal(2, _server.RequestCount); // one probe + one single-connection transfer
        AssertSameContent(data, item.FullPath);
    }

    [Fact]
    public async Task Unknown_length_is_downloaded_to_the_end()
    {
        var data = TestFileServer.RandomBytes(300 * 1024 + 7);
        var url = _server.Add("chunked.bin", new ServedFile { Data = data, AcceptRanges = false, SendContentLength = false });
        var item = NewItem(url);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data.Length, item.TotalBytes);
        AssertSameContent(data, item.FullPath);
    }

    [Fact]
    public async Task Empty_file_completes()
    {
        var url = _server.Add("empty.txt", new ServedFile { Data = [] });
        var item = NewItem(url);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(0, new FileInfo(item.FullPath).Length);
    }

    [Fact]
    public async Task Dropped_connections_are_retried_until_complete()
    {
        var data = TestFileServer.RandomBytes(2 * 1024 * 1024);
        var url = _server.Add("flaky.bin", new ServedFile { Data = data, DropAfterBytes = 64 * 1024, DropsRemaining = 12 });
        var item = NewItem(url, connections: 4);
        var statuses = new List<DownloadStatus>();
        var job = new DownloadJob(item, _client, FastOptions);
        job.StatusChanged += (_, e) => { lock (statuses) statuses.Add(e.NewStatus); };

        await job.RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Contains(DownloadStatus.Retrying, statuses);
        AssertSameContent(data, item.FullPath);
    }

    [Fact]
    public async Task Dropped_connection_without_range_restarts_from_zero_and_completes()
    {
        var data = TestFileServer.RandomBytes(500 * 1024);
        var url = _server.Add("flaky-norange.bin", new ServedFile { Data = data, AcceptRanges = false, DropAfterBytes = 100 * 1024, DropsRemaining = 2 });
        var item = NewItem(url);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        AssertSameContent(data, item.FullPath);
    }

    [Fact]
    public async Task Gives_up_after_max_retries_with_network_error()
    {
        var data = TestFileServer.RandomBytes(256 * 1024);
        var url = _server.Add("dead.bin", new ServedFile { Data = data, DropAfterBytes = 16 * 1024, DropsRemaining = 10_000 });
        var item = NewItem(url, connections: 2);

        await new DownloadJob(item, _client, FastOptions with { MaxRetries = 2 }).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Error, item.Status);
        Assert.Equal(DownloadErrorKind.Network, item.ErrorKind);
    }

    [Fact]
    public async Task Pause_and_resume_across_restart_via_sqlite()
    {
        var data = TestFileServer.RandomBytes(2 * 1024 * 1024);
        var served = new ServedFile { Data = data, ChunkDelayMs = 15 };
        var url = _server.Add("resume.bin", served);
        string dbPath = Path.Combine(_dir.Path, "state.db");

        Guid id;
        long pausedAt;
        await using (var repo = new DownloadRepository(dbPath))
        {
            await repo.InitializeAsync();
            var item = NewItem(url, connections: 4);
            id = item.Id;
            await repo.SaveAsync(item);
            using var cts = new CancellationTokenSource();
            var job = new DownloadJob(item, _client, FastOptions, repo);
            job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > 400 * 1024) cts.Cancel(); };
            await job.RunAsync(cts.Token);

            Assert.Equal(DownloadStatus.Paused, item.Status);
            Assert.True(File.Exists(item.PartPath));
            pausedAt = item.DownloadedBytes;
            Assert.InRange(pausedAt, 1, data.Length - 1);
        }

        // "Restart the app": load everything from disk into new objects.
        served.ChunkDelayMs = 0;
        int requestsBefore = _server.RequestCount;
        await using (var repo = new DownloadRepository(dbPath))
        {
            await repo.InitializeAsync();
            var loaded = (await repo.LoadAllAsync()).Single(i => i.Id == id);
            Assert.Equal(DownloadStatus.Paused, loaded.Status);
            Assert.Equal(pausedAt, loaded.DownloadedBytes);
            Assert.True(loaded.SegmentCount >= 1);

            var job = new DownloadJob(loaded, _client, FastOptions, repo);
            await job.RunAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, loaded.Status);
            AssertSameContent(data, loaded.FullPath);
            Assert.True(_server.RequestCount > requestsBefore);

            var reloaded = (await repo.LoadAllAsync()).Single(i => i.Id == id);
            Assert.Equal(DownloadStatus.Completed, reloaded.Status);
            Assert.Equal(0, reloaded.SegmentCount);
        }
    }

    [Fact]
    public async Task Resume_is_refused_when_etag_changed()
    {
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var served = new ServedFile { Data = data, ChunkDelayMs = 10 };
        var url = _server.Add("changing.bin", served);
        var item = NewItem(url, connections: 2);

        using (var cts = new CancellationTokenSource())
        {
            var job = new DownloadJob(item, _client, FastOptions);
            job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > 100 * 1024) cts.Cancel(); };
            await job.RunAsync(cts.Token);
        }
        Assert.Equal(DownloadStatus.Paused, item.Status);

        served.ETag = "\"v2\"";
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Error, item.Status);
        Assert.Equal(DownloadErrorKind.RemoteFileChanged, item.ErrorKind);
        Assert.True(File.Exists(item.PartPath)); // nothing thrown away; the user decides to restart
    }

    [Fact]
    public async Task Resume_is_refused_when_last_modified_changed_and_no_etag()
    {
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var served = new ServedFile { Data = data, ETag = null, ChunkDelayMs = 10 };
        var url = _server.Add("lm.bin", served);
        var item = NewItem(url, connections: 2);

        using (var cts = new CancellationTokenSource())
        {
            var job = new DownloadJob(item, _client, FastOptions);
            job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > 100 * 1024) cts.Cancel(); };
            await job.RunAsync(cts.Token);
        }
        served.LastModified = served.LastModified.AddDays(1);
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadErrorKind.RemoteFileChanged, item.ErrorKind);
    }

    [Fact]
    public async Task Expired_link_can_be_replaced_without_losing_progress()
    {
        var data = TestFileServer.RandomBytes(1536 * 1024);
        var oldServed = new ServedFile { Data = data, ChunkDelayMs = 10, ETag = "\"mirror-a\"" };
        var oldUrl = _server.Add("mirror-a/file.zip", oldServed);
        var item = NewItem(oldUrl, connections: 4);

        using (var cts = new CancellationTokenSource())
        {
            var job = new DownloadJob(item, _client, FastOptions);
            job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > 300 * 1024) cts.Cancel(); };
            await job.RunAsync(cts.Token);
        }
        long kept = item.DownloadedBytes;
        Assert.True(kept > 0);

        oldServed.ForceStatus = 403; // the signed link expired
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);
        Assert.Equal(DownloadErrorKind.Http, item.ErrorKind);
        Assert.Equal(403, item.HttpStatusCode);
        Assert.Equal(kept, item.ComputeCommittedBytes());

        var newUrl = _server.Add("mirror-b/file.zip", new ServedFile { Data = data, ETag = "\"mirror-b\"" });
        item.Url = newUrl.AbsoluteUri;
        item.UrlReplaced = true;
        int before = _server.RequestCount;
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal("file.zip", item.FileName);
        AssertSameContent(data, item.FullPath);
        Assert.True(_server.RequestCount > before);
    }

    [Fact]
    public async Task Replacement_link_with_different_size_is_rejected()
    {
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var url = _server.Add("orig.bin", new ServedFile { Data = data, ChunkDelayMs = 10 });
        var item = NewItem(url, connections: 2);
        using (var cts = new CancellationTokenSource())
        {
            var job = new DownloadJob(item, _client, FastOptions);
            job.ProgressChanged += (_, p) => { if (p.DownloadedBytes > 100 * 1024) cts.Cancel(); };
            await job.RunAsync(cts.Token);
        }

        var other = _server.Add("other.bin", new ServedFile { Data = TestFileServer.RandomBytes(900 * 1024, seed: 7) });
        item.Url = other.AbsoluteUri;
        item.UrlReplaced = true;
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadErrorKind.LinkMismatch, item.ErrorKind);
    }

    [Theory]
    [InlineData(HashKind.SHA256)]
    [InlineData(HashKind.MD5)]
    public async Task Matching_hash_completes(HashKind kind)
    {
        var data = TestFileServer.RandomBytes(700 * 1024);
        var url = _server.Add($"hash-{kind}.iso", new ServedFile { Data = data });
        var item = NewItem(url);
        item.HashKind = kind;
        item.ExpectedHash = kind == HashKind.MD5
            ? Convert.ToHexString(MD5.HashData(data))
            : "sha256:" + Convert.ToHexString(SHA256.HashData(data));

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(Utilities.HashVerifier.Normalize(item.ExpectedHash), item.ActualHash);
    }

    [Fact]
    public async Task Wrong_hash_fails_and_keeps_the_part_file()
    {
        var data = TestFileServer.RandomBytes(300 * 1024);
        var url = _server.Add("badhash.bin", new ServedFile { Data = data });
        var item = NewItem(url);
        item.HashKind = HashKind.SHA256;
        item.ExpectedHash = new string('a', 64);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadErrorKind.HashMismatch, item.ErrorKind);
        Assert.False(File.Exists(item.FullPath));
        Assert.True(File.Exists(item.PartPath));
    }

    [Fact]
    public async Task Existing_file_gets_a_unique_name_and_content_disposition_is_used()
    {
        var data = TestFileServer.RandomBytes(64 * 1024);
        var url = _server.Add("dl?id=5", new ServedFile { Data = data, ContentDispositionName = "گزارش:نهایی.pdf" });
        File.WriteAllText(Path.Combine(_dir.Path, "گزارش_نهایی.pdf"), "existing");
        var item = NewItem(url);

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal("گزارش_نهایی (1).pdf", item.FileName);
        Assert.Equal(FileCategory.Documents, item.Category);
        AssertSameContent(data, item.FullPath);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(_dir.Path, "گزارش_نهایی.pdf")));
    }

    [Fact]
    public async Task Category_folder_is_created()
    {
        var url = _server.Add("movie.mkv", new ServedFile { Data = TestFileServer.RandomBytes(40 * 1024) });
        var item = NewItem(url);
        item.UseCategoryFolder = true;

        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);

        Assert.Equal(Path.Combine(_dir.Path, "Video", "movie.mkv"), item.FullPath);
        Assert.True(File.Exists(item.FullPath));
    }

    [Fact]
    public async Task Http_404_is_a_fatal_http_error()
    {
        var item = NewItem(new Uri(_server.BaseUri, "/f/missing.bin"));
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);
        Assert.Equal(DownloadStatus.Error, item.Status);
        Assert.Equal(DownloadErrorKind.Http, item.ErrorKind);
        Assert.Equal(404, item.HttpStatusCode);
    }

    [Fact]
    public async Task Invalid_url_is_reported()
    {
        var item = new DownloadItem { Url = "ftp://example.com/x", Directory = _dir.Path };
        await new DownloadJob(item, _client, FastOptions).RunAsync(CancellationToken.None);
        Assert.Equal(DownloadErrorKind.InvalidUrl, item.ErrorKind);
    }

    [Fact]
    public async Task Progress_is_throttled_and_checkpoints_are_written()
    {
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var url = _server.Add("progress.bin", new ServedFile { Data = data, ChunkDelayMs = 5 });
        var item = NewItem(url, connections: 2);
        var store = new MemoryStore();
        var options = FastOptions with { ProgressInterval = TimeSpan.FromMilliseconds(200) };
        var job = new DownloadJob(item, _client, options, store);
        var stamps = new List<DateTime>();
        job.ProgressChanged += (_, _) => { lock (stamps) stamps.Add(DateTime.UtcNow); };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await job.RunAsync(CancellationToken.None);
        sw.Stop();

        Assert.Equal(DownloadStatus.Completed, item.Status);
        double maxPerSecond = stamps.Count / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
        Assert.True(maxPerSecond <= 8, $"{stamps.Count} events in {sw.Elapsed.TotalSeconds:F2}s");
        Assert.True(store.Saves >= 2);
    }
}
