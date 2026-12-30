using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapFusion.Editor;

internal sealed class EditorSurface(EditorView owner, AnnotationRenderer renderer, AnnotationPreviewRenderer? previewRenderer = null) : FrameworkElement
{
    private readonly AnnotationPreviewRenderer background = previewRenderer ?? new(renderer.Source);
    internal Task<System.Windows.Media.Imaging.BitmapSource> ExportAsync(CancellationToken token) =>
        background.ExportAsync(owner.Document, token);
    private sealed record PreviewKey(long Revision, AnnotationObject? Draft, Guid? ReplacedId);
    private PreviewKey? requested;
    private DrawingGroup? prepared;
    private long generation;
    internal bool HasPreviewError { get; private set; }
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;
    internal bool IsPreviewPending => requested is not null && !PreviewReady.IsCompleted;

    internal void CancelPreview()
    {
        background.Cancel(); requested = null; prepared = null; generation++; HasPreviewError = false;
        owner.SetPreviewStatus(null);
    }

    private async Task PreparePreviewAsync(PreviewKey key, long requestGeneration)
    {
        try
        {
            var drawing = await background.Request(owner.Document, preview, gestureOriginal?.Id);
            if (Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (requested != key || generation != requestGeneration) return;
                prepared = drawing; owner.SetPreviewStatus(null); InvalidateVisual();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (requested != key || generation != requestGeneration) return;
                HasPreviewError = true;
                owner.SetPreviewStatus("预览暂时无法生成。请撤销最近的修改后重试。");
            });
        }
    }

    private void DrawPreview(DrawingContext context)
    {
        long samplePixels = owner.Document.Items
            .Where(x => x.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Magnify)
            .Sum(x => (long)Math.Ceiling(x.Bounds.Width) * (long)Math.Ceiling(x.Bounds.Height));
        if (samplePixels < 256 * 256)
        {
            CancelPreview();
            renderer.DrawOutput(context, owner.Document, preview, gestureOriginal?.Id);
            return;
        }
        var key = new PreviewKey(owner.Document.Revision, preview, gestureOriginal?.Id);
        if (requested != key)
        {
            requested = key; prepared = null; HasPreviewError = false;
            var immediate = background.ImmediateLayers(owner.Document, preview, gestureOriginal?.Id, out bool needsRaster);
            prepared = new DrawingGroup();
            using (var drawing = prepared.Open()) AnnotationRenderer.DrawPresentation(drawing, owner.Document, immediate);
            ++generation;
            if (needsRaster)
            {
                owner.SetPreviewStatus("正在更新预览…可继续编辑或撤销。");
                PreviewReady = PreparePreviewAsync(key, generation);
            }
            else
            {
                background.Cancel();
                owner.SetPreviewStatus(null);
                PreviewReady = Task.CompletedTask;
            }
        }
        if (prepared is not null) context.DrawDrawing(prepared);
    }
    private enum Gesture { None, Draw, Move, Resize, Crop }
    private Gesture gesture;
    private Point start;
    private Point current;
    private AnnotationObject? gestureOriginal;
    private AnnotationObject? preview;
    private Gesture pendingCommit;
    private AnnotationRect? cropPreview;
    private readonly List<Point> stroke = [];
    public Guid? SelectedId { get; private set; }
    public AnnotationObject? SelectedAnnotation => owner.Document.Items.FirstOrDefault(x => x.Id == SelectedId);
    public AnnotationObject? EditingAnnotation => preview ?? SelectedAnnotation;
    public bool HasPendingEdits => preview is not null || cropPreview is not null;

    public bool UpdatePreviewStyle(AnnotationObject styled)
    {
        if (preview is null) return false;
        preview = styled;
        InvalidateVisual();
        return true;
    }

    public void Select(Guid? id)
    {
        SelectedId = id;
        owner.Selected(SelectedAnnotation);
        InvalidateVisual();
    }

    public void ReconcileSelection()
    {
        if (SelectedId is not null && SelectedAnnotation is null) SelectedId = null;
    }

    protected override void OnRender(DrawingContext context)
    {
        context.PushTransform(new ScaleTransform(owner.Zoom, owner.Zoom));
        DrawPreview(context);
        context.PushTransform(new MatrixTransform(owner.Document.Presentation.SourceToOutput(owner.Document.ImageWidth, owner.Document.ImageHeight)));
        var crop = owner.Document.Presentation.SourceArea(owner.Document.ImageWidth, owner.Document.ImageHeight);
        context.PushClip(new RectangleGeometry(new Rect(crop.X, crop.Y, crop.Width, crop.Height)));
        var selected = preview ?? SelectedAnnotation;
        if (selected is not null)
        {
            var pen = new Pen(Brushes.Teal, 1.5 / owner.Zoom) { DashStyle = DashStyles.Dash };
            context.DrawRectangle(null, pen, AnnotationRenderer.ToRect(selected.Bounds));
            context.DrawRectangle(Brushes.White, new Pen(Brushes.Teal, 1.5 / owner.Zoom), ResizeHandle(selected.Bounds));
        }
        if (cropPreview is { } selection)
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, 0, 128, 128)), new Pen(Brushes.Teal, 1.5 / owner.Zoom), AnnotationRenderer.ToRect(selection));
        context.Pop(); context.Pop(); context.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (pendingCommit != Gesture.None)
        {
            owner.ShowMessage("当前标注未提交；可撤销以腾出空间后重试导出，或按 Esc 明确放弃当前标注。");
            e.Handled = true;
            return;
        }
        var outputPoint = e.GetPosition(this);
        var raw = owner.Document.Presentation.ToSource(new Point(outputPoint.X / owner.Zoom, outputPoint.Y / owner.Zoom), owner.Document.ImageWidth, owner.Document.ImageHeight);
        var area = owner.Document.Presentation.SourceArea(owner.Document.ImageWidth, owner.Document.ImageHeight);
        if (!new Rect(area.X, area.Y, area.Width, area.Height).Contains(raw)) return;
        start = current = ImagePoint(outputPoint);
        if (owner.CropMode)
        {
            Select(null);
            gesture = Gesture.Crop;
            cropPreview = null;
        }
        else if (owner.Tool is null)
        {
            var selected = SelectedAnnotation;
            if (selected is not null && ResizeHandle(selected.Bounds).Contains(start))
            { gestureOriginal = selected; gesture = Gesture.Resize; }
            else
            {
                selected = owner.Document.HitTest(start, 4 / owner.Zoom);
                Select(selected?.Id);
                if (selected is null) return;
                if (e.ClickCount >= 2 && selected.Kind == AnnotationKind.Text)
                {
                    var text = owner.PromptText(selected.Text);
                    if (text is not null)
                        CommitImmediate(selected with { Text = text }, selected);
                    e.Handled = true;
                    return;
                }
                gestureOriginal = selected;
                gesture = Gesture.Move;
            }
            preview = gestureOriginal;
        }
        else if (owner.Tool == AnnotationKind.Text)
        {
            var text = owner.PromptText(string.Empty);
            if (text is not null)
            {
                var item = owner.NewAnnotation(AnnotationKind.Text,
                    new AnnotationRect(start.X, start.Y, Math.Min(320, owner.Document.ImageWidth), 1)) with { Text = text };
                CommitImmediate(item);
            }
            e.Handled = true;
            return;
        }
        else if (owner.Tool == AnnotationKind.Number)
        {
            var next = owner.Document.NextNumber();
            var item = owner.NewAnnotation(AnnotationKind.Number, AtPoint(start, 42, 42)) with { Number = next };
            CommitImmediate(item);
            e.Handled = true;
            return;
        }
        else
        {
            Select(null);
            gesture = Gesture.Draw;
            stroke.Clear();
            stroke.Add(start);
        }
        if (!CaptureMouse()) CancelInteraction();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        current = ImagePoint(e.GetPosition(this));
        if (gesture == Gesture.None)
        {
            if (owner.Tool is null) Cursor = SelectedAnnotation is { } selected && ResizeHandle(selected.Bounds).Contains(current) ? Cursors.SizeNWSE : Cursors.Arrow;
            return;
        }
        if (gesture == Gesture.Crop)
        {
            cropPreview = new AnnotationRect(Math.Min(start.X, current.X), Math.Min(start.Y, current.Y),
                Math.Max(1, Math.Abs(current.X - start.X)), Math.Max(1, Math.Abs(current.Y - start.Y)));
        }
        else if (gesture == Gesture.Draw)
        {
            if (owner.Tool is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge && (current - stroke[^1]).Length >= .5)
            {
                if (stroke.Count < AnnotationDocument.MaximumPointsPerObject) stroke.Add(current);
                else owner.ShowMessage("单笔达到 8192 点上限；松开鼠标后可继续画下一笔。");
            }
            preview = BuildDrawing();
        }
        else if (gestureOriginal is { } original)
        {
            var delta = current - start;
            var bounds = original.Bounds;
            if (gesture == Gesture.Move)
                preview = original with { Bounds = bounds with
                {
                    X = Math.Clamp(bounds.X + delta.X, 0, owner.Document.ImageWidth - bounds.Width),
                    Y = Math.Clamp(bounds.Y + delta.Y, 0, owner.Document.ImageHeight - bounds.Height)
                } };
            else
            {
                var height = Math.Clamp(bounds.Height + delta.Y, 1, owner.Document.ImageHeight - bounds.Y);
                preview = original with
                {
                    Bounds = bounds with { Width = Math.Clamp(bounds.Width + delta.X, 1, owner.Document.ImageWidth - bounds.X), Height = height },
                    FontSize = original.Kind is AnnotationKind.Text or AnnotationKind.Number ? Math.Clamp(original.FontSize * height / bounds.Height, 6, 200) : original.FontSize
                };
            }
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (gesture == Gesture.None) return;
        CompleteInteraction();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (gesture != Gesture.None) CompleteInteraction();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (NudgeSelection(e.Key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) e.Handled = true;
    }

    internal bool NudgeSelection(Key key, bool resize)
    {
        if (SelectedAnnotation is not { } selected || gesture != Gesture.None || pendingCommit != Gesture.None) return false;
        var delta = key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if (delta == (0, 0)) return false;
        var inverse = owner.Document.Presentation.SourceToOutput(owner.Document.ImageWidth, owner.Document.ImageHeight);
        inverse.Invert();
        var sourceDelta = inverse.Transform(new Vector(delta.Item1, delta.Item2));
        var bounds = selected.Bounds;
        var changed = resize
            ? bounds with { Width = Math.Clamp(bounds.Width + sourceDelta.X, 1, owner.Document.ImageWidth - bounds.X), Height = Math.Clamp(bounds.Height + sourceDelta.Y, 1, owner.Document.ImageHeight - bounds.Y) }
            : bounds with { X = Math.Clamp(bounds.X + sourceDelta.X, 0, owner.Document.ImageWidth - bounds.Width), Y = Math.Clamp(bounds.Y + sourceDelta.Y, 0, owner.Document.ImageHeight - bounds.Height) };
        owner.ChangeDocument(() => owner.Document.Replace(AnnotationLayout.FitText(selected with { Bounds = changed }, owner.Document.ImageWidth, owner.Document.ImageHeight, owner.Document.Presentation.Crop)));
        return true;
    }

    public bool CompleteInteraction()
    {
        var completing = pendingCommit != Gesture.None ? pendingCommit : gesture;
        var item = preview;
        var crop = cropPreview;
        gesture = Gesture.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (completing == Gesture.Crop && crop is { } selection)
        {
            var left = Math.Clamp((int)Math.Floor(selection.X), 0, owner.Document.ImageWidth - 1);
            var top = Math.Clamp((int)Math.Floor(selection.Y), 0, owner.Document.ImageHeight - 1);
            var right = Math.Clamp((int)Math.Ceiling(selection.Right), left + 1, owner.Document.ImageWidth);
            var bottom = Math.Clamp((int)Math.Ceiling(selection.Bottom), top + 1, owner.Document.ImageHeight);
            if (!owner.ChangeDocument(() => owner.Document.Crop(new ImageCrop(left, top, right - left, bottom - top))))
            { pendingCommit = Gesture.Crop; return false; }
            pendingCommit = Gesture.None;
            cropPreview = null;
            owner.CropMode = false;
            Select(null);
        }
        if (item is not null)
        {
            var accepted = owner.ChangeDocument(() =>
            {
                var fitted = AnnotationLayout.FitText(item, owner.Document.ImageWidth, owner.Document.ImageHeight, owner.Document.Presentation.Crop);
                if (completing == Gesture.Draw) owner.Document.Add(fitted);
                else if (completing is Gesture.Move or Gesture.Resize) owner.Document.Replace(fitted);
            });
            if (!accepted)
            {
                pendingCommit = completing;
                owner.ShowMessage($"标注未提交：{owner.LastEditError} 可撤销以腾出空间后重试导出，或按 Esc 放弃当前标注。");
                InvalidateVisual();
                return false;
            }
            pendingCommit = Gesture.None;
            preview = null;
            gestureOriginal = null;
            Select(item.Id);
        }
        InvalidateVisual();
        return true;
    }

    public bool CancelInteraction(bool discardUncommitted = false)
    {
        if (pendingCommit != Gesture.None && !discardUncommitted) return false;
        gesture = Gesture.None;
        pendingCommit = Gesture.None;
        preview = null;
        cropPreview = null;
        gestureOriginal = null;
        stroke.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
        return true;
    }

    private void CommitImmediate(AnnotationObject item, AnnotationObject? replaced = null)
    {
        gesture = replaced is null ? Gesture.Draw : Gesture.Move;
        preview = item;
        gestureOriginal = replaced;
        CompleteInteraction();
    }

    private AnnotationObject? BuildDrawing()
    {
        if (owner.Tool is not { } kind) return null;
        IReadOnlyList<Point> points = kind is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge ? stroke : [start, current];
        if (points.Count < 2 || (kind is not (AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge) && (current - start).Length < 1)) return null;
        var left = Math.Min(points.Min(x => x.X), owner.Document.ImageWidth - 1);
        var top = Math.Min(points.Min(x => x.Y), owner.Document.ImageHeight - 1);
        var width = Math.Max(1, points.Max(x => x.X) - left);
        var height = Math.Max(1, points.Max(x => x.Y) - top);
        var bounds = new AnnotationRect(left, top, Math.Min(width, owner.Document.ImageWidth - left), Math.Min(height, owner.Document.ImageHeight - top));
        var annotation = owner.NewAnnotation(kind, bounds);
        if (kind is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge or AnnotationKind.Line or AnnotationKind.Arrow)
            annotation = annotation with { Points = points.Select(x => new AnnotationPoint(Math.Clamp((x.X - left) / bounds.Width, 0, 1), Math.Clamp((x.Y - top) / bounds.Height, 0, 1))).ToArray() };
        return annotation;
    }

    private Point ImagePoint(Point point)
    {
        var source = owner.Document.Presentation.ToSource(new Point(point.X / owner.Zoom, point.Y / owner.Zoom), owner.Document.ImageWidth, owner.Document.ImageHeight);
        var crop = owner.Document.Presentation.SourceArea(owner.Document.ImageWidth, owner.Document.ImageHeight);
        return new Point(Math.Clamp(source.X, crop.X, crop.X + crop.Width), Math.Clamp(source.Y, crop.Y, crop.Y + crop.Height));
    }
    private AnnotationRect AtPoint(Point point, double width, double height)
    {
        var area = owner.Document.Presentation.SourceArea(owner.Document.ImageWidth, owner.Document.ImageHeight);
        width = Math.Min(width, area.Width); height = Math.Min(height, area.Height);
        var left = Math.Clamp(point.X, area.X, area.X + area.Width - width);
        var top = Math.Clamp(point.Y, area.Y, area.Y + area.Height - height);
        return new AnnotationRect(left, top, width, height);
    }
    private Rect ResizeHandle(AnnotationRect bounds)
    {
        var size = 10 / owner.Zoom;
        return new Rect(Math.Max(0, bounds.Right - size), Math.Max(0, bounds.Bottom - size), size, size);
    }
}
