using Microsoft.UI.Xaml.Controls;
using ParvazDM.Presentation.ViewModels;

namespace ParvazDM.App.Views;

public sealed partial class AddDownloadDialog : ContentDialog
{
    public AddDownloadDialog(AddDownloadViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Opened += (_, _) => LinksBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    public AddDownloadViewModel ViewModel { get; }
}
