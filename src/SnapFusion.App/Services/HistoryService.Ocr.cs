using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using SnapFusion.History;

namespace SnapFusion.App.Services;

internal sealed partial class HistoryService
{
    private readonly Queue<(Guid Id, string Hash)> ocrQueue = new();
    private readonly HashSet<(Guid Id, string Hash)> scheduledOcr = [];
    private Task ocrWorker = Task.CompletedTask;
    private bool textSearchEnabled, scanOcrBacklog, indexing, indexingIssue;
    internal event Action<Guid, string, HistoryTextState>? TextStateChanged;

    internal bool TextSearchEnabled { get { lock (gate) return textSearchEnabled; } }
    internal string OcrStatus
    {
        get
        {
            lock (gate)
            {
                if (!textSearchEnabled) return "";
                if (indexing) return " · 正在为已保存图片建立文字索引";
                return indexingIssue ? " · 部分文字未索引，可重试" : " · 已启用图片文字搜索";
            }
        }
    }

    internal Func<BitmapSource, CancellationToken, Task<IReadOnlyList<RecognitionItem>>> RecognizeForHistory { get; init; }
        = LocalRecognitionService.RecognizeHistoryTextAsync;

    internal void RequestOcrBackfill()
    {
        lock (gate)
        {
            if (!textSearchEnabled || disposed) return;
            scanOcrBacklog = true;
            indexingIssue = false;
            StartOcrWorker();
        }
    }

    private void EnqueueOcr((Guid Id, string Hash) job)
    {
        if (scheduledOcr.Add(job)) ocrQueue.Enqueue(job);
    }

    private void StartOcrWorker()
    {
        if (indexing) return;
        indexing = true;
        var token = policy.Token;
        ocrWorker = Task.Run(() => RunOcrAsync(token));
    }

    internal async Task ClearTextIndexAsync()
    {
        if (!File.Exists(Path.Combine(directory, "history.db"))) return;
        await ReadAsync(store => { store.ClearOcr(); return true; }).ConfigureAwait(false);
    }

    internal Task WaitForOcrAsync() { lock (gate) return ocrWorker; }

    private async Task RunOcrAsync(CancellationToken token)
    {
        int consecutiveFailures = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                bool scan;
                (Guid Id, string Hash) job = (Guid.Empty, string.Empty);
                lock (gate)
                {
                    scan = scanOcrBacklog;
                    scanOcrBacklog = false;
                    if (!scan)
                    {
                        if (ocrQueue.Count == 0) { indexing = false; return; }
                        job = ocrQueue.Dequeue();
                        scheduledOcr.Remove(job);
                    }
                }
                if (scan)
                {
                    var missing = await ReadAsync(store => store.PendingOcr(), token).ConfigureAwait(false);
                    lock (gate)
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (var item in missing) EnqueueOcr(item);
                    }
                    continue;
                }
                try
                {
                    // Avoid reading/decompressing history images during a long foreground capture.
                    while (WorkerClient.Gate.CurrentCount == 0)
                        await Task.Delay(350, token).ConfigureAwait(false);
                    await IndexOneAsync(job.Id, job.Hash, token).ConfigureAwait(false);
                    consecutiveFailures = 0;
                }
                catch (WorkerYieldException)
                {
                    // Foreground preemption is expected, including repeated preemptions.
                    lock (gate) { token.ThrowIfCancellationRequested(); EnqueueOcr(job); }
                    await Task.Delay(350, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
                {
                    lock (gate) indexingIssue = true;
                    await StoreTextAsync(job.Id, job.Hash, "", token, HistoryTextState.Failed).ConfigureAwait(false);
                    // Missing/corrupt models must not start thousands of identical failed processes.
                    if (++consecutiveFailures >= 3) break;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (gate) indexingIssue = true;
        }
        lock (gate) { indexing = false; scheduledOcr.Clear(); ocrQueue.Clear(); }
    }

    private async Task IndexOneAsync(Guid id, string sha, CancellationToken token)
    {
        // Only the committed composed PNG may enter recognition. The editable sidecar
        // can contain earlier pixels under a redaction and must never be consulted.
        var png = await ReadAsync(store =>
        {
            var entry = store.Get(id);
            if (entry is null || entry.RemovedAtUtc is not null || entry.Sha256 != sha) return null;
            if (!LocalRecognitionService.CanRecognize(entry.Width, entry.Height))
            {
                if (store.SaveOcr(id, sha, "", HistoryTextState.TooLarge))
                    TextStateChanged?.Invoke(id, sha, HistoryTextState.TooLarge);
                return null;
            }
            return store.ReadPng(id, token);
        }, token).ConfigureAwait(false);
        if (png is null) return;
        IReadOnlyList<RecognitionItem> lines;
        try
        {
            var bitmap = ImageTransfer.LoadPng(png);
            lines = await RecognizeForHistory(bitmap, token).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(png); }
        token.ThrowIfCancellationRequested();
        string recognized = string.Join('\n', lines.Select(line => line.Text));
        // A replacement, removal or eviction can occur while the OCR process is running.
        await StoreTextAsync(id, sha, recognized, token).ConfigureAwait(false);
    }

    private async Task StoreTextAsync(Guid id, string sha, string text, CancellationToken token, HistoryTextState? error = null)
    {
        var state = await ReadAsync(store => store.SaveOcr(id, sha, text, error)
            ? store.GetTextState(id) : (HistoryTextState?)null, token).ConfigureAwait(false);
        if (state.HasValue && !token.IsCancellationRequested) TextStateChanged?.Invoke(id, sha, state.Value);
    }
}
