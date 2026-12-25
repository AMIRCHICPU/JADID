using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ParvazDM.App.Views;
using ParvazDM.Core.Utilities;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Services;
using ParvazDM.Presentation.ViewModels;
using Windows.Storage.Pickers;

namespace ParvazDM.App.Services;

public sealed class DialogService(Strings strings, Func<Window?> window) : IDialogService
{
    private bool _open;

    private XamlRoot? Root => window()?.Content?.XamlRoot;

    /// <summary>Dialogs live in a popup layer, so direction, font and theme are copied from the window content.</summary>
    private void Prepare(ContentDialog dialog)
    {
        dialog.XamlRoot = Root;
        dialog.FlowDirection = strings.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        dialog.FontFamily = new FontFamily(strings.FontFamilyName);
        if (window()?.Content is FrameworkElement fe) dialog.RequestedTheme = fe.ActualTheme;
        dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
    }

    private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        // WinUI allows one open ContentDialog at a time.
        if (_open || Root is null) return ContentDialogResult.None;
        _open = true;
        try
        {
            Prepare(dialog);
            return await dialog.ShowAsync();
        }
        finally
        {
            _open = false;
        }
    }

    public async Task<bool> ShowAddDownloadAsync(AddDownloadViewModel viewModel) =>
        await ShowAsync(new AddDownloadDialog(viewModel)) == ContentDialogResult.Primary;

    public async Task<bool> ShowVideoAsync(VideoViewModel viewModel) =>
        await ShowAsync(new VideoDialog(viewModel)) == ContentDialogResult.Primary;

    public async Task<string?> ShowReplaceLinkAsync(string currentUrl)
    {
        var box = new TextBox
        {
            Header = strings.ReplaceLabel,
            PlaceholderText = "https://",
            FlowDirection = FlowDirection.LeftToRight,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
        };
        var current = new TextBlock
        {
            Text = currentUrl,
            Style = (Style)Application.Current.Resources["PdmLtrTextStyle"],
            Opacity = 0.8,
            MaxLines = 3,
        };
        var dialog = new ContentDialog
        {
            Title = strings.ReplaceTitle,
            PrimaryButtonText = strings.ReplaceButton,
            CloseButtonText = strings.Cancel,
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            Content = new StackPanel
            {
                Spacing = 12,
                MinWidth = 420,
                Children =
                {
                    new TextBlock { Text = strings.ReplaceBody, TextWrapping = TextWrapping.Wrap },
                    current,
                    box,
                },
            },
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = LinkParser.TryParse(box.Text, out _);
        return await ShowAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    public async Task<bool?> ConfirmRemoveAsync(int count)
    {
        var deleteFiles = new CheckBox { Content = strings.RemoveDeleteFile };
        var dialog = new ContentDialog
        {
            Title = strings.RemoveTitle,
            PrimaryButtonText = strings.RemoveButton,
            CloseButtonText = strings.Cancel,
            DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = strings.Format(nameof(Strings.RemoveBody), count), TextWrapping = TextWrapping.Wrap },
                    deleteFiles,
                },
            },
        };
        return await ShowAsync(dialog) == ContentDialogResult.Primary ? deleteFiles.IsChecked == true : null;
    }

    public async Task<string?> PickFolderAsync(string? startFolder)
    {
        var w = window();
        if (w is null) return null;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(w));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            CloseButtonText = strings.Close,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
        };
        await ShowAsync(dialog);
    }
}
