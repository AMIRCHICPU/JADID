using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Queue;
using ParvazDM.Core.Utilities;
using ParvazDM.Presentation.Localization;

namespace ParvazDM.Presentation.ViewModels;

public enum Section
{
    All, Active, Completed, Unfinished, Video, Music, Documents, Programs, Compressed, Other,
}

public enum SortField
{
    Queue, Name, Size, Date, Progress,
}

/// <summary>Sidebar entry with a live count.</summary>
public sealed partial class SectionItem(Section section, string glyph, Func<string> label) : ObservableObject
{
    public Section Section { get; } = section;
    public string Glyph { get; } = glyph;
    public string Label => label();
    [ObservableProperty] public partial string CountText { get; set; } = string.Empty;
    public void RefreshLabel() => OnPropertyChanged(nameof(Label));
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppHost _host;
    private readonly Dictionary<Guid, DownloadItemViewModel> _all = [];
    private readonly HashSet<Guid> _visible = [];
    private readonly ConcurrentDictionary<Guid, DownloadProgress> _pendingProgress = new();
    private readonly ConcurrentDictionary<Guid, byte> _pendingChanges = new();
    private readonly Dictionary<Guid, DownloadStatus> _lastStatus = [];
    private IDisposable? _timer;
    private bool _countsDirty = true;

    public MainViewModel(AppHost host)
    {
        _host = host;
        Strings = host.Strings;
        Settings = new SettingsViewModel(host);

        Sections =
        [
            new(Section.All, "\uE896", () => Strings.NavAll),
            new(Section.Active, "\uE768", () => Strings.NavActive),
            new(Section.Completed, "\uE73E", () => Strings.NavCompleted),
            new(Section.Unfinished, "\uE916", () => Strings.NavUnfinished),
        ];
        CategorySections =
        [
            new(Section.Video, "\uE714", () => Strings.CategoryVideo),
            new(Section.Music, "\uE8D6", () => Strings.CategoryMusic),
            new(Section.Documents, "\uE8A5", () => Strings.CategoryDocuments),
            new(Section.Programs, "\uE74C", () => Strings.CategoryPrograms),
            new(Section.Compressed, "\uF012", () => Strings.CategoryCompressed),
            new(Section.Other, "\uE7C3", () => Strings.CategoryOther),
        ];

        Strings.LanguageChanged += (_, _) => OnLanguageChanged();

        var m = host.Manager;
        m.ItemAdded += (_, e) => host.Platform.Dispatcher.Post(() => AddItem(e.Item));
        m.ItemRemoved += (_, e) => host.Platform.Dispatcher.Post(() => RemoveItem(e.Item.Id));
        m.ItemChanged += (_, e) => _pendingChanges[e.Item.Id] = 0;
        m.ProgressChanged += (_, p) => _pendingProgress[p.Id] = p;
    }

    public Strings Strings { get; }
    public SettingsViewModel Settings { get; }
    public IReadOnlyList<SectionItem> Sections { get; }
    public IReadOnlyList<SectionItem> CategorySections { get; }

    /// <summary>Rows currently shown: filtered by section and search, sorted.</summary>
    public ObservableCollection<DownloadItemViewModel> Items { get; } = [];

    [ObservableProperty] public partial Section SelectedSection { get; set; } = Section.All;
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial SortField Sort { get; set; } = SortField.Queue;
    [ObservableProperty] public partial bool SortDescending { get; set; }
    [ObservableProperty] public partial bool IsSettingsOpen { get; set; }
    [ObservableProperty] public partial bool IsDetailsOpen { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial DownloadItemViewModel? SelectedItem { get; set; }

    /// <summary>Multi-selection set by the list view.</summary>
    public IReadOnlyList<DownloadItemViewModel> SelectedItems { get; set; } = [];

    public bool HasSelection => SelectedItem is not null;

    [ObservableProperty] public partial bool IsLoading { get; private set; } = true;
    [ObservableProperty] public partial bool HasLoadError { get; private set; }
    [ObservableProperty] public partial string LoadErrorText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial bool IsFilteredEmpty { get; private set; }
    [ObservableProperty] public partial int ActiveCount { get; private set; }

    [ObservableProperty] public partial bool IsClipboardBarOpen { get; set; }
    [ObservableProperty] public partial string ClipboardText { get; private set; } = string.Empty;
    private IReadOnlyList<Uri> _clipboardLinks = [];
    private string _lastClipboard = string.Empty;

    // ───────────────────────────── lifecycle ─────────────────────────────

    public async Task InitializeAsync()
    {
        IsLoading = true;
        HasLoadError = false;
        _timer ??= _host.Platform.Dispatcher.StartTimer(TimeSpan.FromMilliseconds(250), Flush);

        if (_host.StartupError is not null) await _host.OpenAsync();
        if (_host.StartupError is { } err)
        {
            ShowLoadError(err.Message);
            return;
        }

        try
        {
            await _host.Manager.LoadAsync(_host.Settings.ResumeOnStartup);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or FormatException)
        {
            ShowLoadError(ex.Message);
            return;
        }
        // ItemAdded events were posted to the dispatcher; rebuild once they are applied.
        _host.Platform.Dispatcher.Post(() =>
        {
            Rebuild();
            IsLoading = false;
        });
    }

    private void ShowLoadError(string message)
    {
        IsLoading = false;
        HasLoadError = true;
        LoadErrorText = Strings.Format(nameof(Strings.LoadErrorBody), message);
    }

    [RelayCommand]
    private Task RetryLoadAsync() => InitializeAsync();

    public void Dispose() => _timer?.Dispose();

    // ───────────────────────────── list maintenance ─────────────────────────────

    private void AddItem(DownloadItem item)
    {
        if (_all.ContainsKey(item.Id)) return;
        var vm = new DownloadItemViewModel(item, Strings);
        _all[item.Id] = vm;
        _lastStatus[item.Id] = item.Status;
        UpdateMembership(vm);
        _countsDirty = true;
        UpdateEmptyState();
    }

    private void RemoveItem(Guid id)
    {
        if (!_all.Remove(id, out var vm)) return;
        _lastStatus.Remove(id);
        if (_visible.Remove(id)) Items.Remove(vm);
        if (ReferenceEquals(SelectedItem, vm)) SelectedItem = null;
        _countsDirty = true;
        UpdateEmptyState();
    }

    /// <summary>Applies queued progress and state changes on the UI thread, a few times per second at most.</summary>
    private void Flush()
    {
        foreach (var id in _pendingChanges.Keys)
        {
            _pendingChanges.TryRemove(id, out _);
            if (!_all.TryGetValue(id, out var vm)) continue;
            vm.Refresh();
            OnStatusMaybeChanged(vm);
            UpdateMembership(vm);
            _countsDirty = true;
        }

        foreach (var id in _pendingProgress.Keys)
        {
            if (_pendingProgress.TryRemove(id, out var p) && _all.TryGetValue(id, out var vm)) vm.ApplyProgress(p);
        }

        if (_countsDirty)
        {
            _countsDirty = false;
            UpdateCounts();
            UpdateEmptyState();
        }
    }

    private void OnStatusMaybeChanged(DownloadItemViewModel vm)
    {
        var item = vm.Item;
        _lastStatus.TryGetValue(item.Id, out var before);
        _lastStatus[item.Id] = item.Status;
        if (before == item.Status || !_host.Settings.ShowNotifications) return;
        if (item.Status == DownloadStatus.Completed) _host.Platform.Notifications.DownloadCompleted(item);
        else if (item.Status == DownloadStatus.Error) _host.Platform.Notifications.DownloadFailed(item, DownloadItemViewModel.ErrorText(item, Strings));
    }

    private bool Matches(DownloadItemViewModel vm)
    {
        bool sectionOk = SelectedSection switch
        {
            Section.All => true,
            Section.Active => vm.IsActive || vm.Status == DownloadStatus.Queued,
            Section.Completed => vm.IsCompleted,
            Section.Unfinished => !vm.IsCompleted,
            Section.Video => vm.Category == FileCategory.Video,
            Section.Music => vm.Category == FileCategory.Music,
            Section.Documents => vm.Category == FileCategory.Documents,
            Section.Programs => vm.Category == FileCategory.Programs,
            Section.Compressed => vm.Category == FileCategory.Compressed,
            Section.Other => vm.Category == FileCategory.Other,
            _ => true,
        };
        if (!sectionOk) return false;
        string q = SearchText.Trim();
        return q.Length == 0
               || vm.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
               || vm.Url.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private int Compare(DownloadItemViewModel a, DownloadItemViewModel b)
    {
        int c = Sort switch
        {
            SortField.Name => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase),
            SortField.Size => a.TotalBytes.CompareTo(b.TotalBytes),
            SortField.Date => a.CreatedAt.CompareTo(b.CreatedAt),
            SortField.Progress => a.Fraction.CompareTo(b.Fraction),
            _ => a.QueueOrder.CompareTo(b.QueueOrder),
        };
        if (c == 0) c = a.QueueOrder.CompareTo(b.QueueOrder);
        return SortDescending ? -c : c;
    }

    /// <summary>Insert or remove one row without rebuilding the whole list (keeps scroll position and selection).</summary>
    private void UpdateMembership(DownloadItemViewModel vm)
    {
        bool should = Matches(vm);
        bool shown = _visible.Contains(vm.Id);
        if (should && !shown)
        {
            int lo = 0, hi = Items.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Compare(Items[mid], vm) <= 0) lo = mid + 1; else hi = mid;
            }
            Items.Insert(lo, vm);
            _visible.Add(vm.Id);
        }
        else if (!should && shown)
        {
            Items.Remove(vm);
            _visible.Remove(vm.Id);
        }
    }

    private void Rebuild()
    {
        var selected = SelectedItem;
        var rows = _all.Values.Where(Matches).ToList();
        rows.Sort(Compare);
        Items.Clear();
        _visible.Clear();
        foreach (var r in rows)
        {
            Items.Add(r);
            _visible.Add(r.Id);
        }
        SelectedItem = selected is not null && _visible.Contains(selected.Id) ? selected : null;
        UpdateCounts();
        UpdateEmptyState();
    }

    private void UpdateCounts()
    {
        int Count(Func<DownloadItemViewModel, bool> f) => _all.Values.Count(f);
        var counts = new Dictionary<Section, int>
        {
            [Section.All] = _all.Count,
            [Section.Active] = Count(v => v.IsActive || v.Status == DownloadStatus.Queued),
            [Section.Completed] = Count(v => v.IsCompleted),
            [Section.Unfinished] = Count(v => !v.IsCompleted),
            [Section.Video] = Count(v => v.Category == FileCategory.Video),
            [Section.Music] = Count(v => v.Category == FileCategory.Music),
            [Section.Documents] = Count(v => v.Category == FileCategory.Documents),
            [Section.Programs] = Count(v => v.Category == FileCategory.Programs),
            [Section.Compressed] = Count(v => v.Category == FileCategory.Compressed),
            [Section.Other] = Count(v => v.Category == FileCategory.Other),
        };
        foreach (var s in Sections.Concat(CategorySections))
            s.CountText = counts[s.Section] == 0 ? string.Empty : Formatter.Number(counts[s.Section], Strings);
        ActiveCount = _all.Values.Count(v => v.IsActive);
    }

    private void UpdateEmptyState()
    {
        if (IsLoading || HasLoadError)
        {
            IsEmpty = IsFilteredEmpty = false;
            return;
        }
        IsEmpty = _all.Count == 0;
        IsFilteredEmpty = !IsEmpty && Items.Count == 0;
    }

    partial void OnSelectedSectionChanged(Section value)
    {
        IsSettingsOpen = false;
        Rebuild();
    }

    partial void OnSearchTextChanged(string value) => Rebuild();
    partial void OnSortChanged(SortField value) => Rebuild();
    partial void OnSortDescendingChanged(bool value) => Rebuild();

    partial void OnIsLoadingChanged(bool value) => UpdateEmptyState();

    private void OnLanguageChanged()
    {
        foreach (var vm in _all.Values) vm.Refresh();
        foreach (var s in Sections.Concat(CategorySections)) s.RefreshLabel();
        UpdateCounts();
        if (IsClipboardBarOpen) ClipboardText = ClipboardMessage(_clipboardLinks);
        if (HasLoadError && _host.StartupError is { } err) LoadErrorText = Strings.Format(nameof(Strings.LoadErrorBody), err.Message);
    }

    // ───────────────────────────── commands ─────────────────────────────

    private IReadOnlyList<DownloadItemViewModel> Targets()
    {
        if (SelectedItems.Count > 0) return SelectedItems;
        return SelectedItem is null ? [] : [SelectedItem];
    }

    [RelayCommand]
    private async Task AddDownloadAsync() => await ShowAddDialogAsync(string.Empty);

    public async Task ShowAddDialogAsync(string initialText)
    {
        var s = _host.Settings;
        var vm = new AddDownloadViewModel(Strings, _host.Platform.Dialogs, s.DownloadFolder, s.ConnectionsPerDownload, s.UseCategoryFolders, initialText);
        if (!await _host.Platform.Dialogs.ShowAddDownloadAsync(vm)) return;
        foreach (var request in vm.BuildRequests())
            await _host.Manager.AddAsync(request);
    }

    [RelayCommand]
    private async Task AddVideoAsync() => await ShowVideoDialogAsync(string.Empty);

    public async Task ShowVideoDialogAsync(string url)
    {
        var s = _host.Settings;
        var vm = new VideoViewModel(Strings, _host.YtDlp, s.DownloadFolder, s.UseCategoryFolders, url);
        if (!await _host.Platform.Dialogs.ShowVideoAsync(vm)) return;
        foreach (var item in vm.CreateItems())
            await _host.Manager.AddMediaAsync(item);
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        foreach (var t in Targets()) await _host.Manager.StartAsync(t.Id);
    }

    [RelayCommand]
    private async Task PauseAsync()
    {
        await Task.WhenAll(Targets().Select(t => _host.Manager.PauseAsync(t.Id)));
    }

    [RelayCommand]
    private async Task RestartAsync()
    {
        foreach (var t in Targets()) await _host.Manager.RestartAsync(t.Id);
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        var targets = Targets().ToList();
        if (targets.Count == 0) return;
        bool? deleteFiles = await _host.Platform.Dialogs.ConfirmRemoveAsync(targets.Count);
        if (deleteFiles is null) return;
        foreach (var t in targets) await _host.Manager.RemoveAsync(t.Id, deleteFiles.Value);
    }

    [RelayCommand]
    private async Task MoveUpAsync()
    {
        if (SelectedItem is { } t) await _host.Manager.MoveUpAsync(t.Id);
        Rebuild();
    }

    [RelayCommand]
    private async Task MoveDownAsync()
    {
        if (SelectedItem is { } t) await _host.Manager.MoveDownAsync(t.Id);
        Rebuild();
    }

    [RelayCommand]
    private async Task SetPriorityAsync(string priority)
    {
        var p = Enum.Parse<DownloadPriority>(priority);
        foreach (var t in Targets()) await _host.Manager.SetPriorityAsync(t.Id, p);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (SelectedItem is { IsCompleted: true } t && File.Exists(t.Item.FullPath)) _host.Platform.Shell.OpenFile(t.Item.FullPath);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (SelectedItem is not { } t) return;
        string path = t.IsCompleted && File.Exists(t.Item.FullPath) ? t.Item.FullPath : t.Item.Directory;
        _host.Platform.Shell.ShowInFolder(path);
    }

    [RelayCommand]
    private void CopyLink()
    {
        if (SelectedItem is { } t) _host.Platform.Shell.CopyText(t.Url);
    }

    [RelayCommand]
    private async Task ReplaceLinkAsync()
    {
        if (SelectedItem is not { } t || t.IsMedia) return;
        string? url = await _host.Platform.Dialogs.ShowReplaceLinkAsync(t.Url);
        if (url is null) return;
        await _host.Manager.ReplaceUrlAsync(t.Id, url);
        await _host.Manager.StartAsync(t.Id);
    }

    [RelayCommand]
    private Task ResumeAllAsync() => _host.Manager.StartAllAsync();

    [RelayCommand]
    private Task PauseAllAsync() => _host.Manager.PauseAllAsync();

    [RelayCommand]
    private void ToggleDetails() => IsDetailsOpen = !IsDetailsOpen;

    [RelayCommand]
    private void OpenSettings()
    {
        Settings.RefreshToolStatus();
        IsSettingsOpen = true;
    }

    // ───────────────────────────── clipboard and drag & drop ─────────────────────────────

    /// <summary>Called by the view when the clipboard changes (only while the user enabled detection).</summary>
    public void OnClipboardText(string text)
    {
        if (!_host.Settings.WatchClipboard || text == _lastClipboard) return;
        _lastClipboard = text;
        var known = _all.Values.Select(v => v.Url).ToHashSet(StringComparer.Ordinal);
        var links = LinkParser.Extract(text).Where(u => !known.Contains(u.AbsoluteUri)).ToList();
        if (links.Count == 0) return;
        _clipboardLinks = links;
        ClipboardText = ClipboardMessage(links);
        IsClipboardBarOpen = true;
    }

    private string ClipboardMessage(IReadOnlyList<Uri> links) => links.Count == 1
        ? Strings.Format(nameof(Strings.ClipboardDetected), links[0].Host)
        : Strings.Format(nameof(Strings.ClipboardDetectedMany), links.Count);

    [RelayCommand]
    private async Task AddFromClipboardAsync()
    {
        IsClipboardBarOpen = false;
        await ShowAddDialogAsync(string.Join(Environment.NewLine, _clipboardLinks.Select(u => u.AbsoluteUri)));
    }

    [RelayCommand]
    private void DismissClipboard() => IsClipboardBarOpen = false;

    /// <summary>Text or URLs dropped on the window.</summary>
    public Task OnDroppedTextAsync(string text) =>
        LinkParser.Extract(text).Count == 0 ? Task.CompletedTask : ShowAddDialogAsync(text);
}
