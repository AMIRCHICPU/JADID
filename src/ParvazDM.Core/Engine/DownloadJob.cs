using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;
using ParvazDM.Core.Models;
using ParvazDM.Core.Utilities;

namespace ParvazDM.Core.Engine;

/// <summary>
/// Runs one download from its current state to Completed, Paused (cancellation) or Error.
/// Create a new job for every start; all durable state lives in the <see cref="DownloadItem"/>.
/// </summary>
public sealed class DownloadJob : IDownloadRunner
{
    private readonly DownloadItem _item;
    private readonly HttpClient _client;
    private readonly DownloadOptions _options;
    private readonly IDownloadStore? _store;
    private readonly Func<string, bool>? _isPathReserved;
    private readonly SpeedMeter _speed = new();
    private readonly Lock _scheduleGate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private SafeFileHandle? _handle;
    private int _activeConnections;
    private int _retryingWorkers;
    private long _lastProgressTicks;
    private volatile bool _unboundedDone;

    public DownloadJob(DownloadItem item, HttpClient client, DownloadOptions? options = null, IDownloadStore? store = null,
        Func<string, bool>? isPathReserved = null)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? new DownloadOptions();
        _store = store;
        _isPathReserved = isPathReserved;
    }

    public DownloadItem Item => _item;

    /// <summary>Raised at most every <see cref="DownloadOptions.ProgressInterval"/>, on a thread-pool thread.</summary>
    public event EventHandler<DownloadProgress>? ProgressChanged;

    public event EventHandler<DownloadStatusChangedEventArgs>? StatusChanged;

    /// <summary>Highest segment count reached in this run (diagnostics and tests of dynamic splitting).</summary>
    public int PeakSegmentCount { get; private set; }

    /// <summary>Run to the end. Cancelling <paramref name="ct"/> pauses: progress is flushed and the item is left Paused.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        _item.ErrorKind = DownloadErrorKind.None;
        _item.ErrorMessage = null;
        _item.HttpStatusCode = null;
        _speed.Reset();

        try
        {
            SetStatus(DownloadStatus.Connecting);

            if (!LinkParser.TryParse(_item.Url, out var uri))
                throw new DownloadException(DownloadErrorKind.InvalidUrl, "The link is not a valid http or https address.");

            var info = await ProbeWithRetryAsync(uri, ct).ConfigureAwait(false);
            PrepareItem(info);

            System.IO.Directory.CreateDirectory(_item.Directory);
            if (_options.CheckDiskSpace && _item.TotalBytes > 0)
                DiskSpace.EnsureAvailable(_item.Directory, _item.TotalBytes - _item.ComputeCommittedBytes());

            OpenPartFile();
            await SaveAsync(flush: false).ConfigureAwait(false);

            SetStatus(DownloadStatus.Downloading);
            await TransferAsync(uri, ct).ConfigureAwait(false);

            await SaveAsync(flush: true).ConfigureAwait(false);
            ClosePartFile();
            await FinalizeAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await StopAsync(DownloadStatus.Paused).ConfigureAwait(false);
            return;
        }
        catch (DownloadException ex)
        {
            await FailAsync(ex.Kind, ex.Message, ex.HttpStatus).ConfigureAwait(false);
            return;
        }
        catch (InsufficientDiskSpaceException ex)
        {
            await FailAsync(DownloadErrorKind.InsufficientDiskSpace, ex.Message, null).ConfigureAwait(false);
            return;
        }
        catch (TransientDownloadException ex)
        {
            await FailAsync(DownloadErrorKind.Network, ex.Message, ex.HttpStatus).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await FailAsync(DownloadErrorKind.Io, ex.Message, null).ConfigureAwait(false);
            return;
        }
        catch (HttpRequestException ex)
        {
            await FailAsync(DownloadErrorKind.Network, ex.Message, ex.StatusCode is null ? null : (int)ex.StatusCode).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            await FailAsync(DownloadErrorKind.Unknown, ex.Message, null).ConfigureAwait(false);
            return;
        }
        finally
        {
            ClosePartFile();
        }

        RaiseProgress(force: true);
    }

    // ───────────────────────────── preparation ─────────────────────────────

    private async Task<RemoteFileInfo> ProbeWithRetryAsync(Uri uri, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var info = await RemoteProbe.ProbeAsync(_client, uri, _item.Referrer, _options.ReadTimeout, ct).ConfigureAwait(false);
                SetStatus(DownloadStatus.Connecting);
                return info;
            }
            catch (TransientDownloadException) when (_options.MaxRetries == 0 || attempt <= _options.MaxRetries)
            {
                SetStatus(DownloadStatus.Retrying);
                await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private void PrepareItem(RemoteFileInfo info)
    {
        bool canResume = _item.IsResolved && _item.SegmentCount > 0 && File.Exists(_item.PartPath);

        if (canResume && !_item.SupportsRange)
        {
            // Previous run had no range support: the only option is to start over.
            canResume = false;
        }

        if (canResume)
        {
            if (!info.AcceptsRanges)
                throw new DownloadException(DownloadErrorKind.ResumeNotSupported,
                    "The server no longer accepts resuming this file. Restart the download to fetch it again.");

            if (info.Length != _item.TotalBytes)
                throw _item.UrlReplaced
                    ? new DownloadException(DownloadErrorKind.LinkMismatch,
                        $"The new link points to a different file ({info.Length} bytes, expected {_item.TotalBytes}).")
                    : new DownloadException(DownloadErrorKind.RemoteFileChanged, "The file on the server has changed size since the download started.");

            if (!_item.UrlReplaced)
            {
                if (_item.ETag is not null && info.ETag is not null && !string.Equals(_item.ETag, info.ETag, StringComparison.Ordinal))
                    throw new DownloadException(DownloadErrorKind.RemoteFileChanged, "The file on the server has changed (ETag differs).");
                if (_item.LastModified is not null && info.LastModified is not null &&
                    !string.Equals(_item.LastModified, info.LastModified, StringComparison.Ordinal))
                    throw new DownloadException(DownloadErrorKind.RemoteFileChanged, "The file on the server has changed (Last-Modified differs).");
            }

            _item.ETag = info.ETag;
            _item.LastModified = info.LastModified;
            _item.UrlReplaced = false;
            return;
        }

        // Fresh start (or restart).
        if (!_item.IsResolved)
        {
            string name = _item.FileName;
            if (string.IsNullOrWhiteSpace(name)) name = info.SuggestedFileName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name)) name = FileNameHelper.FromUrl(info.FinalUri);
            if (string.IsNullOrWhiteSpace(name) && LinkParser.TryParse(_item.Url, out var original)) name = FileNameHelper.FromUrl(original);
            name = FileNameHelper.Sanitize(name);

            _item.Category = Categorizer.FromFileName(name);
            if (_item.UseCategoryFolder)
                _item.Directory = Path.Combine(_item.Directory, Categorizer.FolderName(_item.Category));

            _item.FileName = FileNameHelper.MakeUnique(_item.Directory, name, _isPathReserved);
            _item.IsResolved = true;
        }
        else if (File.Exists(_item.FullPath))
        {
            _item.FileName = FileNameHelper.MakeUnique(_item.Directory, _item.FileName, _isPathReserved);
        }

        TryDelete(_item.PartPath);
        _item.ClearProgress();
        _item.TotalBytes = info.Length;
        _item.SupportsRange = info.AcceptsRanges;
        _item.ETag = info.ETag;
        _item.LastModified = info.LastModified;
        _item.UrlReplaced = false;
        _item.Notice = !info.AcceptsRanges && info.Length != 0 ? DownloadNotice.NoRangeSupport
                     : info.Length < 0 ? DownloadNotice.UnknownSize
                     : DownloadNotice.None;

        int connections = info.AcceptsRanges ? DownloadOptions.ClampConnections(_item.Connections) : 1;
        _item.SetSegments(SegmentPlanner.CreateInitial(info.Length, connections, _options.MinSegmentBytes));
    }

    private void OpenPartFile()
    {
        _handle = File.OpenHandle(_item.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
        if (_item.TotalBytes >= 0 && RandomAccess.GetLength(_handle) != _item.TotalBytes)
            RandomAccess.SetLength(_handle, _item.TotalBytes);
        else if (_item.TotalBytes < 0)
            RandomAccess.SetLength(_handle, 0);
    }

    private void ClosePartFile()
    {
        var h = Interlocked.Exchange(ref _handle, null);
        h?.Dispose();
    }

    // ───────────────────────────── transfer ─────────────────────────────

    private async Task TransferAsync(Uri uri, CancellationToken ct)
    {
        int workers = _item.SupportsRange ? DownloadOptions.ClampConnections(_item.Connections) : 1;
        foreach (var s in _item.GetSegments()) s.IsActive = false;
        PeakSegmentCount = _item.SegmentCount;

        using var transferCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? fatal = null;

        async Task Worker()
        {
            try
            {
                while (TryAcquireSegment(out var seg))
                {
                    try
                    {
                        Interlocked.Increment(ref _activeConnections);
                        await RunSegmentAsync(seg, uri, transferCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _activeConnections);
                        lock (_scheduleGate) seg.IsActive = false;
                    }
                }
            }
            catch (OperationCanceledException) when (transferCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref fatal, ex, null);
                transferCts.Cancel();
            }
        }

        using var tickerCts = CancellationTokenSource.CreateLinkedTokenSource(transferCts.Token);
        var ticker = TickAsync(tickerCts.Token);

        var tasks = new Task[workers];
        for (int i = 0; i < workers; i++) tasks[i] = Task.Run(Worker, CancellationToken.None);
        await Task.WhenAll(tasks).ConfigureAwait(false);

        tickerCts.Cancel();
        try { await ticker.ConfigureAwait(false); } catch (OperationCanceledException) { }

        if (fatal is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fatal);
        ct.ThrowIfCancellationRequested();

        var incomplete = _item.GetSegments().FirstOrDefault(s => !s.IsComplete && !s.IsUnbounded);
        if (incomplete is not null)
            throw new DownloadException(DownloadErrorKind.Unknown, $"Segment {incomplete.Index} did not finish.");
    }

    /// <summary>Hand out the next unfinished segment, or split the busiest one so an idle connection can help.</summary>
    private bool TryAcquireSegment(out Segment segment)
    {
        lock (_scheduleGate)
        {
            foreach (var s in _item.GetSegments())
            {
                if (s.IsActive) continue;
                bool needsWork = s.IsUnbounded ? !_unboundedDone : !s.IsComplete;
                if (!needsWork) continue;
                s.IsActive = true;
                segment = s;
                return true;
            }

            if (_item.SupportsRange)
            {
                var candidate = SegmentPlanner.PickSplitCandidate(_item.GetSegments().Where(x => x.IsActive), _options.MinSegmentBytes);
                var tail = candidate?.SplitHalf(_item.NextSegmentIndex(), _options.MinSegmentBytes);
                if (tail is not null)
                {
                    tail.IsActive = true;
                    _item.AddSegment(tail);
                    PeakSegmentCount = Math.Max(PeakSegmentCount, _item.SegmentCount);
                    segment = tail;
                    return true;
                }
            }

            segment = null!;
            return false;
        }
    }

    private async Task RunSegmentAsync(Segment seg, Uri uri, CancellationToken ct)
    {
        int failures = 0;
        while (seg.IsUnbounded || !seg.IsComplete)
        {
            ct.ThrowIfCancellationRequested();
            long before = seg.Committed;
            try
            {
                bool finishedUnbounded = await StreamSegmentAsync(seg, uri, ct).ConfigureAwait(false);
                if (finishedUnbounded) return;
            }
            catch (TransientDownloadException ex)
            {
                seg.RollbackClaims();
                if (seg.Committed > before) failures = 0;
                failures++;
                if (_options.MaxRetries > 0 && failures > _options.MaxRetries)
                    throw new DownloadException(DownloadErrorKind.Network, $"Connection kept failing: {ex.Message}", ex, ex.HttpStatus);

                if (!_item.SupportsRange)
                {
                    // Without range support the transfer can only restart from byte 0.
                    seg.Reset();
                    if (_handle is not null) RandomAccess.SetLength(_handle, _item.TotalBytes >= 0 ? _item.TotalBytes : 0);
                }

                if (Interlocked.Increment(ref _retryingWorkers) == 1) SetStatus(DownloadStatus.Retrying);
                try
                {
                    await Task.Delay(Backoff(failures), ct).ConfigureAwait(false);
                }
                finally
                {
                    if (Interlocked.Decrement(ref _retryingWorkers) == 0 && !ct.IsCancellationRequested)
                        SetStatus(DownloadStatus.Downloading);
                }
            }
        }
    }

    /// <summary>Stream one HTTP response into the segment. Returns true when an unknown-length body reached its end.</summary>
    private async Task<bool> StreamSegmentAsync(Segment seg, Uri uri, CancellationToken ct)
    {
        long offset = seg.NextOffset;
        long end = seg.End;

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        if (_item.Referrer is not null && Uri.TryCreate(_item.Referrer, UriKind.Absolute, out var referrer)) req.Headers.Referrer = referrer;
        if (_item.SupportsRange)
        {
            req.Headers.Range = new RangeHeaderValue(offset, end);
            // If-Range makes the server send 200 (whole file) instead of a mismatched range when the file changed.
            if (_item.ETag is not null && !_item.ETag.StartsWith("W/", StringComparison.Ordinal) && EntityTagHeaderValue.TryParse(_item.ETag, out var tag))
                req.Headers.IfRange = new RangeConditionHeaderValue(tag);
            else if (_item.LastModified is not null && DateTimeOffset.TryParse(_item.LastModified, out var lm))
                req.Headers.IfRange = new RangeConditionHeaderValue(lm);
        }

        HttpResponseMessage resp;
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(_options.ReadTimeout);
            try
            {
                resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TransientDownloadException("Timed out waiting for the server.");
            }
            catch (HttpRequestException ex)
            {
                throw new TransientDownloadException(ex.Message, ex);
            }
        }

        using (resp)
        {
            RemoteProbe.ThrowForStatus(resp);

            if (_item.SupportsRange)
            {
                if (resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new DownloadException(DownloadErrorKind.RemoteFileChanged,
                        "The server sent the whole file instead of the requested part; the file has changed or no longer supports resuming.");
                var cr = resp.Content.Headers.ContentRange;
                if (cr?.From is not long from || from != offset)
                    throw new DownloadException(DownloadErrorKind.RemoteFileChanged, "The server answered with a different byte range than requested.");
            }

            Stream body;
            try
            {
                body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw new TransientDownloadException(ex.Message, ex);
            }

            await using (body.ConfigureAwait(false))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(_options.BufferSize);
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    while (true)
                    {
                        readCts.CancelAfter(_options.ReadTimeout);
                        int read;
                        try
                        {
                            read = await body.ReadAsync(buffer.AsMemory(0, _options.BufferSize), readCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            throw new TransientDownloadException("The connection stalled.");
                        }
                        catch (Exception ex) when (ex is IOException or HttpRequestException)
                        {
                            throw new TransientDownloadException(ex.Message, ex);
                        }

                        if (read == 0)
                        {
                            if (seg.IsUnbounded)
                            {
                                long size = seg.Start + seg.Committed;
                                _item.TotalBytes = size;
                                seg.SetEnd(size - 1);
                                _unboundedDone = true;
                                return true;
                            }
                            if (seg.IsComplete) return false;
                            throw new TransientDownloadException("The server closed the connection early.");
                        }

                        int written = 0;
                        while (written < read)
                        {
                            var (pos, count) = seg.Claim(read - written);
                            if (count == 0) break; // segment was shortened by a split; the rest belongs to another connection
                            try
                            {
                                await RandomAccess.WriteAsync(_handle!, buffer.AsMemory(written, count), pos, ct).ConfigureAwait(false);
                            }
                            catch
                            {
                                seg.RollbackClaims();
                                throw;
                            }
                            seg.Commit(count);
                            written += count;
                        }

                        if (!seg.IsUnbounded && seg.IsComplete) return false;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
    }

    // ───────────────────────────── periodic work ─────────────────────────────

    private async Task TickAsync(CancellationToken ct)
    {
        long lastPersist = Stopwatch.GetTimestamp();
        using var timer = new PeriodicTimer(_options.ProgressInterval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            RaiseProgress(force: false);
            if (Stopwatch.GetElapsedTime(lastPersist) >= _options.PersistInterval)
            {
                lastPersist = Stopwatch.GetTimestamp();
                try
                {
                    await SaveAsync(flush: true).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    // A failed checkpoint is retried on the next tick; the transfer keeps going.
                }
            }
        }
    }

    private void RaiseProgress(bool force)
    {
        long now = Stopwatch.GetTimestamp();
        if (!force && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastProgressTicks), now) < _options.ProgressInterval * 0.8) return;
        Interlocked.Exchange(ref _lastProgressTicks, now);

        // After completion the segment list is cleared; the item already holds the final size.
        long done = _item.SegmentCount > 0 ? _item.ComputeCommittedBytes() : _item.DownloadedBytes;
        _item.DownloadedBytes = done;
        _speed.Sample(done, now);
        double bps = _item.Status is DownloadStatus.Downloading or DownloadStatus.Retrying ? _speed.BytesPerSecond : 0;
        var eta = _item.TotalBytes >= 0 ? SpeedMeter.Eta(_item.TotalBytes - done, bps) : null;

        ProgressChanged?.Invoke(this, new DownloadProgress(_item.Id, done, _item.TotalBytes, bps, eta,
            Volatile.Read(ref _activeConnections), _item.SnapshotSegments()));
    }

    /// <summary>Snapshot first, then flush the data, then persist the snapshot: the store never records bytes that are not on disk.</summary>
    private async Task SaveAsync(bool flush)
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var snapshot = _item.SnapshotSegments();
            if (snapshot.Count > 0) _item.DownloadedBytes = snapshot.Sum(s => s.Committed);
            var h = _handle;
            if (flush && h is not null && !h.IsClosed)
            {
                try { RandomAccess.FlushToDisk(h); }
                catch (ObjectDisposedException) { }
            }
            if (_store is not null) await _store.SaveAsync(_item, snapshot).ConfigureAwait(false);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    // ───────────────────────────── completion ─────────────────────────────

    private async Task FinalizeAsync(CancellationToken ct)
    {
        long actual = new FileInfo(_item.PartPath).Length;
        if (_item.TotalBytes >= 0 && actual != _item.TotalBytes)
            throw new DownloadException(DownloadErrorKind.Io, $"Downloaded size {actual} does not match the expected {_item.TotalBytes} bytes.");
        _item.TotalBytes = actual;
        _item.DownloadedBytes = actual;

        if (_item.HashKind != HashKind.None && !string.IsNullOrWhiteSpace(_item.ExpectedHash))
        {
            SetStatus(DownloadStatus.Verifying);
            RaiseProgress(force: true);
            string hash = await HashVerifier.ComputeAsync(_item.PartPath, _item.HashKind, null, ct).ConfigureAwait(false);
            _item.ActualHash = hash;
            if (!string.Equals(hash, HashVerifier.Normalize(_item.ExpectedHash), StringComparison.OrdinalIgnoreCase))
                throw new DownloadException(DownloadErrorKind.HashMismatch, $"{_item.HashKind} mismatch: expected {HashVerifier.Normalize(_item.ExpectedHash)}, got {hash}.");
        }

        string part = _item.PartPath;
        if (File.Exists(_item.FullPath))
            _item.FileName = FileNameHelper.MakeUnique(_item.Directory, _item.FileName, _isPathReserved);
        File.Move(part, _item.FullPath);

        _item.CompletedAt = DateTimeOffset.UtcNow;
        _item.SetSegments([]);
        SetStatus(DownloadStatus.Completed);
        await PersistQuietlyAsync().ConfigureAwait(false);
    }

    private async Task StopAsync(DownloadStatus status)
    {
        SetStatus(status);
        await PersistQuietlyAsync(flush: true).ConfigureAwait(false); // flush data, then record progress and status
        ClosePartFile();
        RaiseProgress(force: true);
    }

    private async Task FailAsync(DownloadErrorKind kind, string message, int? httpStatus)
    {
        _item.ErrorKind = kind;
        _item.ErrorMessage = message;
        _item.HttpStatusCode = httpStatus;
        await StopAsync(DownloadStatus.Error).ConfigureAwait(false);
    }

    private async Task PersistQuietlyAsync(bool flush = false)
    {
        try { await SaveAsync(flush).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The status is still correct in memory; the next save (or app exit) writes it.
        }
    }

    private void SetStatus(DownloadStatus status)
    {
        var old = _item.Status;
        if (old == status) return;
        _item.Status = status;
        StatusChanged?.Invoke(this, new DownloadStatusChangedEventArgs(_item, old, status));
    }

    private TimeSpan Backoff(int attempt)
    {
        double factor = Math.Pow(2, Math.Min(attempt - 1, 10));
        double ms = Math.Min(_options.InitialRetryDelay.TotalMilliseconds * factor, _options.MaxRetryDelay.TotalMilliseconds);
        ms *= 0.85 + Random.Shared.NextDouble() * 0.3;
        return TimeSpan.FromMilliseconds(ms);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
