using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Queue;
using ParvazDM.Core.Utilities;
using ParvazDM.Presentation.Localization;
using ParvazDM.Presentation.Services;

namespace ParvazDM.Presentation.ViewModels;

public sealed partial class AddDownloadViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;

    public AddDownloadViewModel(Strings strings, IDialogService dialogs, string folder, int connections, bool categoryFolders, string initialText = "")
    {
        Strings = strings;
        _dialogs = dialogs;
        Folder = folder;
        Connections = DownloadOptions.ClampConnections(connections);
        UseCategoryFolders = categoryFolders;
        Text = initialText;
    }

    public Strings Strings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Links), nameof(LinksSummary), nameof(IsSingleLink), nameof(CanAdd))]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanAdd))] public partial string Folder { get; set; }
    [ObservableProperty] public partial string FileName { get; set; } = string.Empty;
    [ObservableProperty] public partial double Connections { get; set; }
    /// <summary>0 = High, 1 = Normal, 2 = Low (order of the combo box).</summary>
    [ObservableProperty] public partial int PriorityIndex { get; set; } = 1;
    [ObservableProperty] public partial bool UseCategoryFolders { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HashError), nameof(HasHashError), nameof(CanAdd))]
    public partial string ExpectedHash { get; set; } = string.Empty;

    [ObservableProperty] public partial bool StartNow { get; set; } = true;

    public IReadOnlyList<Uri> Links => LinkParser.Extract(Text);
    public bool IsSingleLink => Links.Count == 1;

    public string LinksSummary => Links.Count == 0
        ? (string.IsNullOrWhiteSpace(Text) ? string.Empty : Strings.AddNoLinks)
        : Strings.Format(nameof(Strings.AddLinksFound), Links.Count);

    public bool HasHashError => !string.IsNullOrWhiteSpace(ExpectedHash) && HashVerifier.Detect(ExpectedHash) == HashKind.None;
    public string HashError => HasHashError ? Strings.AddHashInvalid : string.Empty;

    public bool CanAdd => Links.Count > 0 && !string.IsNullOrWhiteSpace(Folder) && !HasHashError;

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var picked = await _dialogs.PickFolderAsync(Folder);
        if (picked is not null) Folder = picked;
    }

    public IReadOnlyList<AddDownloadRequest> BuildRequests()
    {
        var links = Links;
        var priority = PriorityIndex switch { 0 => DownloadPriority.High, 2 => DownloadPriority.Low, _ => DownloadPriority.Normal };
        string? hash = string.IsNullOrWhiteSpace(ExpectedHash) ? null : HashVerifier.Normalize(ExpectedHash);
        return links.Select(uri => new AddDownloadRequest
        {
            Url = uri.AbsoluteUri,
            Directory = Folder,
            FileName = links.Count == 1 && !string.IsNullOrWhiteSpace(FileName) ? FileName.Trim() : null,
            UseCategoryFolder = UseCategoryFolders,
            Connections = (int)Math.Round(Connections),
            Priority = priority,
            HashKind = hash is null ? HashKind.None : HashVerifier.Detect(hash),
            // A checksum belongs to one file; with several links it would fail every other one.
            ExpectedHash = links.Count == 1 ? hash : null,
            StartImmediately = StartNow,
        }).ToList();
    }
}
