using System.Text.Json;
using System.Text.Json.Serialization;
using ParvazDM.Core.Engine;

namespace ParvazDM.Core.Persistence;

/// <summary>User settings. Saved as one JSON value in the settings table. The proxy password is never stored here.</summary>
public sealed record AppSettings
{
    public string DownloadFolder { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ParvazDM");

    public bool UseCategoryFolders { get; init; } = true;
    public int ConnectionsPerDownload { get; init; } = 8;
    public int MaxConcurrentDownloads { get; init; } = 3;
    public int MaxRetries { get; init; } = 30;
    public bool StartWithWindows { get; init; }
    public bool WatchClipboard { get; init; } = true;
    public bool ResumeOnStartup { get; init; } = true;
    public bool ShowNotifications { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;

    public ProxyMode ProxyMode { get; init; } = ProxyMode.System;
    public string ProxyHost { get; init; } = string.Empty;
    public int ProxyPort { get; init; } = 8080;
    public string? ProxyUserName { get; init; }
    public bool ProxyBypassLocal { get; init; } = true;

    /// <summary>"fa" or "en".</summary>
    public string Language { get; init; } = "fa";

    /// <summary>"Dark", "Light" or "System".</summary>
    public string ThemeMode { get; init; } = "Dark";

    /// <summary>Preset name (Purple, Blue, Emerald, Orange, Red, Pink) or "Custom".</summary>
    public string AccentPreset { get; init; } = "Purple";

    /// <summary>#RRGGBB used when <see cref="AccentPreset"/> is Custom.</summary>
    public string CustomAccent { get; init; } = "#8B5CF6";

    public AppSettings Normalized() => this with
    {
        ConnectionsPerDownload = DownloadOptions.ClampConnections(ConnectionsPerDownload),
        MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 10),
        MaxRetries = Math.Clamp(MaxRetries, 0, 1000),
        ProxyPort = Math.Clamp(ProxyPort, 1, 65535),
        Language = Language is "en" ? "en" : "fa",
    };
}

[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

public sealed class SettingsStore(DownloadRepository repository)
{
    private const string Key = "app";

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        string? json = await repository.GetSettingAsync(Key, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return new AppSettings();
        try
        {
            return (JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) ?? new AppSettings()).Normalized();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default) =>
        repository.SetSettingAsync(Key, JsonSerializer.Serialize(settings.Normalized(), SettingsJsonContext.Default.AppSettings), ct);
}
