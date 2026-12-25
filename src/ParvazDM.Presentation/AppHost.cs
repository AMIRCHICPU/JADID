using ParvazDM.Core.Engine;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Queue;
using ParvazDM.Core.Video;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Services;
using ParvazDM.Presentation.Theming;

namespace ParvazDM.Presentation;

/// <summary>Composition root shared by the WinUI app: storage, settings, engine, video tools, language and theme.</summary>
public sealed class AppHost : IAsyncDisposable
{
    public const string ProxyCredentialTarget = "ParvazDM/Proxy";

    private AppHost(DownloadRepository repository, Strings strings, PlatformServices platform)
    {
        Repository = repository;
        SettingsStore = new SettingsStore(repository);
        Strings = strings;
        Platform = platform;
        YtDlp = new YtDlpService(new ToolLocator());
        Http = HttpClientProvider.Create(new ProxySettings { Mode = ProxyMode.System });
        Manager = new DownloadManager(repository, Http) { MediaRunners = new MediaRunnerFactory(YtDlp) };
    }

    public DownloadRepository Repository { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; private set; } = new();
    public DownloadManager Manager { get; }
    public Strings Strings { get; }
    public YtDlpService YtDlp { get; }
    public HttpClient Http { get; private set; }
    public PlatformServices Platform { get; }

    /// <summary>Set when the database could not be opened; the UI shows the error state with a retry.</summary>
    public Exception? StartupError { get; private set; }

    public event EventHandler? SettingsChanged;

    public static async Task<AppHost> CreateAsync(PlatformServices platform, string? databasePath = null, string? stringsFolder = null)
    {
        var repo = new DownloadRepository(databasePath ?? DownloadRepository.DefaultPath);
        var strings = new Strings(stringsFolder ?? Strings.DefaultFolder, Strings.Persian);
        var host = new AppHost(repo, strings, platform);
        await host.OpenAsync().ConfigureAwait(false);
        return host;
    }

    /// <summary>Open the database and read settings. Safe to call again after a failure.</summary>
    public async Task OpenAsync()
    {
        try
        {
            await Repository.InitializeAsync().ConfigureAwait(false);
            Settings = await SettingsStore.LoadAsync().ConfigureAwait(false);
            StartupError = null;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            StartupError = ex;
        }
        ApplyAll();
    }

    /// <summary>Change, persist and apply settings at once (no restart).</summary>
    public async Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        var old = Settings;
        Settings = change(old).Normalized();
        if (StartupError is null) await SettingsStore.SaveAsync(Settings).ConfigureAwait(false);

        bool proxyChanged = old.ProxyMode != Settings.ProxyMode || old.ProxyHost != Settings.ProxyHost ||
                            old.ProxyPort != Settings.ProxyPort || old.ProxyUserName != Settings.ProxyUserName ||
                            old.ProxyBypassLocal != Settings.ProxyBypassLocal;
        ApplyAll(rebuildHttp: proxyChanged);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rebuild the HTTP client after the proxy password changed in Credential Manager.</summary>
    public void ReloadProxy() => ApplyAll(rebuildHttp: true);

    private void ApplyAll(bool rebuildHttp = true)
    {
        var s = Settings;
        if (Strings.Language != s.Language) Strings.SetLanguage(s.Language);
        ApplyTheme();

        Manager.MaxConcurrent = s.MaxConcurrentDownloads;
        Manager.EngineOptions = Manager.EngineOptions with { MaxRetries = s.MaxRetries };

        if (rebuildHttp)
        {
            var proxy = BuildProxy(s);
            var client = HttpClientProvider.Create(proxy);
            var oldClient = Http;
            Http = client;
            Manager.SetHttpClient(client);
            YtDlp.ProxyUrl = s.ProxyMode == ProxyMode.Manual ? BuildProxyUrl(proxy) : null;
            // Running jobs keep the old client until they finish; it is released with them.
            if (!ReferenceEquals(oldClient, client) && Manager.ActiveCount == 0) oldClient.Dispose();
        }

        try
        {
            if (Platform.Startup.IsEnabled != s.StartWithWindows) Platform.Startup.SetEnabled(s.StartWithWindows);
        }
        catch (UnauthorizedAccessException)
        {
            // Policy may block the Run key; the toggle simply has no effect.
        }
    }

    public void ApplyTheme()
    {
        var s = Settings;
        bool dark = s.ThemeMode switch
        {
            "Light" => false,
            "System" => Platform.Theme.SystemPrefersDark,
            _ => true,
        };
        Platform.Theme.Apply(ThemePalette.Build(ThemePalette.ResolveAccent(s.AccentPreset, s.CustomAccent), dark));
    }

    private ProxySettings BuildProxy(AppSettings s) => new()
    {
        // A manual proxy without an address cannot work; fall back to the system proxy instead of failing.
        Mode = s.ProxyMode == ProxyMode.Manual && string.IsNullOrWhiteSpace(s.ProxyHost) ? ProxyMode.System : s.ProxyMode,
        Host = s.ProxyHost,
        Port = s.ProxyPort,
        UserName = s.ProxyUserName,
        Password = string.IsNullOrEmpty(s.ProxyUserName) ? null : Platform.Credentials.ReadPassword(ProxyCredentialTarget),
        BypassLocal = s.ProxyBypassLocal,
    };

    private static string? BuildProxyUrl(ProxySettings p)
    {
        if (string.IsNullOrWhiteSpace(p.Host)) return null;
        string auth = string.IsNullOrEmpty(p.UserName) ? string.Empty
            : Uri.EscapeDataString(p.UserName) + ":" + Uri.EscapeDataString(p.Password ?? string.Empty) + "@";
        string host = p.Host.Contains("://", StringComparison.Ordinal) ? new Uri(p.Host).Host : p.Host.Trim();
        return $"http://{auth}{host}:{p.Port}";
    }

    public async ValueTask DisposeAsync()
    {
        await Manager.DisposeAsync().ConfigureAwait(false);
        await Repository.DisposeAsync().ConfigureAwait(false);
        Http.Dispose();
    }
}

/// <summary>Platform implementations handed in by the WinUI app.</summary>
public sealed record PlatformServices(
    IUiDispatcher Dispatcher,
    IDialogService Dialogs,
    IShellService Shell,
    INotificationService Notifications,
    IStartupService Startup,
    ICredentialStore Credentials,
    IThemeService Theme);
