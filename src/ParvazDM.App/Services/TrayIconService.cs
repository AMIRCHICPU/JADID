using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using ParvazDM.Presentation.Localization;

namespace ParvazDM.App.Services;

/// <summary>Icon in the notification area next to the Windows clock, with a small menu.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Strings _strings;
    private readonly TaskbarIcon _icon;
    private readonly Action _show;
    private readonly Func<Task> _pauseAll;
    private readonly Func<Task> _resumeAll;
    private readonly Action _exit;
    private int _active;

    public TrayIconService(Strings strings, Action show, Func<Task> pauseAll, Func<Task> resumeAll, Action exit)
    {
        _strings = strings;
        _show = show;
        _pauseAll = pauseAll;
        _resumeAll = resumeAll;
        _exit = exit;

        _icon = new TaskbarIcon
        {
            ContextMenuMode = ContextMenuMode.SecondWindow,
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(show),
            IconSource = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.ico")),
        };
        BuildMenu();
        UpdateTooltip(0);
        _icon.ForceCreate();
        strings.LanguageChanged += (_, _) =>
        {
            BuildMenu();
            UpdateTooltip(_active);
        };
    }

    private void BuildMenu()
    {
        var flyout = new MenuFlyout
        {
            Items =
            {
                new MenuFlyoutItem { Text = _strings.TrayShow, Command = new RelayCommand(_show) },
                new MenuFlyoutSeparator(),
                new MenuFlyoutItem { Text = _strings.TrayResumeAll, Command = new AsyncRelayCommand(_resumeAll) },
                new MenuFlyoutItem { Text = _strings.TrayPauseAll, Command = new AsyncRelayCommand(_pauseAll) },
                new MenuFlyoutSeparator(),
                new MenuFlyoutItem { Text = _strings.TrayExit, Command = new RelayCommand(_exit) },
            },
        };
        foreach (var item in flyout.Items) item.FlowDirection = _strings.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _icon.ContextFlyout = flyout;
    }

    public void UpdateTooltip(int activeDownloads)
    {
        _active = activeDownloads;
        _icon.ToolTipText = activeDownloads > 0
            ? _strings.Format(nameof(Strings.TrayTooltipActive), activeDownloads)
            : _strings.TrayTooltipIdle;
    }

    public void Dispose() => _icon.Dispose();
}
