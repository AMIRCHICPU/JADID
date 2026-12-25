using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Tests.Infrastructure;
using ParvazDM.Core.Utilities;

namespace ParvazDM.Core.Tests;

public class SegmentTests
{
    [Fact]
    public void Initial_plan_covers_every_byte_exactly_once()
    {
        long length = 10_000_003;
        var segs = SegmentPlanner.CreateInitial(length, 7, 1024);
        Assert.Equal(7, segs.Count);
        Assert.Equal(0, segs[0].Start);
        for (int i = 1; i < segs.Count; i++) Assert.Equal(segs[i - 1].End + 1, segs[i].Start);
        Assert.Equal(length - 1, segs[^1].End);
    }

    [Fact]
    public void Small_files_get_fewer_segments_and_connections_are_clamped()
    {
        Assert.Single(SegmentPlanner.CreateInitial(1000, 16, 512 * 1024));
        Assert.Equal(16, SegmentPlanner.CreateInitial(100L * 1024 * 1024, 99, 1024).Count);
        Assert.Empty(SegmentPlanner.CreateInitial(0, 8, 1024));
        Assert.True(SegmentPlanner.CreateInitial(-1, 8, 1024).Single().IsUnbounded);
    }

    [Fact]
    public void Split_cuts_after_claimed_bytes_and_never_overlaps()
    {
        var s = new Segment(0, 0, 999_999);
        var (_, count) = s.Claim(100_000);
        Assert.Equal(100_000, count);
        var tail = s.SplitHalf(1, 1000)!;
        Assert.NotNull(tail);
        Assert.Equal(s.End + 1, tail.Start);
        Assert.True(tail.Start > 100_000);
        Assert.Equal(999_999, tail.End);

        // The original worker cannot write past its new end.
        s.Commit(100_000);
        var (pos, c2) = s.Claim(int.MaxValue);
        Assert.Equal(100_000, pos);
        Assert.Equal(s.End - 100_000 + 1, c2);
        s.Commit(c2);
        Assert.True(s.IsComplete);
        Assert.Equal(0, s.Claim(10).Count);
    }

    [Fact]
    public void Split_is_refused_below_minimum()
    {
        var s = new Segment(0, 0, 1999);
        Assert.Null(s.SplitHalf(1, 1000 + 1));
        Assert.NotNull(s.SplitHalf(1, 1000));
    }

    [Fact]
    public void Rollback_releases_unwritten_claims()
    {
        var s = new Segment(0, 100, 199);
        s.Claim(50);
        s.RollbackClaims();
        Assert.Equal(100, s.UnclaimedRemaining);
        Assert.Equal(100, s.NextOffset);
    }

    [Fact]
    public void Pick_candidate_prefers_largest_remaining()
    {
        var a = new Segment(0, 0, 9_999);
        var b = new Segment(1, 10_000, 99_999);
        Assert.Same(b, SegmentPlanner.PickSplitCandidate([a, b], 100));
    }
}

public class FileNameTests
{
    [Theory]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j.txt", "a_b_c_d_e_f_g_h_i_j.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("nul", "_nul")]
    [InlineData("  report.pdf. . ", "report.pdf")]
    [InlineData("", "download")]
    [InlineData("...", "download")]
    [InlineData("فیلم جدید.mp4", "فیلم جدید.mp4")]
    public void Sanitize(string input, string expected) => Assert.Equal(expected, FileNameHelper.Sanitize(input));

    [Fact]
    public void Sanitize_caps_length_and_keeps_extension()
    {
        string name = FileNameHelper.Sanitize(new string('x', 500) + ".zip");
        Assert.True(name.Length <= FileNameHelper.MaxFileNameLength);
        Assert.EndsWith(".zip", name);
    }

    [Fact]
    public void Unique_names_skip_existing_part_and_reserved_files()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "a.zip"), "");
        File.WriteAllText(Path.Combine(dir.Path, "a (1).zip.pdmpart"), "");
        string reserved = Path.Combine(dir.Path, "a (2).zip");
        Assert.Equal("a (3).zip", FileNameHelper.MakeUnique(dir.Path, "a.zip", p => p == reserved));
    }

    [Fact]
    public void From_url_decodes()
    {
        Assert.Equal("my file.zip", FileNameHelper.FromUrl(new Uri("https://x.com/a/my%20file.zip?x=1")));
        Assert.Equal("", FileNameHelper.FromUrl(new Uri("https://x.com/")));
    }
}

public class CategorizerTests
{
    [Theory]
    [InlineData("a.MP4", FileCategory.Video)]
    [InlineData("a.flac", FileCategory.Music)]
    [InlineData("a.docx", FileCategory.Documents)]
    [InlineData("setup.msi", FileCategory.Programs)]
    [InlineData("x.tar.gz", FileCategory.Compressed)]
    [InlineData("noext", FileCategory.Other)]
    public void Maps_extensions(string name, FileCategory expected) => Assert.Equal(expected, Categorizer.FromFileName(name));
}

public class LinkParserTests
{
    [Fact]
    public void Extracts_distinct_http_links_from_text()
    {
        string text = "see https://a.com/x.zip, and (http://b.org/y.iso).\nftp://c/z dup https://a.com/x.zip\nhttps://a.com/x.zip#frag";
        var links = LinkParser.Extract(text);
        Assert.Equal(["https://a.com/x.zip", "http://b.org/y.iso", "https://a.com/x.zip#frag"], links.Select(l => l.AbsoluteUri));
    }

    [Theory]
    [InlineData("https://example.com/file", true)]
    [InlineData("file:///c:/x", false)]
    [InlineData("not a url", false)]
    public void TryParse(string text, bool ok) => Assert.Equal(ok, LinkParser.TryParse(text, out _));
}

public class HashAndDiskTests
{
    [Fact]
    public void Normalize_and_detect()
    {
        Assert.Equal(HashKind.MD5, HashVerifier.Detect("D41D8CD98F00B204E9800998ECF8427E"));
        Assert.Equal(HashKind.SHA256, HashVerifier.Detect("sha256: " + new string('A', 64)));
        Assert.Equal(new string('a', 64), HashVerifier.Normalize("SHA256:" + new string('A', 64)));
    }

    [Fact]
    public async Task Computes_known_md5()
    {
        using var dir = new TempDir();
        string f = Path.Combine(dir.Path, "abc.txt");
        await File.WriteAllTextAsync(f, "abc");
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", await HashVerifier.ComputeAsync(f, HashKind.MD5));
    }

    [Fact]
    public void Disk_space_check_throws_for_impossible_size()
    {
        using var dir = new TempDir();
        Assert.NotNull(DiskSpace.GetAvailableBytes(dir.Path));
        Assert.Throws<InsufficientDiskSpaceException>(() => DiskSpace.EnsureAvailable(dir.Path, long.MaxValue / 2));
        DiskSpace.EnsureAvailable(dir.Path, 1024);
    }

    [Fact]
    public void Speed_and_eta()
    {
        var m = new SpeedMeter(TimeSpan.FromSeconds(10));
        long f = System.Diagnostics.Stopwatch.Frequency;
        m.Sample(0, 0);
        m.Sample(1_000_000, 2 * f);
        Assert.Equal(500_000, m.BytesPerSecond, 1);
        Assert.Equal(TimeSpan.FromSeconds(4), SpeedMeter.Eta(2_000_000, 500_000));
        Assert.Null(SpeedMeter.Eta(100, 0));
    }
}

public class RepositoryTests
{
    [Fact]
    public async Task Round_trips_items_segments_and_settings()
    {
        using var dir = new TempDir();
        await using var repo = new DownloadRepository(Path.Combine(dir.Path, "db", "t.db"));
        await repo.InitializeAsync();

        var item = new DownloadItem
        {
            Url = "https://x.com/a.zip",
            Directory = dir.Path,
            FileName = "a.zip",
            TotalBytes = 1000,
            Status = DownloadStatus.Paused,
            Priority = DownloadPriority.High,
            ETag = "\"e\"",
            HashKind = HashKind.SHA256,
            ExpectedHash = "ab",
            IsResolved = true,
            SupportsRange = true,
        };
        item.SetSegments([new Segment(0, 0, 499, 100), new Segment(1, 500, 999, 50)]);
        await repo.SaveAsync(item);

        var loaded = (await repo.LoadAllAsync()).Single();
        Assert.Equal(item.Id, loaded.Id);
        Assert.Equal(DownloadPriority.High, loaded.Priority);
        Assert.Equal("\"e\"", loaded.ETag);
        Assert.Equal(150, loaded.DownloadedBytes);
        Assert.Equal([(0L, 499L, 100L), (500L, 999L, 50L)], loaded.SnapshotSegments().Select(s => (s.Start, s.End, s.Committed)));

        await repo.DeleteAsync(item.Id);
        Assert.Empty(await repo.LoadAllAsync());

        var settings = new SettingsStore(repo);
        Assert.Equal(8, (await settings.LoadAsync()).ConnectionsPerDownload);
        await settings.SaveAsync(new AppSettings { ConnectionsPerDownload = 40, Language = "en", AccentPreset = "Emerald" });
        var s2 = await settings.LoadAsync();
        Assert.Equal(16, s2.ConnectionsPerDownload);
        Assert.Equal("en", s2.Language);
        Assert.Equal("Emerald", s2.AccentPreset);
    }
}
