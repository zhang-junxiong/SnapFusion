namespace SnapFusion.App.Services;

// A user-triggered OCR, comparison, scrolling or recording request can interrupt a
// background history scan. Foreground requests still report an existing foreground job.
internal sealed class WorkerYieldException : Exception { }

internal sealed partial class WorkerClient
{
    private static readonly object priorityLock = new();
    private static CancellationTokenSource? backgroundOwner;
    private static bool foregroundWaiting;

    internal static bool TryEnterBackground(CancellationTokenSource preempt)
    {
        lock (priorityLock)
        {
            if (foregroundWaiting || !Gate.Wait(0)) return false;
            backgroundOwner = preempt;
            return true;
        }
    }

    internal static void ReleaseBackground()
    {
        lock (priorityLock)
        {
            backgroundOwner = null;
            Gate.Release();
        }
    }

    internal static async Task<bool> TryEnterForegroundAsync(CancellationToken token)
    {
        Task acquire;
        lock (priorityLock)
        {
            token.ThrowIfCancellationRequested();
            if (foregroundWaiting) return false;
            if (Gate.Wait(0)) return true;
            if (backgroundOwner is null) return false;
            foregroundWaiting = true;
            acquire = Gate.WaitAsync(token);
            // The linked token kills the history child. Dispatch its cancellation
            // callbacks away from the UI and reserve the next free slot before yielding.
            _ = backgroundOwner.CancelAsync();
        }
        try { await acquire.ConfigureAwait(false); return true; }
        finally { lock (priorityLock) foregroundWaiting = false; }
    }
}
