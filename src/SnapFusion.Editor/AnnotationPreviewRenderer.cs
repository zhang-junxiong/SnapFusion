using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.Editor;

/// <summary>One active and one latest pending snapshot per view; raster work is serialized across views.</summary>
internal sealed class AnnotationPreviewRenderer(BitmapSource source,
    Func<AnnotationDocument, AnnotationObject?, Guid?, CancellationToken, DrawingGroup>? renderOverride = null)
{
    private readonly object gate = new();
    private Job? active;
    private Job? pending;
    private bool running;
    private AnnotationRenderer? renderer;

    // Both callers acquire RasterSlot before touching the renderer. Reuse only
    // frozen patches with an exact annotation and preceding-layer match, never
    // a preview drawing (which may contain a pending gesture or omit a crop).
    internal Task<BitmapSource> ExportAsync(AnnotationDocument document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = document.CopyForRendering();
        return AnnotationRenderThread.RunAsync(() =>
            (renderer ??= new AnnotationRenderer(source)).Render(snapshot, cancellationToken), cancellationToken);
    }

    internal Task<DrawingGroup> Request(AnnotationDocument document, AnnotationObject? preview, Guid? replacedId)
    {
        var snapshot = document.CopyForRendering();
        var draft = preview is null ? null : preview with { Points = Array.AsReadOnly(preview.Points.ToArray()) };
        var job = new Job(snapshot, draft, replacedId);
        lock (gate)
        {
            active?.Cancellation.Cancel();
            if (pending is { } old) { old.Completion.TrySetCanceled(); old.Cancellation.Dispose(); }
            pending = job;
            if (!running)
            {
                running = true;
                var thread = new Thread(Work) { IsBackground = true, Name = "SnapFusion annotation preview" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
        }
        return job.Completion.Task;
    }

    internal void Cancel()
    {
        lock (gate)
        {
            active?.Cancellation.Cancel();
            if (pending is { } old) { old.Completion.TrySetCanceled(); old.Cancellation.Dispose(); pending = null; }
        }
    }

    private void Work()
    {
        try
        {
            while (true)
            {
                Job job;
                lock (gate)
                {
                    if (pending is null) { running = false; return; }
                    job = pending; pending = null; active = job;
                }
                bool entered = false;
                try
                {
                    AnnotationRenderThread.RasterSlot.Wait(job.Cancellation.Token); entered = true;
                    renderer ??= new AnnotationRenderer(source);
                    var result = renderOverride is null
                        ? renderer.PrepareDrawing(job.Document, job.Preview, job.ReplacedId, job.Cancellation.Token)
                        : renderOverride(job.Document, job.Preview, job.ReplacedId, job.Cancellation.Token);
                    job.Cancellation.Token.ThrowIfCancellationRequested();
                    job.Completion.TrySetResult(result);
                }
                catch (OperationCanceledException) { job.Completion.TrySetCanceled(); }
                catch (Exception error) when (error is not OutOfMemoryException) { job.Completion.TrySetException(error); }
                finally
                {
                    if (entered) AnnotationRenderThread.RasterSlot.Release();
                    lock (gate) { active = null; job.Cancellation.Dispose(); }
                }
            }
        }
        finally
        {
            // WPF creates a dispatcher for this STA even though no message loop is required.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private sealed record Job(AnnotationDocument Document, AnnotationObject? Preview, Guid? ReplacedId)
    {
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource<DrawingGroup> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
