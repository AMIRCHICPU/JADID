using System.Text.Json;
using ParvazDM.Core.Models;
using ParvazDM.Core.Tests.Infrastructure;
using ParvazDM.Presentation;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Services;
using ParvazDM.Presentation.Theming;
using ParvazDM.Presentation.ViewModels;

namespace ParvazDM.Core.Tests;

public class LocalizationTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Strings");

    [Fact]
    public void Both_languages_define_every_key_and_no_value_is_empty()
    {
        var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Folder, "en.json")))!;
        var fa = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Folder, "fa.json")))!;
        Assert.Equal(en.Keys.Order(), fa.Keys.Order());
        Assert.All(en.Values.Concat(fa.Values), v => Assert.False(string.IsNullOrWhiteSpace(v)));

        var props = typeof(Strings).GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
            .Where(p => p.PropertyType == typeof(string) && p.GetMethod!.IsPublic && p.Name is not (nameof(Strings.Language) or nameof(Strings.FontFamilyName)))
            .Select(p => p.Name).Order();
        Assert.Equal(en.Keys.Order(), props);
    }

    [Fact]
    public void Switching_language_raises_refresh_and_changes_direction()
    {
        var s = new Strings(Folder, "fa");
        Assert.True(s.IsRtl);
        Assert.Equal("افزودن دانلود", s.AddDownload);
        string? changed = null;
        s.PropertyChanged += (_, e) => changed = e.PropertyName;
        s.SetLanguage("en");
        Assert.Equal(string.Empty, changed);
        Assert.False(s.IsRtl);
        Assert.Equal("Add download", s.AddDownload);
    }

    [Fact]
    public void Formats_sizes_speeds_and_digits()
    {
        var fa = new Strings(Folder, "fa");
        var en = new Strings(Folder, "en");
        Assert.Equal("1.50 MB", Formatter.Bytes(1572864, en));
        Assert.Equal("۱٫۵۰ مگابایت", Formatter.Bytes(1572864, fa));
        Assert.Equal("512 KB/s", Formatter.Speed(512 * 1024, en));
        Assert.Equal("1:01:05", Formatter.Duration(TimeSpan.FromSeconds(3665), en));
        Assert.Equal("۴۲٪", Formatter.Percent(0.42, fa).Replace("٫۰", ""));
        Assert.Equal("۱۲ لینک پیدا شد", fa.Format(nameof(Strings.AddLinksFound), 12));
        Assert.Equal("v1.2.3 ok", Formatter.LocalizeDigits("v1.2.3 ok", false));
    }
}

public class ThemeTests
{
    [Theory]
    [InlineData("Purple", true)]
    [InlineData("Blue", false)]
    [InlineData("Emerald", true)]
    [InlineData("Orange", false)]
    [InlineData("Red", true)]
    [InlineData("Pink", false)]
    public void Presets_keep_text_readable(string preset, bool dark) => AssertReadable(ThemePalette.Build(ThemePalette.ResolveAccent(preset, ""), dark));

    [Theory]
    [InlineData("#FFFF00")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#777777")]
    [InlineData("#1E1E1E")]
    public void Any_custom_color_keeps_text_readable(string hex)
    {
        AssertReadable(ThemePalette.Build(Rgb.Parse(hex), dark: true));
        AssertReadable(ThemePalette.Build(Rgb.Parse(hex), dark: false));
    }

    private static void AssertReadable(ThemeTokens t)
    {
        Assert.True(Rgb.Contrast(t.Accent, t.OnAccent) >= 4.5, $"on-accent {Rgb.Contrast(t.Accent, t.OnAccent):F2}");
        Assert.True(Rgb.Contrast(t.AccentText, t.Surface) >= 4.5, $"accent text {Rgb.Contrast(t.AccentText, t.Surface):F2}");
        Assert.True(Rgb.Contrast(t.TextPrimary, t.Surface) >= 7);
        Assert.True(Rgb.Contrast(t.TextSecondary, t.Surface) >= 4.5);
        Assert.True(Rgb.Contrast(t.Danger, t.Surface) >= 4.5);
    }

    [Fact]
    public void Parses_colors()
    {
        Assert.Equal(new Rgb(0x8B, 0x5C, 0xF6), Rgb.Parse("#8b5cf6"));
        Assert.Equal(new Rgb(255, 0, 0), Rgb.Parse("#FFFF0000"));
        Assert.Equal(new Rgb(0xAA, 0xBB, 0xCC), Rgb.Parse("abc"));
        Assert.False(Rgb.TryParse("nope", out _));
        Assert.Equal("Custom", ThemePalette.Custom);
        Assert.Equal(Rgb.Parse("#123456"), ThemePalette.ResolveAccent("Custom", "#123456"));
    }
}

/// <summary>Platform fakes: the dispatcher runs work inline and the timer is ticked by the test.</summary>
internal sealed class FakePlatform : IUiDispatcher, IDialogService, IShellService, INotificationService, IStartupService, ICredentialStore, IThemeService
{
    public Action? TimerTick;
    public ThemeTokens? Applied;
    public List<string> Completed = [];
    public Func<AddDownloadViewModel, bool> OnAdd = _ => true;
    public bool? RemoveAnswer = false;
    private readonly Dictionary<string, string> _creds = [];

    public bool HasThreadAccess => true;
    public void Post(Action action) { lock (this) action(); }
    public IDisposable StartTimer(TimeSpan interval, Action tick) { TimerTick = tick; return new Stop(); }
    private sealed class Stop : IDisposable { public void Dispose() { } }

    public Task<bool> ShowAddDownloadAsync(AddDownloadViewModel viewModel) => Task.FromResult(OnAdd(viewModel));
    public Task<bool> ShowVideoAsync(VideoViewModel viewModel) => Task.FromResult(false);
    public Task<string?> ShowReplaceLinkAsync(string currentUrl) => Task.FromResult<string?>(null);
    public Task<bool?> ConfirmRemoveAsync(int count) => Task.FromResult(RemoveAnswer);
    public Task<string?> PickFolderAsync(string? startFolder) => Task.FromResult<string?>(null);
    public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
    public void OpenFile(string path) { }
    public void ShowInFolder(string path) { }
    public void CopyText(string text) { }
    public void DownloadCompleted(DownloadItem item) { lock (Completed) Completed.Add(item.FileName); }
    public void DownloadFailed(DownloadItem item, string reason) { }
    public bool IsEnabled { get; private set; }
    public void SetEnabled(bool enabled) => IsEnabled = enabled;
    public string? ReadPassword(string target) => _creds.GetValueOrDefault(target);
    public void WritePassword(string target, string userName, string password) => _creds[target] = password;
    public void Delete(string target) => _creds.Remove(target);
    public void Apply(ThemeTokens tokens) => Applied = tokens;
    public bool SystemPrefersDark => true;

    public PlatformServices ToServices() => new(this, this, this, this, this, this, this);
}

public sealed class MainViewModelTests : IAsyncLifetime
{
    private TestFileServer _server = null!;
    private readonly TempDir _dir = new();

    public async Task InitializeAsync() => _server = await TestFileServer.StartAsync();

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _dir.Dispose();
    }

    private static Func<string>? Debug;

    private static async Task Until(Func<bool> condition, Action tick)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException(Debug?.Invoke());
            tick();
            await Task.Delay(30);
        }
    }

    [Fact]
    public async Task Add_download_flows_into_list_counts_and_notification()
    {
        var platform = new FakePlatform();
        await using var host = await AppHost.CreateAsync(platform.ToServices(), Path.Combine(_dir.Path, "app.db"), Path.Combine(AppContext.BaseDirectory, "Strings"));
        await host.UpdateSettingsAsync(s => s with { DownloadFolder = Path.Combine(_dir.Path, "dl"), Language = "en", AccentPreset = "Emerald", ProxyMode = Core.Engine.ProxyMode.None });
        Assert.NotNull(platform.Applied);
        Assert.Equal("Add download", host.Strings.AddDownload);

        using var vm = new MainViewModel(host);
        await vm.InitializeAsync();
        void Tick() { lock (platform) platform.TimerTick!(); }
        Tick();
        Assert.False(vm.IsLoading);
        Assert.True(vm.IsEmpty);

        var data = TestFileServer.RandomBytes(300 * 1024);
        var url = _server.Add("song.mp3", new ServedFile { Data = data });
        platform.OnAdd = add =>
        {
            Assert.Single(add.Links);
            Assert.True(add.CanAdd);
            return true;
        };
        await vm.ShowAddDialogAsync("look: " + url);
        Debug = () => $"items={vm.Items.Count} mgr={string.Join(";", host.Manager.Items.Select(i => $"{i.FileName}:{i.Status}:{i.ErrorKind}:{i.ErrorMessage}"))} rows={string.Join(";", vm.Items.Select(i => i.StatusText))}";

        await Until(() => vm.Items.Count == 1 && vm.Items[0].IsCompleted, Tick);
        var row = vm.Items[0];
        Assert.Equal("song.mp3", row.Name);
        Assert.Equal("100%", row.PercentText);
        Assert.Equal(FileCategory.Music, row.Category);
        Assert.True(File.Exists(Path.Combine(_dir.Path, "dl", "Music", "song.mp3")));
        Assert.Contains("song.mp3", platform.Completed);
        Assert.Equal("1", vm.Sections.Single(s => s.Section == Section.Completed).CountText);

        vm.SelectedSection = Section.Video;
        Assert.Empty(vm.Items);
        Assert.True(vm.IsFilteredEmpty);
        vm.SelectedSection = Section.All;
        vm.SearchText = "SONG";
        Assert.Single(vm.Items);

        await host.UpdateSettingsAsync(s => s with { Language = "fa" });
        Assert.Equal("تکمیل شد", row.StatusText);
        Assert.Equal("۱۰۰٪", row.PercentText);

        vm.SelectedItem = row;
        platform.RemoveAnswer = true;
        await vm.RemoveCommand.ExecuteAsync(null);
        Tick();
        Assert.Empty(vm.Items);
        Assert.False(File.Exists(Path.Combine(_dir.Path, "dl", "Music", "song.mp3")));
    }

    [Fact]
    public async Task Clipboard_detection_respects_setting()
    {
        var platform = new FakePlatform();
        await using var host = await AppHost.CreateAsync(platform.ToServices(), Path.Combine(_dir.Path, "c.db"), Path.Combine(AppContext.BaseDirectory, "Strings"));
        using var vm = new MainViewModel(host);
        await vm.InitializeAsync();

        vm.OnClipboardText("https://example.com/a.zip");
        Assert.True(vm.IsClipboardBarOpen);
        Assert.Contains("example.com", vm.ClipboardText);
        vm.DismissClipboardCommand.Execute(null);

        await host.UpdateSettingsAsync(s => s with { WatchClipboard = false });
        vm.OnClipboardText("https://example.com/b.zip");
        Assert.False(vm.IsClipboardBarOpen);
    }

    [Fact]
    public void Add_dialog_rules()
    {
        var strings = new Strings(Path.Combine(AppContext.BaseDirectory, "Strings"), "en");
        var vm = new AddDownloadViewModel(strings, new FakePlatform(), "/tmp/x", 40, true, "https://a.com/1.zip https://a.com/2.zip");
        Assert.Equal(16, vm.Connections);
        Assert.Equal("2 links found", vm.LinksSummary);
        vm.ExpectedHash = "xyz";
        Assert.False(vm.CanAdd);
        vm.ExpectedHash = new string('a', 32);
        Assert.True(vm.CanAdd);
        var reqs = vm.BuildRequests();
        Assert.Equal(2, reqs.Count);
        Assert.All(reqs, r => Assert.Null(r.ExpectedHash)); // a checksum only applies to a single file
    }

    [Fact]
    public void Video_view_model_creates_playlist_items()
    {
        var strings = new Strings(Path.Combine(AppContext.BaseDirectory, "Strings"), "en");
        var vm = new VideoViewModel(strings, new Core.Video.YtDlpService(new Core.Video.ToolLocator(_dir.Path)), _dir.Path, true);
        vm.Populate(Core.Video.YtDlpParser.ParseInfo("""
            {"_type":"playlist","id":"P","title":"L","entries":[
              {"id":"1","url":"https://v/1","title":"Same"},{"id":"2","url":"https://v/2","title":"Same"},{"id":"3","url":"https://v/3","title":"Third"}]}
            """));
        vm.Entries[2].IsSelected = false;
        vm.SelectedQuality = vm.Qualities.Single(q => q.Quality.AudioFormat == "mp3");
        var items = vm.CreateItems();
        Assert.Equal(2, items.Count);
        Assert.Equal(["Same", "Same (1)"], items.Select(i => i.FileName));
        Assert.All(items, i => Assert.Equal(Path.Combine(_dir.Path, "Music"), i.Directory));
        Assert.All(items, i => Assert.Equal("mp3", i.MediaAudioFormat));
    }
}
