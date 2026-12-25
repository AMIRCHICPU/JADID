using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ParvazDM.Presentation.ViewModels;
using Windows.Storage.Pickers;

namespace ParvazDM.App.Views;

public sealed partial class VideoDialog : ContentDialog
{
    public VideoDialog(VideoViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Opened += (_, _) =>
        {
            UrlBox.Focus(FocusState.Programmatic);
            if (ViewModel.FetchCommand.CanExecute(null)) ViewModel.FetchCommand.Execute(null);
        };
        Closing += (_, _) => ViewModel.FetchCommand.Cancel();
    }

    public VideoViewModel ViewModel { get; }

    private void OnUrlKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && ViewModel.FetchCommand.CanExecute(null))
        {
            e.Handled = true;
            ViewModel.FetchCommand.Execute(null);
        }
    }

    private void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        bool nothing = ViewModel.IsPlaylist && !ViewModel.Entries.Any(e => e.IsSelected);
        SelectionError.Visibility = nothing ? Visibility.Visible : Visibility.Collapsed;
        if (nothing) args.Cancel = true;
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        // The folder picker cannot open while this dialog is shown through the shared dialog service, so pick here.
        if (App.Current.Window is not { } window) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) ViewModel.Folder = folder.Path;
    }
}
