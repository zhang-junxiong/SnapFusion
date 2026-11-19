using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.App.Services;

public enum CaptureSessionState { Ready, Editing, OutputPending, Closed }

/// <summary>Prepared output range and its matching frozen working image; no session changes occur until apply.</summary>
public sealed class CaptureRangeChange
{
    internal CaptureRangeChange(CaptureSession owner, int revision, CaptureFrame region, PixelRect selection,
        PixelRect outputBounds, bool backingChanged, AnnotationDocument.CanvasExpansion? documentChange)
    {
        Owner = owner; Revision = revision; Region = region; Selection = selection;
        OutputBounds = outputBounds; BackingChanged = backingChanged; DocumentChange = documentChange;
    }
    internal CaptureSession Owner { get; }
    internal int Revision { get; }
    internal AnnotationDocument.CanvasExpansion? DocumentChange { get; }
    public CaptureFrame Region { get; }
    public PixelRect Selection { get; }
    public PixelRect OutputBounds { get; }
    public bool BackingChanged { get; }
}

/// <summary>
/// One frozen capture kept alive across selection, quick editing and output.
/// The source frame is never recaptured; the region is cropped from the frozen pixels.
/// </summary>
public sealed class CaptureSession
{
    public Guid Id { get; } = Guid.NewGuid();
    public CaptureFrame Source { get; }
    public PixelRect InitialSelection { get; }
    /// <summary>Current working-image bounds. They grow only on explicit range expansion and never shrink on undo.</summary>
    public PixelRect Selection { get; private set; }
    public CaptureFrame Region { get; private set; }
    public AnnotationDocument Document { get; }
    public int Revision { get; private set; }
    public CaptureSessionState State { get; private set; } = CaptureSessionState.Ready;

    public CaptureSession(CaptureFrame source, PixelRect selection)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (selection.IsEmpty) throw new ArgumentOutOfRangeException(nameof(selection), "选区为空。");
        if (!source.Bounds.Contains(selection))
            throw new ArgumentOutOfRangeException(nameof(selection), "选区必须完整位于本次冻结截图内。");
        if ((long)selection.Width * selection.Height > AnnotationDocument.MaximumImageBytes / 4)
            throw new ArgumentOutOfRangeException(nameof(selection), "选区超过 128 MiB 像素限制，请缩小范围。");
        Source = source;
        InitialSelection = Selection = selection;
        Region = source.Crop(selection);
        Document = new AnnotationDocument(Region.Width, Region.Height);
        Document.Changed += OnDocumentChanged;
    }

    private void OnDocumentChanged(object? sender, EventArgs args)
    {
        Revision++;
        if (State is not (CaptureSessionState.OutputPending or CaptureSessionState.Closed))
            State = CaptureSessionState.Editing;
    }

    public void MarkChanged() { if (State == CaptureSessionState.Ready) State = CaptureSessionState.Editing; }

    /// <summary>Current export range inside the frozen region, in region-local pixels.</summary>
    public ImageCrop Crop => Document.Presentation.SourceArea(Region.Width, Region.Height);

    /// <summary>Physical origin of the exported pixels on the desktop.</summary>
    public PixelPoint OutputOrigin => new(Selection.X + Crop.X, Selection.Y + Crop.Y);

    /// <summary>Physical bounds of the exported pixels on the desktop.</summary>
    public PixelRect OutputBounds => new(OutputOrigin.X, OutputOrigin.Y, Crop.Width, Crop.Height);

    public CaptureRangeChange PrepareOutputBounds(PixelRect outputBounds)
    {
        EnsureRangeEditable();
        if (outputBounds.IsEmpty || !Source.Bounds.Contains(outputBounds))
            throw new ArgumentOutOfRangeException(nameof(outputBounds), "调整范围必须在本次冻结截图内，且至少为 1 × 1 像素。");
        if (outputBounds == OutputBounds)
            return new(this, Revision, Region, Selection, outputBounds, false, null);

        PixelRect selection = PixelRect.FromEdges(Math.Min(Selection.X, outputBounds.X), Math.Min(Selection.Y, outputBounds.Y),
            Math.Max(Selection.Right, outputBounds.Right), Math.Max(Selection.Bottom, outputBounds.Bottom));
        if ((long)selection.Width * selection.Height > AnnotationDocument.MaximumImageBytes / 4)
            throw new ArgumentOutOfRangeException(nameof(outputBounds), "扩展后的工作区域超过 128 MiB 像素限制，请缩小范围。");
        var crop = new ImageCrop(outputBounds.X - selection.X, outputBounds.Y - selection.Y, outputBounds.Width, outputBounds.Height);
        var documentChange = Document.PrepareCanvasExpansion(selection.Width, selection.Height,
            Selection.X - selection.X, Selection.Y - selection.Y, crop);
        bool backingChanged = selection != Selection;
        CaptureFrame region = backingChanged ? Source.Crop(selection) : Region;
        return new(this, Revision, region, selection, outputBounds, backingChanged, documentChange);
    }

    /// <summary>
    /// Apply on the editing thread after the host has successfully prepared any bitmap/render service.
    /// Source, document, old undo states and physical origin become one consistent pair before Changed fires.
    /// </summary>
    public void ApplyOutputBounds(CaptureRangeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        EnsureRangeEditable();
        if (!ReferenceEquals(change.Owner, this) || change.Revision != Revision)
            throw new InvalidOperationException("范围调整准备已过期，请重新调整。");
        if (change.DocumentChange is null) return;
        // No await or pixel/history allocation follows these assignments. Session revision follows
        // Document.Changed, so this check covers the document's defensive revision check as well.
        Region = change.Region; Selection = change.Selection;
        Document.ApplyCanvasExpansion(change.DocumentChange);
    }

    private void EnsureRangeEditable()
    {
        if (State is CaptureSessionState.OutputPending or CaptureSessionState.Closed)
            throw new InvalidOperationException("截图会话正在输出或已经结束，不能调整范围。");
    }

    public void BeginOutput()
    {
        if (State is CaptureSessionState.OutputPending or CaptureSessionState.Closed)
            throw new InvalidOperationException("截图会话当前不能开始输出。");
        State = CaptureSessionState.OutputPending;
    }

    public void EndOutput() { if (State != CaptureSessionState.Closed) State = CaptureSessionState.Editing; }

    public void Close()
    {
        State = CaptureSessionState.Closed;
        Document.Changed -= OnDocumentChanged;
    }
}
