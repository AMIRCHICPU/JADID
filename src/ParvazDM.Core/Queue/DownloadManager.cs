using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;
using ParvazDM.Core.Persistence;
using ParvazDM.Core.Utilities;

namespace ParvazDM.Core.Queue;

public sealed record AddDownloadRequest
{
    public required string Url { get; init; }
    public required string Directory { get; init; }
    public string? FileName { get; init; }
    public string? Referrer { get; init; }
    public bool UseCategoryFolder { get; init; } = true;
    public int Connections { get; init; } = 8;
    public DownloadPriority Priority { get; init; } = DownloadPriority.Normal;
    public HashKind HashKind { get; init; }
    public string? ExpectedHash { get; init; }
    public bool StartImmediately { get; init; } = true;
}

public sealed class DownloadItemEventArgs(DownloadItem item) : EventArgs
{
    public DownloadItem Item { get; } = item;
}

/// <summary>
/// Owns every download: the queue, concurrency limit, priorities, ordering and persistence.
/// Events fire on background threads; the UI must marshal to its dispatcher.
/// </summary>
public sealed class DownloadManager : IAsyncDisposable
{
    private sealed record Running(IDownloadRunner Job, CancellationTokenSource Cts, Task Task);

    private readonly DownloadRepository _repository;
    private readonly Lock _gate = new();
    private readonly List<DownloadItem> _items = [];
    private readonly Dictionary<Guid, Running> _running = [];
    private HttpClient _client;
    private int _maxConcurrent;
    private bool _disposed;

    public DownloadManager(DownloadRepository repository, HttpClient client, int maxConcurrent = 3, DownloadOptions? engineOptions = null)
    {
        _repository = repository;
        _client = client;
        _maxConcurrent = Math.Clamp(maxConcurrent, 1, 10);
        EngineOptions = engineOptions ?? new DownloadOptions();
    }

    public event EventHandler<DownloadItemEventArgs>? ItemAdded;
    public event EventHandler<DownloadItemEventArgs>? ItemRemoved;
    /// <summary>Status, name, priority, order or error changed.</summary>
    public event EventHandler<DownloadItemEventArgs>? ItemChanged;
    public event EventHandler<DownloadProgress>? ProgressChanged;

    public DownloadOptions EngineOptions { get; set; }

    /// <summary>Runs media (video/audio page) items. Media items stay queued with an error when this is not set.</summary>
    public IMediaRunnerFactory? MediaRunners { get; set; }

    public int MaxConcurrent
    {
        get { lock (_gate) return _maxConcurrent; }
        set
        {
            lock (_gate) _maxConcurrent = Math.Clamp(value, 1, 10);
            Pump();
        }
    }

    /// <summary>Snapshot in queue order.</summary>
    public IReadOnlyList<DownloadItem> Items
    {
        get { lock (_gate) return _items.OrderBy(i => i.QueueOrder).ToArray(); }
    }

    public int ActiveCount { get { lock (_gate) return _running.Count; } }

    public DownloadItem? Find(Guid id)
    {
        lock (_gate) return _items.FirstOrDefault(i => i.Id == id);
    }

    public bool IsRunning(Guid id)
    {
        lock (_gate) return _running.ContainsKey(id);
    }

    /// <summary>Running jobs keep their client; new jobs use the new one (after a proxy change).</summary>
    public void SetHttpClient(HttpClient client)
    {
        lock (_gate) _client = client;
    }

    /// <summary>Load saved downloads. Ones interrupted by closing the app or a reboot are queued again when <paramref name="resumeInterrupted"/> is true.</summary>
    public async Task LoadAsync(bool resumeInterrupted, CancellationToken ct = default)
    {
        var loaded = await _repository.LoadAllAsync(ct).ConfigureAwait(false);
        foreach (var item in loaded)
        {
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Retrying or DownloadStatus.Verifying)
            {
                item.Status = resumeInterrupted ? DownloadStatus.Queued : DownloadStatus.Paused;
                await _repository.SaveAsync(item, ct).ConfigureAwait(false);
            }
        }
        lock (_gate)
        {
            _items.Clear();
            _items.AddRange(loaded);
        }
        foreach (var item in loaded) ItemAdded?.Invoke(this, new DownloadItemEventArgs(item));
        Pump();
    }

    public async Task<DownloadItem> AddAsync(AddDownloadRequest request, CancellationToken ct = default)
    {
        if (!LinkParser.TryParse(request.Url, out var uri))
            throw new ArgumentException("Not a valid http or https link.", nameof(request));

        var item = new DownloadItem
        {
            Url = uri.AbsoluteUri,
            Directory = request.Directory,
            Referrer = request.Referrer,
            FileName = string.IsNullOrWhiteSpace(request.FileName) ? string.Empty : FileNameHelper.Sanitize(request.FileName),
            UseCategoryFolder = request.UseCategoryFolder,
            Connections = DownloadOptions.ClampConnections(request.Connections),
            Priority = request.Priority,
            HashKind = request.HashKind,
            ExpectedHash = string.IsNullOrWhiteSpace(request.ExpectedHash) ? null : HashVerifier.Normalize(request.ExpectedHash),
            Status = request.StartImmediately ? DownloadStatus.Queued : DownloadStatus.Paused,
        };
        if (item.HashKind == HashKind.None && item.ExpectedHash is not null) item.HashKind = HashVerifier.Detect(item.ExpectedHash);
        if (item.FileName.Length > 0) item.Category = Categorizer.FromFileName(item.FileName);

        lock (_gate)
        {
            item.QueueOrder = _items.Count == 0 ? 1 : _items.Max(i => i.QueueOrder) + 1;
            _items.Add(item);
        }
        await _repository.SaveAsync(item, ct).ConfigureAwait(false);
        ItemAdded?.Invoke(this, new DownloadItemEventArgs(item));
        Pump();
        return item;
    }

    /// <summary>Add a media item (video/audio page) prepared by the video dialog.</summary>
    public async Task<DownloadItem> AddMediaAsync(DownloadItem mediaItem, CancellationToken ct = default)
    {
        if (mediaItem.Kind != DownloadKind.Media) throw new ArgumentException("Not a media item.", nameof(mediaItem));
        lock (_gate)
        {
            mediaItem.QueueOrder = _items.Count == 0 ? 1 : _items.Max(i => i.QueueOrder) + 1;
            _items.Add(mediaItem);
        }
        await _repository.SaveAsync(mediaItem, ct).ConfigureAwait(false);
        ItemAdded?.Invoke(this, new DownloadItemEventArgs(mediaItem));
        Pump();
        return mediaItem;
    }

    /// <summary>Add every link found in <paramref name="text"/>. Returns the created items.</summary>
    public async Task<IReadOnlyList<DownloadItem>> AddManyAsync(string text, Func<Uri, AddDownloadRequest> template, CancellationToken ct = default)
    {
        var result = new List<DownloadItem>();
        foreach (var uri in LinkParser.Extract(text))
            result.Add(await AddAsync(template(uri), ct).ConfigureAwait(false));
        return result;
    }

    public async Task StartAsync(Guid id, CancellationToken ct = default)
    {
        var item = Find(id);
        if (item is null || IsRunning(id) || item.Status == DownloadStatus.Completed) return;
        item.Status = DownloadStatus.Queued;
        item.ErrorKind = DownloadErrorKind.None;
        item.ErrorMessage = null;
        await SaveAndNotifyAsync(item, ct).ConfigureAwait(false);
        Pump();
    }

    public async Task PauseAsync(Guid id, CancellationToken ct = default)
    {
        Running? running;
        DownloadItem? item;
        lock (_gate)
        {
            _running.TryGetValue(id, out running);
            item = _items.FirstOrDefault(i => i.Id == id);
        }
        if (running is not null)
        {
            await running.Cts.CancelAsync().ConfigureAwait(false);
            await running.Task.ConfigureAwait(false);
            return;
        }
        if (item is { Status: DownloadStatus.Queued })
        {
            item.Status = DownloadStatus.Paused;
            await SaveAndNotifyAsync(item, ct).ConfigureAwait(false);
        }
    }

    public async Task StartAllAsync(CancellationToken ct = default)
    {
        foreach (var item in Items.Where(i => i.Status is DownloadStatus.Paused or DownloadStatus.Error))
            await StartAsync(item.Id, ct).ConfigureAwait(false);
    }

    public async Task PauseAllAsync(CancellationToken ct = default)
    {
        foreach (var item in Items.Where(i => i.Status == DownloadStatus.Queued))
            await PauseAsync(item.Id, ct).ConfigureAwait(false);
        Running[] running;
        lock (_gate) running = _running.Values.ToArray();
        foreach (var r in running) await r.Cts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(running.Select(r => r.Task)).ConfigureAwait(false);
    }

    /// <summary>Discard progress and download again from zero.</summary>
    public async Task RestartAsync(Guid id, CancellationToken ct = default)
    {
        await PauseAsync(id, ct).ConfigureAwait(false);
        var item = Find(id);
        if (item is null) return;
        TryDelete(item.PartPath);
        // Media items keep only the name stem until yt-dlp picks the final extension.
        if (item.Kind == DownloadKind.Media && item.CompletedAt is not null) item.FileName = Path.GetFileNameWithoutExtension(item.FileName);
        item.ClearProgress();
        item.CompletedAt = null;
        item.ActualHash = null;
        item.Status = DownloadStatus.Queued;
        item.ErrorKind = DownloadErrorKind.None;
        item.ErrorMessage = null;
        await SaveAndNotifyAsync(item, ct).ConfigureAwait(false);
        Pump();
    }

    public async Task RemoveAsync(Guid id, bool deleteFile, CancellationToken ct = default)
    {
        await PauseAsync(id, ct).ConfigureAwait(false);
        DownloadItem? item;
        lock (_gate)
        {
            item = _items.FirstOrDefault(i => i.Id == id);
            if (item is not null) _items.Remove(item);
        }
        if (item is null) return;

        // An unfinished part file is useless once the entry is gone.
        TryDelete(item.PartPath);
        if (deleteFile && item.Status == DownloadStatus.Completed && item.FileName.Length > 0) TryDelete(item.FullPath);

        await _repository.DeleteAsync(id, ct).ConfigureAwait(false);
        ItemRemoved?.Invoke(this, new DownloadItemEventArgs(item));
    }

    /// <summary>Swap an expired link for a fresh one. Keeps every downloaded byte; the next start checks the size matches.</summary>
    public async Task ReplaceUrlAsync(Guid id, string newUrl, CancellationToken ct = default)
    {
        if (!LinkParser.TryParse(newUrl, out var uri))
            throw new ArgumentException("Not a valid http or https link.", nameof(newUrl));
        bool wasRunning = IsRunning(id);
        await PauseAsync(id, ct).ConfigureAwait(false);
        var item = Find(id);
        if (item is null) return;
        item.Url = uri.AbsoluteUri;
        item.UrlReplaced = item.HasProgress;
        item.ErrorKind = DownloadErrorKind.None;
        item.ErrorMessage = null;
        if (wasRunning) item.Status = DownloadStatus.Queued;
        await SaveAndNotifyAsync(item, ct).ConfigureAwait(false);
        Pump();
    }

    public async Task SetPriorityAsync(Guid id, DownloadPriority priority, CancellationToken ct = default)
    {
        var item = Find(id);
        if (item is null) return;
        item.Priority = priority;
        await SaveAndNotifyAsync(item, ct).ConfigureAwait(false);
        Pump();
    }

    /// <summary>Move an item to <paramref name="newIndex"/> in queue order and renumber.</summary>
    public async Task MoveAsync(Guid id, int newIndex, CancellationToken ct = default)
    {
        List<DownloadItem> changed = [];
        lock (_gate)
        {
            var ordered = _items.OrderBy(i => i.QueueOrder).ToList();
            var item = ordered.FirstOrDefault(i => i.Id == id);
            if (item is null) return;
            ordered.Remove(item);
            ordered.Insert(Math.Clamp(newIndex, 0, ordered.Count), item);
            for (int i = 0; i < ordered.Count; i++)
            {
                long order = i + 1;
                if (ordered[i].QueueOrder != order)
                {
                    ordered[i].QueueOrder = order;
                    changed.Add(ordered[i]);
                }
            }
        }
        foreach (var c in changed) await SaveAndNotifyAsync(c, ct).ConfigureAwait(false);
        Pump();
    }

    public Task MoveUpAsync(Guid id, CancellationToken ct = default) => MoveByAsync(id, -1, ct);
    public Task MoveDownAsync(Guid id, CancellationToken ct = default) => MoveByAsync(id, +1, ct);

    private Task MoveByAsync(Guid id, int delta, CancellationToken ct)
    {
        int index;
        lock (_gate) index = _items.OrderBy(i => i.QueueOrder).ToList().FindIndex(i => i.Id == id);
        return index < 0 ? Task.CompletedTask : MoveAsync(id, index + delta, ct);
    }

    // ───────────────────────────── scheduling ─────────────────────────────

    private void Pump()
    {
        List<Task<Task>> toStart = [];
        lock (_gate)
        {
            if (_disposed) return;
            int free = _maxConcurrent - _running.Count;
            if (free <= 0) return;
            foreach (var item in _items
                         .Where(i => i.Status == DownloadStatus.Queued && !_running.ContainsKey(i.Id))
                         .Where(i => i.Kind == DownloadKind.File || MediaRunners is not null)
                         .OrderByDescending(i => i.Priority)
                         .ThenBy(i => i.QueueOrder)
                         .Take(free))
            {
                IDownloadRunner job = item.Kind == DownloadKind.Media
                    ? MediaRunners!.Create(item, _repository)
                    : new DownloadJob(item, _client, EngineOptions, _repository, path => IsPathReservedByOther(item.Id, path));
                job.ProgressChanged += (_, p) => ProgressChanged?.Invoke(this, p);
                job.StatusChanged += (_, e) => ItemChanged?.Invoke(this, new DownloadItemEventArgs(e.Item));
                var cts = new CancellationTokenSource();
                // Created cold so the entry holds the real task before anything can await it.
                var cold = new Task<Task>(() => RunJobAsync(item, job, cts));
                _running[item.Id] = new Running(job, cts, cold.Unwrap());
                toStart.Add(cold);
            }
        }
        foreach (var cold in toStart) cold.Start(TaskScheduler.Default);
    }

    private async Task RunJobAsync(DownloadItem item, IDownloadRunner job, CancellationTokenSource cts)
    {
        try
        {
            await job.RunAsync(cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _running.Remove(item.Id);
            cts.Dispose();
            ItemChanged?.Invoke(this, new DownloadItemEventArgs(item));
            Pump();
        }
    }

    private bool IsPathReservedByOther(Guid self, string fullPath)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        lock (_gate)
            return _items.Any(i => i.Id != self && i.FileName.Length > 0 && string.Equals(i.FullPath, fullPath, cmp));
    }

    private async Task SaveAndNotifyAsync(DownloadItem item, CancellationToken ct)
    {
        await _repository.SaveAsync(item, ct).ConfigureAwait(false);
        ItemChanged?.Invoke(this, new DownloadItemEventArgs(item));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Pause everything so progress is flushed, then stop scheduling. Paused items resume on next launch when ResumeOnStartup is on.</summary>
    public async ValueTask DisposeAsync()
    {
        Running[] running;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            running = _running.Values.ToArray();
        }
        foreach (var r in running) await r.Cts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(running.Select(r => r.Task)).ConfigureAwait(false);

        // Record them as interrupted (not paused by the user) so LoadAsync can resume them after a restart.
        foreach (var r in running)
        {
            if (r.Job.Item.Status == DownloadStatus.Paused)
            {
                r.Job.Item.Status = DownloadStatus.Downloading;
                await _repository.SaveAsync(r.Job.Item).ConfigureAwait(false);
            }
        }
    }
}
