using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ParvazDM.App.Services;
using ParvazDM.Presentation.Theming;
using ParvazDM.Presentation.ViewModels;

namespace ParvazDM.App.Views;

public sealed partial class SettingsView : UserControl
{
    private DispatcherQueueTimer? _colorDebounce;
    private string? _pendingColor;

    public SettingsView()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; private set; } = null!;

    public void Initialize(SettingsViewModel viewModel, ThemeService theme)
    {
        ViewModel = viewModel;
        Bindings.Update();
        ProxyPasswordBox.Password = viewModel.ProxyPassword;
        if (Rgb.TryParse(viewModel.CustomAccent, out var c)) AccentPicker.Color = ThemeService.ToColor(c);

        // Dragging the picker changes the color many times a second; apply after it settles briefly.
        _colorDebounce = DispatcherQueue.CreateTimer();
        _colorDebounce.Interval = TimeSpan.FromMilliseconds(200);
        _colorDebounce.IsRepeating = false;
        _colorDebounce.Tick += (_, _) =>
        {
            if (_pendingColor is null) return;
            ViewModel.CustomAccent = _pendingColor;
            if (!ViewModel.IsCustomAccent) ViewModel.UseCustomAccentCommand.Execute(null);
        };
    }

    private void OnAccentClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AccentOption option) ViewModel.SelectAccentCommand.Execute(option);
    }

    private void OnCustomColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        // Ignore programmatic updates while the custom section is closed (e.g. the initial value).
        if (ViewModel is null || _colorDebounce is null || !CustomExpander.IsExpanded) return;
        var c = args.NewColor;
        _pendingColor = new Rgb(c.R, c.G, c.B).ToHex();
        _colorDebounce.Stop();
        _colorDebounce.Start();
    }

    private void OnProxyPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) ViewModel.ProxyPassword = ProxyPasswordBox.Password;
    }
}
