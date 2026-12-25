using System.Security.Cryptography;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Queue;
using ParvazDM.Core.Tests.Infrastructure;

namespace ParvazDM.Core.Tests;

public sealed class DownloadManagerTests : IAsyncLifetime
{
    private TestFileServer _server = null!;
    private readonly TempDir _dir = new();
    private readonly HttpClient _client = HttpClientProvider.Create(new ProxySettings { Mode = ProxyMode.None });
    private DownloadRepository _repo = null!;

    public async Task InitializeAsync()
    {
        _server = await TestFileServer.StartAsync();
        _repo = new DownloadRepository(Path.Combine(_dir.Path, "m.db"));
        await _repo.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        await _server.DisposeAsync();
        _client.Dispose();
        _dir.Dispose();
    }

    private AddDownloadRequest Req(Uri url, bool start = true, DownloadPriority p = DownloadPriority.Normal) => new()
    {
        Url = url.AbsoluteUri,
        Directory = _dir.Path,
        UseCategoryFolder = false,
        Connections = 2,
        Priority = p,
        StartImmediately = start,
    };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 20_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Respects_max_concurrent_and_finishes_all()
    {
        await using var mgr = new DownloadManager(_repo, _client, maxConcurrent: 2, DownloadJobTests.FastOptions);
        int peak = 0;
        mgr.ItemChanged += (_, _) => { int a = mgr.ActiveCount; if (a > peak) Interlocked.Exchange(ref peak, a); };

        var items = new List<DownloadItem>();
        for (int i = 0; i < 5; i++)
        {
            var url = _server.Add($"q{i}.bin", new ServedFile { Data = TestFileServer.RandomBytes(200 * 1024, i), ChunkDelayMs = 3 });
            items.Add(await mgr.AddAsync(Req(url)));
        }

        await WaitUntil(() => items.All(i => i.Status == DownloadStatus.Completed));
        Assert.True(peak <= 2, $"peak {peak}");
        Assert.All(items, i => Assert.True(File.Exists(i.FullPath)));
    }

    [Fact]
    public async Task High_priority_starts_before_earlier_normal_items()
    {
        await using var mgr = new DownloadManager(_repo, _client, maxConcurrent: 1, DownloadJobTests.FastOptions);
        var order = new List<string>();
        mgr.ItemChanged += (_, e) =>
        {
            if (e.Item.Status == DownloadStatus.Downloading) lock (order) if (!order.Contains(e.Item.FileName)) order.Add(e.Item.FileName);
        };

        var blocker = await mgr.AddAsync(Req(_server.Add("first.bin", new ServedFile { Data = TestFileServer.RandomBytes(300 * 1024), ChunkDelayMs = 5 })));
        await WaitUntil(() => blocker.Status == DownloadStatus.Downloading);
        await mgr.AddAsync(Req(_server.Add("normal.bin", new ServedFile { Data = TestFileServer.RandomBytes(10 * 1024) })));
        await mgr.AddAsync(Req(_server.Add("urgent.bin", new ServedFile { Data = TestFileServer.RandomBytes(10 * 1024) }), p: DownloadPriority.High));

        await WaitUntil(() => mgr.Items.All(i => i.Status == DownloadStatus.Completed));
        Assert.Equal(["first.bin", "urgent.bin", "normal.bin"], order);
    }

    [Fact]
    public async Task Pause_start_move_and_remove()
    {
        await using var mgr = new DownloadManager(_repo, _client, maxConcurrent: 3, DownloadJobTests.FastOptions);
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var a = await mgr.AddAsync(Req(_server.Add("a.bin", new ServedFile { Data = data, ChunkDelayMs = 10 })));
        var b = await mgr.AddAsync(Req(_server.Add("b.bin", new ServedFile { Data = data }), start: false));
        var c = await mgr.AddAsync(Req(_server.Add("c.bin", new ServedFile { Data = data }), start: false));

        await WaitUntil(() => a.DownloadedBytes > 64 * 1024);
        await mgr.PauseAsync(a.Id);
        Assert.Equal(DownloadStatus.Paused, a.Status);
        Assert.False(mgr.IsRunning(a.Id));

        await mgr.MoveAsync(c.Id, 0);
        Assert.Equal([c.Id, a.Id, b.Id], mgr.Items.Select(i => i.Id));
        await mgr.MoveDownAsync(c.Id);
        Assert.Equal([a.Id, c.Id, b.Id], mgr.Items.Select(i => i.Id));

        await mgr.StartAsync(a.Id);
        await WaitUntil(() => a.Status == DownloadStatus.Completed);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(File.ReadAllBytes(a.FullPath)));

        await mgr.RemoveAsync(a.Id, deleteFile: true);
        Assert.False(File.Exists(a.FullPath));
        Assert.DoesNotContain(mgr.Items, i => i.Id == a.Id);
        Assert.DoesNotContain(await _repo.LoadAllAsync(), i => i.Id == a.Id);
    }

    [Fact]
    public async Task Interrupted_downloads_resume_after_app_restart()
    {
        var data = TestFileServer.RandomBytes(1536 * 1024);
        var served = new ServedFile { Data = data, ChunkDelayMs = 10 };
        var url = _server.Add("restart.bin", served);
        Guid id;

        await using (var mgr = new DownloadManager(_repo, _client, 2, DownloadJobTests.FastOptions))
        {
            var item = await mgr.AddAsync(Req(url));
            id = item.Id;
            await WaitUntil(() => item.DownloadedBytes > 200 * 1024);
        } // app closes while downloading

        served.ChunkDelayMs = 0;
        await using var mgr2 = new DownloadManager(_repo, _client, 2, DownloadJobTests.FastOptions);
        await mgr2.LoadAsync(resumeInterrupted: true);
        var again = mgr2.Find(id)!;
        await WaitUntil(() => again.Status == DownloadStatus.Completed);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(File.ReadAllBytes(again.FullPath)));
    }

    [Fact]
    public async Task Replace_url_through_manager_and_add_many()
    {
        await using var mgr = new DownloadManager(_repo, _client, 3, DownloadJobTests.FastOptions);
        var data = TestFileServer.RandomBytes(1024 * 1024);
        var oldServed = new ServedFile { Data = data, ChunkDelayMs = 10 };
        var item = await mgr.AddAsync(Req(_server.Add("exp/file.bin", oldServed)));
        await WaitUntil(() => item.DownloadedBytes > 100 * 1024);
        await mgr.PauseAsync(item.Id);
        oldServed.ForceStatus = 410;

        var fresh = _server.Add("fresh/file.bin", new ServedFile { Data = data });
        await mgr.ReplaceUrlAsync(item.Id, fresh.AbsoluteUri);
        Assert.True(item.UrlReplaced);
        await mgr.StartAsync(item.Id);
        await WaitUntil(() => item.Status is DownloadStatus.Completed or DownloadStatus.Error);
        Assert.Equal(DownloadStatus.Completed, item.Status);

        var u1 = _server.Add("m1.txt", new ServedFile { Data = [1, 2, 3] });
        var u2 = _server.Add("m2.txt", new ServedFile { Data = [4, 5] });
        var added = await mgr.AddManyAsync($"{u1}\n{u2} {u1}", u => Req(u));
        Assert.Equal(2, added.Count);
        await WaitUntil(() => added.All(i => i.Status == DownloadStatus.Completed));
    }
}
