using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.AppLifecycle;
using ParvazDM.App.Services;
using ParvazDM.Presentation;
using ParvazDM.Presentation.ViewModels;

namespace ParvazDM.App;

public partial class App : Application
{
    private readonly bool _startMinimized;
    private MainWindow? _window;
    private AppHost? _host;
    private MainViewModel? _viewModel;
    private TrayIconService? _tray;
    private NotificationService? _notifications;
    private bool _exiting;

    public App(bool startMinimized)
    {
        _startMinimized = startMinimized;
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        if (Environment.GetEnvironmentVariable("PARVAZ_TRACE") == "1")
        {
            DebugSettings.XamlResourceReferenceFailed += (_, e) => WriteLog("trace.log", "XAML resource: " + e.Message);
            DebugSettings.BindingFailed += (_, e) => WriteLog("trace.log", "Binding: " + e.Message);
        }
    }

    public static new App Current => (App)Application.Current;

    public MainWindow? Window => _window;

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await LaunchAsync();
        }
        catch (Exception ex)
        {
            WriteLog("crash.log", ex.ToString());
            throw;
        }
    }

    private async Task LaunchAsync()
    {
        var dispatcher = new WinUiDispatcher(DispatcherQueue.GetForCurrentThread());
        var theme = new ThemeService();
        var shell = new ShellService();
        var notificationsProxy = new NotificationProxy();

        // Strings are created inside the host; dialogs and notifications need them, so wire through proxies.
        var platform = new PlatformServices(dispatcher, new DialogProxy(), shell, notificationsProxy, new StartupService(), new CredentialStore(), theme);
        _host = await AppHost.CreateAsync(platform);

        var realDialogs = new DialogService(_host.Strings, () => _window);
        ((DialogProxy)platform.Dialogs).Target = realDialogs;
        _notifications = new NotificationService(_host.Strings, shell, () => dispatcher.Post(ShowWindow));
        notificationsProxy.Target = _notifications;

        // Make popups (menus, tooltips) use the right font from the start.
        Resources["ContentControlThemeFontFamily"] = new FontFamily(_host.Strings.FontFamilyName);

        _viewModel = new MainViewModel(_host);
        _window = new MainWindow(_viewModel, _host, theme);
        _window.AppWindow.Closing += (_, e) =>
        {
            if (!_exiting && _host.Settings.MinimizeToTray)
            {
                e.Cancel = true;
                _window.AppWindow.Hide();
            }
        };
        _window.Closed += async (_, _) => await ShutdownAsync();

        _tray = new TrayIconService(_host.Strings, ShowWindow,
            () => _host.Manager.PauseAllAsync(),
            () => _host.Manager.StartAllAsync(),
            Quit);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveCount)) _tray.UpdateTooltip(_viewModel.ActiveCount);
        };

        // A second launch of the exe is redirected here: just show the window.
        AppInstance.GetCurrent().Activated += (_, _) => dispatcher.Post(ShowWindow);

        theme.Root = _window.Content as FrameworkElement;
        _host.ApplyTheme();

        if (_startMinimized && _host.Settings.MinimizeToTray) _window.AppWindow.Hide();
        else _window.Activate();

        await _viewModel.InitializeAsync();
        if (Environment.GetEnvironmentVariable("PARVAZ_SMOKE") == "1") _ = RunSmokeAsync();
    }

    public void ShowWindow()
    {
        if (_window is null) return;
        _window.AppWindow.Show();
        _window.Activate();
        if (_window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            p.Restore();
    }

    public void Quit()
    {
        _exiting = true;
        _window?.Close();
    }

    private async Task ShutdownAsync()
    {
        _exiting = true;
        _tray?.Dispose();
        _notifications?.Dispose();
        _viewModel?.Dispose();
        if (_host is not null)
        {
            // Pauses running downloads and flushes their progress so they resume after the next launch.
            await _host.DisposeAsync();
        }
        Application.Current.Exit();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e) =>
        WriteLog("crash.log", e.Message + Environment.NewLine + e.Exception);

    /// <summary>
    /// PARVAZ_SMOKE=1 (used by the CI smoke test): walks through settings, language, theme and accent so
    /// screenshots show each state. Never active in normal use.
    /// </summary>
    private async Task RunSmokeAsync()
    {
        if (_viewModel is null || _host is null) return;
        var settings = _viewModel.Settings;

        // A real multi-connection download, shown with its details panel.
        var item = await _host.Manager.AddAsync(new ParvazDM.Core.Queue.AddDownloadRequest
        {
            Url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
            Directory = Path.Combine(Path.GetTempPath(), "ParvazSmoke"),
            Connections = 8,
        });
        WriteLog("trace.log", "SMOKE download added " + item.Id);
        await Task.Delay(TimeSpan.FromSeconds(3));
        _viewModel.IsDetailsOpen = true;
        _viewModel.SelectedItem = _viewModel.Items.FirstOrDefault();

        // Video metadata through the bundled yt-dlp; logged only, since video sites may block CI machines.
        _ = Task.Run(async () =>
        {
            try
            {
                var info = await _host.YtDlp.GetInfoAsync("https://www.youtube.com/watch?v=jNQXAC9IVRw", CancellationToken.None);
                WriteLog("trace.log", $"SMOKE video ok: {info.Title} qualities={info.Qualities.Count} subtitles={info.Subtitles.Count}");
            }
            catch (Exception ex)
            {
                WriteLog("trace.log", "SMOKE video failed: " + ex.Message);
            }
        });

        await Task.Delay(TimeSpan.FromSeconds(6));
        _viewModel.IsSettingsOpen = true;
        WriteLog("trace.log", "SMOKE settings-fa");
        await Task.Delay(TimeSpan.FromSeconds(5));
        settings.LanguageIndex = 1;
        WriteLog("trace.log", "SMOKE settings-en");
        await Task.Delay(TimeSpan.FromSeconds(5));
        settings.ThemeIndex = 1;
        var emerald = settings.Accents.FirstOrDefault(a => a.Key == "Emerald");
        if (emerald is not null) settings.SelectAccentCommand.Execute(emerald);
        WriteLog("trace.log", "SMOKE light-emerald");
        await Task.Delay(TimeSpan.FromSeconds(5));
        _viewModel.IsSettingsOpen = false;
        _viewModel.IsDetailsOpen = true;
        _viewModel.SelectedItem = _viewModel.Items.FirstOrDefault();
        await Task.Delay(TimeSpan.FromSeconds(4));
        var done = _host.Manager.Items.FirstOrDefault(i => i.Id == item.Id);
        WriteLog("trace.log", $"SMOKE download status={done?.Status} bytes={done?.DownloadedBytes}/{done?.TotalBytes}");
    }

    /// <summary>Appends to a log file in %LOCALAPPDATA%\ParvazDM. Logs stay on this PC and are never sent anywhere.</summary>
    public static void WriteLog(string file, string text)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParvazDM");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, file), $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Lets services be created before the strings they need exist.</summary>
    private sealed class DialogProxy : Presentation.Services.IDialogService
    {
        public Presentation.Services.IDialogService? Target { get; set; }
        private Presentation.Services.IDialogService T => Target ?? throw new InvalidOperationException("Dialogs are not ready.");
        public Task<bool> ShowAddDownloadAsync(AddDownloadViewModel viewModel) => T.ShowAddDownloadAsync(viewModel);
        public Task<bool> ShowVideoAsync(VideoViewModel viewModel) => T.ShowVideoAsync(viewModel);
        public Task<string?> ShowReplaceLinkAsync(string currentUrl) => T.ShowReplaceLinkAsync(currentUrl);
        public Task<bool?> ConfirmRemoveAsync(int count) => T.ConfirmRemoveAsync(count);
        public Task<string?> PickFolderAsync(string? startFolder) => T.PickFolderAsync(startFolder);
        public Task ShowMessageAsync(string title, string message) => T.ShowMessageAsync(title, message);
    }

    private sealed class NotificationProxy : Presentation.Services.INotificationService
    {
        public Presentation.Services.INotificationService? Target { get; set; }
        public void DownloadCompleted(Core.Models.DownloadItem item) => Target?.DownloadCompleted(item);
        public void DownloadFailed(Core.Models.DownloadItem item, string reason) => Target?.DownloadFailed(item, reason);
    }
}
