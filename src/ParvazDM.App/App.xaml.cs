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
        if (Environment.GetEnvironmentVariable("PARVAZ_TRACE") == "1") Diagnose();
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

    /// <summary>Builds each view on its own so a startup failure names the view that caused it (PARVAZ_TRACE=1 only).</summary>
    private static void Diagnose()
    {
        foreach (var (name, create) in new (string, Func<object>)[]
        {
            ("count", () => $"{Application.Current.Resources.Count} merged={Application.Current.Resources.MergedDictionaries.Count} themes={Application.Current.Resources.ThemeDictionaries.Count} keys={string.Join(",", Application.Current.Resources.Keys.Take(12))}"),
            ("AccentButtonStyle", () => Application.Current.Resources["AccentButtonStyle"]),
            ("PdmCornerLarge", () => Application.Current.Resources["PdmCornerLarge"]),
            ("PdmAccentBrush", () => Application.Current.Resources["PdmAccentBrush"]),
            ("PdmBodyTextStyle", () => Application.Current.Resources["PdmBodyTextStyle"]),
            ("PdmTitleTextStyle", () => Application.Current.Resources["PdmTitleTextStyle"]),
            ("PdmBadgeStyle", () => Application.Current.Resources["PdmBadgeStyle"]),
            ("PdmCardStyle", () => new Microsoft.UI.Xaml.Controls.Border { Style = (Style)Application.Current.Resources["PdmCardStyle"] }),
            ("PdmLtrTextStyle", () => new Microsoft.UI.Xaml.Controls.TextBlock { Style = (Style)Application.Current.Resources["PdmLtrTextStyle"] }),
            ("PdmSidebarListItemStyle", () => new Microsoft.UI.Xaml.Controls.ListViewItem { Style = (Style)Application.Current.Resources["PdmSidebarListItemStyle"] }),
            ("PdmToolbarButtonStyle", () => new Microsoft.UI.Xaml.Controls.Button { Style = (Style)Application.Current.Resources["PdmToolbarButtonStyle"] }),
            ("SettingsView", () => new Views.SettingsView()),
            ("ShellView", () => new Views.ShellView()),
        })
        {
            try
            {
                var value = create();
                WriteLog("trace.log", "DIAG ok " + name + " = " + value);
            }
            catch (Exception ex)
            {
                WriteLog("trace.log", $"DIAG fail {name}: 0x{ex.HResult:X8} {ex}");
            }
        }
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
