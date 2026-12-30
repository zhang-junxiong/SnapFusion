using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.Editor;

/// <summary>Shares the editor's bounded STA render workers with lightweight editing hosts.</summary>
public sealed class AnnotationRenderService
{
    private readonly AnnotationPreviewRenderer preview;

    public AnnotationRenderService(BitmapSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.IsFrozen) throw new ArgumentException("渲染源图必须是冻结快照。", nameof(source));
        preview = new AnnotationPreviewRenderer(source);
    }

    /// <summary>Snapshots on the calling UI thread, then renders with cancellation on the shared STA worker.</summary>
    public Task<BitmapSource> ExportAsync(AnnotationDocument document, CancellationToken cancellationToken = default)
    {
        return preview.ExportAsync(document, cancellationToken);
    }

    public Task<DrawingGroup> PreviewSourceAsync(AnnotationDocument document, AnnotationObject? draft = null, Guid? replacedId = null)
    {
        var snapshot = document.CopyForRendering();
        // The inline host displays the whole frozen ROI; crop only changes the eventual export.
        snapshot.SetPresentation(new ImagePresentation());
        return preview.Request(snapshot, draft, replacedId);
    }

    /// <summary>Shows vectors immediately, with opaque local covers for patches still awaiting rasterization.</summary>
    public DrawingGroup ImmediateSource(AnnotationDocument document, Guid? replacedId, out bool needsRaster) =>
        preview.ImmediateLayers(document, null, replacedId, out needsRaster);

    public void CancelPreview() => preview.Cancel();
}
