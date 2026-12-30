using System.Windows;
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
    private sealed record CompletedLayers(AnnotationObject[] Items, DrawingGroup Drawing);
    private volatile CompletedLayers? completed;

    // The worker publishes frozen source-space layers, before crop/rotation. A sampled
    // patch is valid only when every preceding layer still matches on this backing.
    internal DrawingGroup ImmediateLayers(AnnotationDocument document, AnnotationObject? draft, Guid? replacedId, out bool needsRaster)
    {
        var bounds = new Rect(0, 0, source.PixelWidth, source.PixelHeight);
        var layers = new DrawingGroup { ClipGeometry = new RectangleGeometry(bounds) };
        layers.Children.Add(new ImageDrawing(source, bounds));
        var previous = completed;
        int index = 0;
        needsRaster = false;
        foreach (var item in document.Items)
        {
            if (item.Id == replacedId) continue;
            if (previous is not null && index < previous.Items.Length && previous.Items[index] == item)
            {
                layers.Children.Add(previous.Drawing.Children[++index]);
                continue;
            }
            previous = null;
            needsRaster |= item.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Magnify;
            AppendGesture(item);
        }
        if (draft is not null) AppendGesture(draft);
        layers.Freeze();
        // Retain committed vectors too, so the next stroke only constructs the new
        // geometry. Keep a longer matching prefix through undo for an immediate redo.
        if (!needsRaster && draft is null && replacedId is null &&
            (previous is null || document.Items.Count > previous.Items.Length))
            completed = new(document.Items.ToArray(), layers);
        return layers;

        void AppendGesture(AnnotationObject item)
        {
            var layer = new DrawingGroup();
            using (var context = layer.Open()) AnnotationRenderer.DrawGesture(context, item);
            layers.Children.Add(layer);
        }
    }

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
                    DrawingGroup? layers = null;
                    var result = renderOverride is null
                        ? renderer.PrepareDrawing(job.Document, job.Preview, job.ReplacedId, job.Cancellation.Token, out layers)
                        : renderOverride(job.Document, job.Preview, job.ReplacedId, job.Cancellation.Token);
                    job.Cancellation.Token.ThrowIfCancellationRequested();
                    if (layers is not null && job.Preview is null && job.ReplacedId is null)
                        completed = new(job.Document.Items.ToArray(), layers);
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
