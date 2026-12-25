using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ParvazDM.App.Services;
using ParvazDM.Presentation;
using ParvazDM.Presentation.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace ParvazDM.App.Views;

public sealed partial class ShellView : UserControl
{
    private AppHost? _host;
    private bool _syncingSelection;

    public ShellView()
    {
        InitializeComponent();
    }

    public MainViewModel ViewModel { get; private set; } = null!;

    public UIElement TitleBarElement => TitleBar;

    public void Initialize(MainViewModel viewModel, AppHost host, ThemeService theme)
    {
        ViewModel = viewModel;
        _host = host;
        SettingsPane.Initialize(viewModel.Settings, theme);
        Bindings.Update();

        ApplyLanguage();
        host.Strings.LanguageChanged += (_, _) => ApplyLanguage();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedSection)) SyncSectionSelection();
        };
        SyncSectionSelection();

        // On a small screen start with the details panel closed so the list keeps its room; the toggle still opens it.
        bool sized = false;
        SizeChanged += (_, e) =>
        {
            if (sized || e.NewSize.Width <= 0) return;
            sized = true;
            if (e.NewSize.Width < 1100) ViewModel.IsDetailsOpen = false;
        };

        Clipboard.ContentChanged += (_, _) => DispatcherQueue.TryEnqueue(async () => await ReadClipboardAsync());
        // Also check when the window is focused again, since a copy made in a browser may not raise the event here.
        bool hooked = false;
        Loaded += (_, _) =>
        {
            if (hooked || App.Current.Window is not { } w) return;
            hooked = true;
            w.Activated += async (_, args) =>
            {
                if (args.WindowActivationState != WindowActivationState.Deactivated) await ReadClipboardAsync();
            };
        };
    }

    /// <summary>Direction and font switch live; every child inherits them from this control.</summary>
    private void ApplyLanguage()
    {
        var strings = ViewModel.Strings;
        LayoutRoot.FlowDirection = strings.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        TitleBar.FlowDirection = FlowDirection.LeftToRight;
        FontFamily = new FontFamily(strings.FontFamilyName);
        Application.Current.Resources["ContentControlThemeFontFamily"] = FontFamily;
        SettingsPane.FontFamily = FontFamily;
        RowMenu.Items.ToList().ForEach(i => i.FlowDirection = LayoutRoot.FlowDirection);
        SortMenu.Items.ToList().ForEach(i => i.FlowDirection = LayoutRoot.FlowDirection);
    }

    // x:Bind helper functions
    public Visibility DetailsVisible(bool detailsOpen, bool settingsOpen) => detailsOpen && !settingsOpen ? Visibility.Visible : Visibility.Collapsed;
    public InfoBarSeverity Severity(bool isError) => isError ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
    public double TotalAsDouble(long total) => total;

    // ───────────── sidebar ─────────────

    private void OnSectionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || sender is not ListView list || list.SelectedItem is not SectionItem item) return;
        _syncingSelection = true;
        (ReferenceEquals(list, SectionList) ? CategoryList : SectionList).SelectedItem = null;
        _syncingSelection = false;
        ViewModel.SelectedSection = item.Section;
        ViewModel.IsSettingsOpen = false;
    }

    private void SyncSectionSelection()
    {
        _syncingSelection = true;
        SectionList.SelectedItem = ViewModel.Sections.FirstOrDefault(s => s.Section == ViewModel.SelectedSection);
        CategoryList.SelectedItem = ViewModel.CategorySections.FirstOrDefault(s => s.Section == ViewModel.SelectedSection);
        _syncingSelection = false;
    }

    // ───────────── list ─────────────

    private void OnDownloadSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = DownloadList.SelectedItems.OfType<DownloadItemViewModel>().ToList();
        ViewModel.SelectedItems = selected;
        ViewModel.SelectedItem = DownloadList.SelectedItem as DownloadItemViewModel;
    }

    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is DownloadItemViewModel row)
        {
            ViewModel.SelectedItem = row;
            if (row.IsCompleted) ViewModel.OpenFileCommand.Execute(null);
            else ViewModel.IsDetailsOpen = true;
        }
    }

    /// <summary>Right-click selects the row under the pointer before the context menu opens.</summary>
    private void OnRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is DownloadItemViewModel row && !DownloadList.SelectedItems.Contains(row))
        {
            DownloadList.SelectedItems.Clear();
            DownloadList.SelectedItem = row;
        }
    }

    private static DownloadItemViewModel? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItemViewModel;

    private async void OnRowPause(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && _host is not null) await _host.Manager.PauseAsync(row.Id);
    }

    private async void OnRowResume(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && _host is not null) await _host.Manager.StartAsync(row.Id);
    }

    private void OnRowFolder(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel.SelectedItem = row;
        ViewModel.OpenFolderCommand.Execute(null);
    }

    // ───────────── sorting ─────────────

    private void OnSortMenuOpening(object? sender, object e)
    {
        SortQueueItem.IsChecked = ViewModel.Sort == SortField.Queue;
        SortNameItem.IsChecked = ViewModel.Sort == SortField.Name;
        SortSizeItem.IsChecked = ViewModel.Sort == SortField.Size;
        SortDateItem.IsChecked = ViewModel.Sort == SortField.Date;
        SortProgressItem.IsChecked = ViewModel.Sort == SortField.Progress;
    }

    private void OnSortClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<SortField>(tag, out var field)) ViewModel.Sort = field;
    }

    // ───────────── drag and drop ─────────────

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var view = e.DataView;
        if (view.Contains(StandardDataFormats.Text) || view.Contains(StandardDataFormats.WebLink) ||
            view.Contains(StandardDataFormats.Uri) || view.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            DropHint.Visibility = Visibility.Visible;
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        var view = e.DataView;
        var parts = new List<string>();
        if (view.Contains(StandardDataFormats.WebLink)) parts.Add((await view.GetWebLinkAsync()).AbsoluteUri);
        if (view.Contains(StandardDataFormats.Text)) parts.Add(await view.GetTextAsync());
        if (view.Contains(StandardDataFormats.StorageItems))
        {
            // Text files and Internet shortcuts dropped from Explorer: read the links inside them (nothing is executed).
            foreach (var file in (await view.GetStorageItemsAsync()).OfType<StorageFile>())
            {
                string ext = Path.GetExtension(file.Path).ToLowerInvariant();
                if (ext is ".txt" or ".url" && new FileInfo(file.Path).Length < 4 * 1024 * 1024)
                    parts.Add(await FileIO.ReadTextAsync(file));
            }
        }
        if (parts.Count > 0) await ViewModel.OnDroppedTextAsync(string.Join(Environment.NewLine, parts));
    }

    // ───────────── clipboard ─────────────

    private async Task ReadClipboardAsync()
    {
        if (_host is null || !_host.Settings.WatchClipboard) return;
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
                ViewModel.OnClipboardText(await content.GetTextAsync());
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Another app is holding the clipboard; the next change will be read.
        }
    }
}
