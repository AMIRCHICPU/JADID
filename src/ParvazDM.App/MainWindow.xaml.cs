using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ParvazDM.App.Services;
using ParvazDM.Presentation;
using ParvazDM.Presentation.ViewModels;
using Windows.Graphics;

namespace ParvazDM.App;

public sealed partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel, AppHost host, ThemeService theme)
    {
        InitializeComponent();
        Shell.Initialize(viewModel, host, theme);

        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Shell.TitleBarElement);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        Title = host.Strings.AppTitle;
        host.Strings.LanguageChanged += (_, _) => Title = host.Strings.AppTitle;

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(1320, (int)(area.Width * 0.9));
        int height = Math.Min(840, (int)(area.Height * 0.9));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 560;
        }
    }
}
