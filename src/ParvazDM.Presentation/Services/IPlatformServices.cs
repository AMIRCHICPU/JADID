using ParvazDM.Core.Models;
using ParvazDM.Presentation.Theming;
using ParvazDM.Presentation.ViewModels;

namespace ParvazDM.Presentation.Services;

/// <summary>Runs work on the UI thread.</summary>
public interface IUiDispatcher
{
    bool HasThreadAccess { get; }
    void Post(Action action);
    /// <summary>Repeating UI-thread timer; dispose to stop.</summary>
    IDisposable StartTimer(TimeSpan interval, Action tick);
}

/// <summary>Dialogs implemented by the WinUI layer.</summary>
public interface IDialogService
{
    Task<bool> ShowAddDownloadAsync(AddDownloadViewModel viewModel);
    Task<bool> ShowVideoAsync(VideoViewModel viewModel);
    /// <summary>Returns the new link, or null when cancelled.</summary>
    Task<string?> ShowReplaceLinkAsync(string currentUrl);
    /// <summary>Returns null when cancelled; otherwise whether files should be deleted too.</summary>
    Task<bool?> ConfirmRemoveAsync(int count);
    Task<string?> PickFolderAsync(string? startFolder);
    Task ShowMessageAsync(string title, string message);
}

/// <summary>Opening files and folders. Only when the user asks; nothing is executed automatically.</summary>
public interface IShellService
{
    void OpenFile(string path);
    void ShowInFolder(string path);
    void CopyText(string text);
}

public interface INotificationService
{
    void DownloadCompleted(DownloadItem item);
    void DownloadFailed(DownloadItem item, string reason);
}

public interface IStartupService
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}

/// <summary>Windows Credential Manager wrapper.</summary>
public interface ICredentialStore
{
    string? ReadPassword(string target);
    void WritePassword(string target, string userName, string password);
    void Delete(string target);
}

public interface IThemeService
{
    void Apply(ThemeTokens tokens);
    /// <summary>True when Windows apps are set to dark mode (for the "System" theme option).</summary>
    bool SystemPrefersDark { get; }
}
