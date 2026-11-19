using System.Windows.Threading;

namespace SnapFusion.Editor;

internal static class AnnotationRenderThread
{
    internal static readonly SemaphoreSlim RasterSlot = new(1, 1);

    internal static async Task<T> RunAsync<T>(Func<T> render, CancellationToken cancellationToken)
    {
        await RasterSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                T result = render();
                cancellationToken.ThrowIfCancellationRequested();
                completion.TrySetResult(result);
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
            catch (Exception error) when (error is not OutOfMemoryException) { completion.TrySetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); RasterSlot.Release(); }
        }) { IsBackground = true, Name = "SnapFusion annotation output" };
        try { thread.SetApartmentState(ApartmentState.STA); thread.Start(); }
        catch { RasterSlot.Release(); throw; }
        return await completion.Task.ConfigureAwait(false);
    }
}
