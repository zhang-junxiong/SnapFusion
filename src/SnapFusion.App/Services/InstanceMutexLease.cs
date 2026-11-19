namespace SnapFusion.App.Services;

/// <summary>Owns the normal application's named mutex until the owning UI thread exits.</summary>
internal sealed class InstanceMutexLease : IDisposable
{
    internal const string ApplicationName = "Local\\SnapFusion.App";
    private readonly Mutex mutex;
    private bool disposed;

    private InstanceMutexLease(Mutex mutex) => this.mutex = mutex;

    internal static InstanceMutexLease? TryAcquire(string name = ApplicationName)
    {
        var candidate = new InstanceMutexLease(new Mutex(false, name));
        try
        {
            bool acquired;
            try { acquired = candidate.mutex.WaitOne(0); }
            // WaitOne has already granted ownership when reporting abandonment. The session
            // marker and normal recovery path still decide whether persisted data needs recovery.
            catch (AbandonedMutexException) { acquired = true; }
            if (acquired) return candidate;
            candidate.mutex.Dispose();
            return null;
        }
        catch
        {
            candidate.mutex.Dispose();
            throw;
        }
    }

    // Mutex ownership is thread-affine: App acquires in OnStartup and disposes in OnExit.
    public void Dispose()
    {
        if (disposed) return;
        mutex.ReleaseMutex();
        mutex.Dispose();
        disposed = true;
    }
}
