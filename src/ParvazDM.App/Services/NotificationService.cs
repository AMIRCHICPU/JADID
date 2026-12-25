using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using ParvazDM.Core.Models;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Services;

namespace ParvazDM.App.Services;

/// <summary>Windows toast notifications for finished and failed downloads. Opening happens only when the user clicks.</summary>
public sealed class NotificationService : INotificationService, IDisposable
{
    private readonly Strings _strings;
    private readonly IShellService _shell;
    private readonly Action _showWindow;
    private bool _registered;

    public NotificationService(Strings strings, IShellService shell, Action showWindow)
    {
        _strings = strings;
        _shell = shell;
        _showWindow = showWindow;
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Notifications disabled by policy; downloads still work.
            _registered = false;
        }
    }

    public void DownloadCompleted(DownloadItem item)
    {
        if (!_registered) return;
        var builder = new AppNotificationBuilder()
            .AddArgument("action", "show")
            .AddText(_strings.NotifyCompletedTitle)
            .AddText(item.FileName)
            .AddButton(new AppNotificationButton(_strings.NotifyOpen).AddArgument("action", "open").AddArgument("path", item.FullPath))
            .AddButton(new AppNotificationButton(_strings.NotifyOpenFolder).AddArgument("action", "folder").AddArgument("path", item.FullPath));
        Show(builder);
    }

    public void DownloadFailed(DownloadItem item, string reason)
    {
        if (!_registered) return;
        var builder = new AppNotificationBuilder()
            .AddArgument("action", "show")
            .AddText(_strings.NotifyErrorTitle)
            .AddText(item.FileName.Length > 0 ? item.FileName : item.Url)
            .AddText(reason);
        Show(builder);
    }

    private static void Show(AppNotificationBuilder builder)
    {
        try
        {
            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // The notification platform is unavailable right now.
        }
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        args.Arguments.TryGetValue("action", out var action);
        args.Arguments.TryGetValue("path", out var path);
        switch (action)
        {
            case "open" when path is not null:
                _shell.OpenFile(path);
                break;
            case "folder" when path is not null:
                _shell.ShowInFolder(path);
                break;
            default:
                _showWindow();
                break;
        }
    }

    public void Dispose()
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Unregister(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
