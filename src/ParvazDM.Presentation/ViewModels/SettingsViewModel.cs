using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Video;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Theming;

namespace ParvazDM.Presentation.ViewModels;

public sealed partial class AccentOption(string key, string hex, Func<string> label) : ObservableObject
{
    public string Key { get; } = key;
    public string Hex { get; } = hex;
    public string Label => label();
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public void RefreshLabel() => OnPropertyChanged(nameof(Label));
}

/// <summary>Every change is saved and applied immediately; there is no Save button and no restart.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppHost _host;
    private bool _loading;

    public SettingsViewModel(AppHost host)
    {
        _host = host;
        Strings = host.Strings;
        foreach (var (name, color) in ThemePalette.Presets)
            Accents.Add(new AccentOption(name, color.ToHex(), () => Strings.Get("Accent" + name)));
        Strings.LanguageChanged += (_, _) =>
        {
            foreach (var a in Accents) a.RefreshLabel();
            RefreshToolStatus();
        };
        Load();
    }

    public Strings Strings { get; }
    public List<AccentOption> Accents { get; } = [];
    public string Version => typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    public string VersionText => Strings.Format(nameof(Strings.AboutVersion), Version);

    [ObservableProperty] public partial string Folder { get; set; } = string.Empty;
    [ObservableProperty] public partial bool UseCategoryFolders { get; set; }
    [ObservableProperty] public partial double Connections { get; set; }
    [ObservableProperty] public partial double Concurrent { get; set; }
    [ObservableProperty] public partial double Retries { get; set; }
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool WatchClipboard { get; set; }
    [ObservableProperty] public partial bool ResumeOnStartup { get; set; }
    [ObservableProperty] public partial bool ShowNotifications { get; set; }
    [ObservableProperty] public partial bool MinimizeToTray { get; set; }
    /// <summary>0 = Dark, 1 = Light, 2 = System.</summary>
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    /// <summary>0 = فارسی, 1 = English.</summary>
    [ObservableProperty] public partial int LanguageIndex { get; set; }
    [ObservableProperty] public partial bool IsCustomAccent { get; set; }
    [ObservableProperty] public partial string CustomAccent { get; set; } = "#8B5CF6";
    /// <summary>0 = none, 1 = system, 2 = manual.</summary>
    [ObservableProperty] public partial int ProxyIndex { get; set; }
    [ObservableProperty] public partial string ProxyHost { get; set; } = string.Empty;
    [ObservableProperty] public partial double ProxyPort { get; set; } = 8080;
    [ObservableProperty] public partial string ProxyUser { get; set; } = string.Empty;
    [ObservableProperty] public partial string ProxyPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ProxyBypassLocal { get; set; }
    public bool IsManualProxy => ProxyIndex == 2;

    [ObservableProperty] public partial string YtDlpStatus { get; private set; } = string.Empty;
    [ObservableProperty] public partial string FfmpegStatus { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DenoStatus { get; private set; } = string.Empty;
    [ObservableProperty] public partial string UpdateMessage { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool IsUpdating { get; private set; }

    private void Load()
    {
        _loading = true;
        var s = _host.Settings;
        Folder = s.DownloadFolder;
        UseCategoryFolders = s.UseCategoryFolders;
        Connections = s.ConnectionsPerDownload;
        Concurrent = s.MaxConcurrentDownloads;
        Retries = s.MaxRetries;
        StartWithWindows = s.StartWithWindows;
        WatchClipboard = s.WatchClipboard;
        ResumeOnStartup = s.ResumeOnStartup;
        ShowNotifications = s.ShowNotifications;
        MinimizeToTray = s.MinimizeToTray;
        ThemeIndex = s.ThemeMode switch { "Light" => 1, "System" => 2, _ => 0 };
        LanguageIndex = s.Language == Strings.English ? 1 : 0;
        CustomAccent = s.CustomAccent;
        IsCustomAccent = s.AccentPreset == ThemePalette.Custom;
        foreach (var a in Accents) a.IsSelected = !IsCustomAccent && a.Key == s.AccentPreset;
        ProxyIndex = (int)s.ProxyMode;
        ProxyHost = s.ProxyHost;
        ProxyPort = s.ProxyPort;
        ProxyUser = s.ProxyUserName ?? string.Empty;
        ProxyPassword = string.IsNullOrEmpty(s.ProxyUserName) ? string.Empty : _host.Platform.Credentials.ReadPassword(AppHost.ProxyCredentialTarget) ?? string.Empty;
        ProxyBypassLocal = s.ProxyBypassLocal;
        _loading = false;
        RefreshToolStatus();
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (_loading) return;
        _ = SaveCoreAsync(change);
    }

    private async Task SaveCoreAsync(Func<AppSettings, AppSettings> change)
    {
        try
        {
            await _host.UpdateSettingsAsync(change);
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            await _host.Platform.Dialogs.ShowMessageAsync(Strings.SettingsTitle, ex.Message);
        }
    }

    partial void OnFolderChanged(string value) => Save(s => s with { DownloadFolder = value });
    partial void OnUseCategoryFoldersChanged(bool value) => Save(s => s with { UseCategoryFolders = value });
    partial void OnConnectionsChanged(double value) => Save(s => s with { ConnectionsPerDownload = (int)Math.Round(value) });
    partial void OnConcurrentChanged(double value) => Save(s => s with { MaxConcurrentDownloads = (int)Math.Round(value) });
    partial void OnRetriesChanged(double value) => Save(s => s with { MaxRetries = (int)Math.Round(value) });
    partial void OnStartWithWindowsChanged(bool value) => Save(s => s with { StartWithWindows = value });
    partial void OnWatchClipboardChanged(bool value) => Save(s => s with { WatchClipboard = value });
    partial void OnResumeOnStartupChanged(bool value) => Save(s => s with { ResumeOnStartup = value });
    partial void OnShowNotificationsChanged(bool value) => Save(s => s with { ShowNotifications = value });
    partial void OnMinimizeToTrayChanged(bool value) => Save(s => s with { MinimizeToTray = value });
    partial void OnThemeIndexChanged(int value) => Save(s => s with { ThemeMode = value switch { 1 => "Light", 2 => "System", _ => "Dark" } });

    partial void OnLanguageIndexChanged(int value)
    {
        Save(s => s with { Language = value == 1 ? Strings.English : Strings.Persian });
        OnPropertyChanged(nameof(VersionText));
    }

    partial void OnCustomAccentChanged(string value)
    {
        if (IsCustomAccent && Rgb.TryParse(value, out _)) Save(s => s with { AccentPreset = ThemePalette.Custom, CustomAccent = value });
    }

    partial void OnProxyIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsManualProxy));
        // Manual mode takes effect with the Apply button, once the address is filled in.
        if (value != (int)ProxyMode.Manual) Save(s => s with { ProxyMode = (ProxyMode)value });
    }

    [RelayCommand]
    private void SelectAccent(AccentOption option)
    {
        IsCustomAccent = false;
        foreach (var a in Accents) a.IsSelected = ReferenceEquals(a, option);
        Save(s => s with { AccentPreset = option.Key });
    }

    [RelayCommand]
    private void UseCustomAccent()
    {
        IsCustomAccent = true;
        foreach (var a in Accents) a.IsSelected = false;
        if (Rgb.TryParse(CustomAccent, out _)) Save(s => s with { AccentPreset = ThemePalette.Custom, CustomAccent = CustomAccent });
    }

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        var picked = await _host.Platform.Dialogs.PickFolderAsync(Folder);
        if (picked is not null) Folder = picked;
    }

    /// <summary>Host, port, user and password are applied together so a half-typed address never reaches the engine.</summary>
    [RelayCommand]
    private async Task ApplyProxyAsync()
    {
        string user = ProxyUser.Trim();
        if (user.Length > 0 && ProxyPassword.Length > 0)
            _host.Platform.Credentials.WritePassword(AppHost.ProxyCredentialTarget, user, ProxyPassword);
        else
            _host.Platform.Credentials.Delete(AppHost.ProxyCredentialTarget);

        await SaveCoreAsync(s => s with
        {
            ProxyMode = (ProxyMode)ProxyIndex,
            ProxyHost = ProxyHost.Trim(),
            ProxyPort = (int)Math.Round(ProxyPort),
            ProxyUserName = user.Length > 0 ? user : null,
            ProxyBypassLocal = ProxyBypassLocal,
        });
        _host.ReloadProxy();
    }

    [RelayCommand]
    private async Task UpdateYtDlpAsync()
    {
        if (!_host.YtDlp.IsAvailable)
        {
            UpdateMessage = Strings.YtDlpNotFound;
            return;
        }
        IsUpdating = true;
        UpdateMessage = Strings.YtDlpUpdating;
        try
        {
            await Task.Run(() => _host.YtDlp.UpdateAsync(CancellationToken.None));
            UpdateMessage = Strings.YtDlpUpdated;
        }
        catch (Exception ex) when (ex is MediaToolException or System.ComponentModel.Win32Exception or IOException)
        {
            UpdateMessage = string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.YtDlpUpdateFailed, ex.Message);
        }
        finally
        {
            IsUpdating = false;
            RefreshToolStatus();
        }
    }

    public void RefreshToolStatus()
    {
        var tools = _host.YtDlp.Tools;
        FfmpegStatus = tools.FFmpeg is null ? Strings.FfmpegMissing : Strings.FfmpegFound;
        DenoStatus = tools.Deno is null ? Strings.DenoMissing : Strings.DenoFound;
        if (!_host.YtDlp.IsAvailable)
        {
            YtDlpStatus = Strings.YtDlpNotFound;
            return;
        }
        _ = LoadVersionAsync();
    }

    private async Task LoadVersionAsync()
    {
        try
        {
            string v = await Task.Run(() => _host.YtDlp.GetVersionAsync(CancellationToken.None));
            _host.Platform.Dispatcher.Post(() => YtDlpStatus = string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.YtDlpVersion, v));
        }
        catch (Exception ex) when (ex is MediaToolException or System.ComponentModel.Win32Exception or IOException)
        {
            _host.Platform.Dispatcher.Post(() => YtDlpStatus = Strings.YtDlpNotFound);
        }
    }
}
