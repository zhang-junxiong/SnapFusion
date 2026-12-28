using System.IO;
using System.Windows.Media.Imaging;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Services;

/// <summary>A bounded, serial background writer. Policy changes invalidate queued work and await the current commit.</summary>
internal sealed partial class HistoryService : IAsyncDisposable
{
    private const long MaximumQueuedPixels = 40_000_000;
    private const int MaximumPendingImages = 12;
    private readonly object gate = new();
    private readonly SemaphoreSlim storage = new(1, 1);
    private readonly Dictionary<Guid, PendingImage> pending = [];
    private readonly Queue<Guid> order = new();
    private readonly Dictionary<Guid, long> currentVersions = [];
    private long nextVersion;
    private readonly string directory;
    internal string StorePath => Path.GetFullPath(directory);
    private readonly SafeDiagnosticsLog log;
    private readonly Action<string> notice;
    private CancellationTokenSource policy = new();
    private HistoryRepository? repository;
    private Task worker = Task.CompletedTask;
    private long queuedPixels;
    private long capacityBytes = 2L * 1024 * 1024 * 1024;
    private bool enabled;
    private bool disposed;
    private bool running;
    // At most one explicitly requested retry. It shares the queue's pixel budget
    // and never retains an editable source, OCR text or annotations.
    private PendingImage? retry;
    private Guid? failedId;
    internal event Action? WriteIssueChanged;
    internal (Guid? Id, bool CanRetry) WriteIssue { get { lock (gate) return (failedId, retry is not null); } }

    public void DismissWriteIssue()
    {
        lock (gate)
        {
            if (failedId is null) return;
            failedId = null; retry = null;
            WriteIssueChanged?.Invoke();
        }
    }

    internal bool RetryWrite()
    {
        lock (gate)
        {
            if (retry is not { } item || item.Token.IsCancellationRequested || !enabled || disposed) return false;
            return TryEnqueue(item.Id, item.Image, item.SourceKind, item.SourceApp);
        }
    }

    private void ReportFailure(PendingImage item, string reason)
    {
        long pixels = (long)item.Image.PixelWidth * item.Image.PixelHeight;
        failedId = item.Id;
        retry = pixels <= MaximumQueuedPixels - queuedPixels
            ? item with { Original = null, AnnotationsJson = null, Pixels = pixels } : null;
        WriteIssueChanged?.Invoke();
        notice($"图片已输出，但{reason}。历史可能仍保留修改前的图片和文字，请检查。");
    }

    public HistoryService(string directory, SafeDiagnosticsLog log, Action<string> notice)
    { this.directory = directory; this.log = log; this.notice = notice; }

    private readonly SemaphoreSlim configuration = new(1, 1);

    public async Task ConfigureAsync(bool allowWrites, long maximumBytes, bool indexText = false)
    {
        await configuration.WaitAsync().ConfigureAwait(false);
        try { await ConfigureCoreAsync(allowWrites, maximumBytes, indexText).ConfigureAwait(false); }
        finally { configuration.Release(); }
    }

    private async Task ConfigureCoreAsync(bool allowWrites, long maximumBytes, bool indexText)
    {
        Task previous;
        CancellationTokenSource previousPolicy;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            enabled = false;
            DismissWriteIssue();
            textSearchEnabled = false;
            ocrQueue.Clear(); scheduledOcr.Clear(); scanOcrBacklog = false;
            previousPolicy = policy; previousPolicy.Cancel();
            foreach (var entry in pending.Values) queuedPixels -= entry.Pixels;
            pending.Clear(); order.Clear(); currentVersions.Clear(); previous = Task.WhenAll(worker, ocrWorker);
        }
        // No screen data may be committed by an older policy after this method completes.
        await previous.ConfigureAwait(false);
        await storage.WaitAsync().ConfigureAwait(false);
        try
        {
            if (capacityBytes != maximumBytes) { repository?.SetCapacity(maximumBytes); capacityBytes = maximumBytes; }
            lock (gate)
            {
                policy = new CancellationTokenSource();
                enabled = allowWrites;
                textSearchEnabled = allowWrites && indexText;
                indexingIssue = false;
                if (textSearchEnabled) RequestOcrBackfill();
            }
            previousPolicy.Dispose();
        }
        finally { storage.Release(); }
    }

    public bool TryEnqueue(Guid sessionId, BitmapSource composedImage, string sourceKind, string? sourceApp = null, BitmapSource? original = null, string? annotationsJson = null)
    {
        if (!composedImage.IsFrozen) throw new ArgumentException("History images must be frozen.", nameof(composedImage));
        if ((original is null) != (annotationsJson is null)) throw new ArgumentException("An editable source requires annotations.");
        if (original is not null && !original.IsFrozen) throw new ArgumentException("Editable history images must be frozen.");
        long pixels = checked((long)composedImage.PixelWidth * composedImage.PixelHeight +
            (original is null ? 0 : (long)original.PixelWidth * original.PixelHeight));
        lock (gate)
        {
            if (disposed || !enabled) return false;
            if (failedId == sessionId) DismissWriteIssue();
            long previous = pending.TryGetValue(sessionId, out var replacement) ? replacement.Pixels : 0;
            var item = new PendingImage(sessionId, composedImage, sourceKind, pixels, policy.Token, ++nextVersion, sourceApp, original, annotationsJson);
            if ((replacement is null && pending.Count >= MaximumPendingImages) || pixels > MaximumQueuedPixels - (queuedPixels - previous))
            {
                // A refused replacement must also invalidate an older, not-yet-committed write.
                InvalidatePending(sessionId);
                ReportFailure(item, pixels > MaximumQueuedPixels ? "图片超过历史写入上限" : "历史队列已满");
                return false;
            }
            if (retry is not null && retry.Pixels > MaximumQueuedPixels - (queuedPixels - previous + pixels))
            { retry = null; WriteIssueChanged?.Invoke(); }
            if (replacement is null) order.Enqueue(sessionId);
            currentVersions[sessionId] = item.Version;
            pending[sessionId] = item;
            queuedPixels += pixels - previous;
            if (!running) { running = true; worker = Task.Run(WritePendingAsync); }
            return true;
        }
    }

    // Once editing continues, a queued earlier export must not be written behind the newer privacy mask.
    public void InvalidatePending(Guid sessionId)
    {
        lock (gate)
        {
            currentVersions.Remove(sessionId);
            if (failedId == sessionId) DismissWriteIssue();
            if (pending.Remove(sessionId, out var item)) queuedPixels -= item.Pixels;
        }
    }

    private async Task WritePendingAsync()
    {
        while (true)
        {
            PendingImage? next = null;
            lock (gate)
            {
                while (order.Count > 0 && next is null)
                { if (pending.Remove(order.Dequeue(), out var entry)) next = entry; }
                if (next is null) { running = false; return; }
            }
            bool failed = false;
            try
            {
                next.Token.ThrowIfCancellationRequested();
                byte[] png = ImageTransfer.EncodePng(next.Image);
                next.Token.ThrowIfCancellationRequested();
                EditableHistoryData? editable = next.Original is null ? null :
                    new(ImageTransfer.EncodePng(next.Original), next.AnnotationsJson!);
                next.Token.ThrowIfCancellationRequested();
                await storage.WaitAsync(next.Token).ConfigureAwait(false);
                try
                {
                    next.Token.ThrowIfCancellationRequested();
                    lock (gate) if (currentVersions.GetValueOrDefault(next.Id) != next.Version) continue;
                    repository ??= new HistoryRepository(directory, capacityBytes);
                    var saved = repository.Save(png, new HistoryMetadata(Id: next.Id, SourceKind: next.SourceKind, SourceApp: next.SourceApp), next.Token, editable);
                    lock (gate)
                    {
                        if (textSearchEnabled && !next.Token.IsCancellationRequested)
                        {
                            EnqueueOcr((saved.Id, saved.Sha256));
                            StartOcrWorker();
                        }
                    }
                }
                finally { storage.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                log.Write(DiagnosticEventCode.HistoryWriteFailed, error);
                failed = true;
            }
            finally
            {
                lock (gate)
                {
                    queuedPixels -= next.Pixels;
                    if (currentVersions.GetValueOrDefault(next.Id) == next.Version)
                    {
                        currentVersions.Remove(next.Id);
                        if (failed && enabled && !next.Token.IsCancellationRequested) ReportFailure(next, "历史更新失败");
                    }
                }
            }
        }
    }

    public Task<T> ReadAsync<T>(Func<HistoryRepository, T> action, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        await storage.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            repository ??= new HistoryRepository(directory, capacityBytes);
            return action(repository);
        }
        finally { storage.Release(); }
    }, cancellationToken);

    public async Task<bool> RemoveAsync(Guid id, bool permanently, CancellationToken cancellationToken = default)
    {
        InvalidatePending(id);
        // Queue the storage barrier before yielding to another UI command. Later explicit outputs may create
        // a new record; work accepted before deletion cannot resurrect the old one.
        await storage.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ObjectDisposedException.ThrowIf(disposed, this); cancellationToken.ThrowIfCancellationRequested();
                repository ??= new HistoryRepository(directory, capacityBytes);
                return permanently ? repository.DeletePermanently(id) : repository.RemoveFromHistory(id);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { storage.Release(); }
    }

    public async Task<HistoryRemovalResult> RemoveManyAsync(IEnumerable<Guid> ids, bool permanently, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Guid[] selected = ids.Distinct().ToArray();
        if (selected.Contains(Guid.Empty)) throw new ArgumentException("History IDs must not be empty.", nameof(ids));
        List<Guid> removed = [], missing = [], failed = [];
        HistoryRemovalResult Result(bool canceled = false) => new(removed.ToArray(), missing.ToArray(), failed.ToArray(), canceled);
        if (selected.Length == 0) return Result();

        Task barrier;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (cancellationToken.IsCancellationRequested) return Result(canceled: true);
            foreach (Guid id in selected) InvalidatePending(id);
            // Invalidate the whole selection and queue its storage barrier before accepting later exports.
            barrier = storage.WaitAsync(cancellationToken);
        }
        try { await barrier.ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return Result(canceled: true); }
        try
        {
            // Cancellation is checked at item boundaries so completed work always appears in the result.
            return await Task.Run(() =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (cancellationToken.IsCancellationRequested) return Result(canceled: true);
                try { repository ??= new HistoryRepository(directory, capacityBytes); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    log.Write(DiagnosticEventCode.HistoryWriteFailed, error);
                    failed.AddRange(selected);
                    return Result();
                }
                foreach (Guid id in selected)
                {
                    if (cancellationToken.IsCancellationRequested) return Result(canceled: true);
                    try
                    {
                        bool found = permanently ? repository.DeletePermanently(id) : repository.RemoveFromHistory(id);
                        (found ? removed : missing).Add(id);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        log.Write(DiagnosticEventCode.HistoryWriteFailed, error);
                        failed.Add(id);
                    }
                }
                return Result();
            }).ConfigureAwait(false);
        }
        finally { storage.Release(); }
    }

    internal Task DrainAsync() { lock (gate) return worker; }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        await ConfigureAsync(false, capacityBytes).ConfigureAwait(false);
        await storage.WaitAsync().ConfigureAwait(false);
        try { lock (gate) disposed = true; repository?.Dispose(); repository = null; policy.Dispose(); }
        finally { storage.Release(); }
    }

    private sealed record PendingImage(Guid Id, BitmapSource Image, string SourceKind, long Pixels, CancellationToken Token, long Version, string? SourceApp, BitmapSource? Original, string? AnnotationsJson);
}

internal sealed record HistoryRemovalResult(IReadOnlyList<Guid> RemovedIds, IReadOnlyList<Guid> MissingIds,
    IReadOnlyList<Guid> FailedIds, bool Canceled);
