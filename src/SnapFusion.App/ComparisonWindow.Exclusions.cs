using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapFusion.Compare;

namespace SnapFusion.App;

internal sealed partial class ComparisonWindow
{
    private readonly CheckBox markExclusion = new() { Content = "框选忽略区域", Margin = new(0, 4, 8, 4) };
    private readonly Canvas regionOverlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly List<ComparisonRegion> ignoredRegions = [];
    private Button clearExclusions = null!;
    private Point? exclusionStart;
    private ComparisonRegion? draftRegion;
    private int exclusionPane;

    private void AddExclusionTools(Panel options)
    {
        var row = new WrapPanel();
        row.Children.Add(markExclusion);
        clearExclusions = Button(row, "清除忽略区域", () =>
        {
            ignoredRegions.Clear();
            return Task.CompletedTask;
        });
        options.Children.Add(row);
        markExclusion.ToolTip = $"在预览中拖出矩形，可标记最多 {ImageRegistration.MaximumIgnoredRegions} 处动态内容。忽略区域只影响差异图和统计，A、B 保留完整图像。";
        markExclusion.Unchecked += (_, _) => CancelExclusionDrag();
    }

    private void ResetPairReview()
    {
        ignoredRegions.Clear();
        markExclusion.IsChecked = false;
        packageNotes = "";
        regionOverlay.Children.Clear();
    }

    // WPF may letterbox the reduced preview. Map pointer positions through the
    // actual displayed rectangle, then through the full-resolution canvas.
    private Rect PreviewBounds()
    {
        if (preview.Source is not BitmapSource image || preview.ActualWidth <= 0 || preview.ActualHeight <= 0)
            return Rect.Empty;
        double scale = Math.Min(preview.ActualWidth / image.PixelWidth, preview.ActualHeight / image.PixelHeight);
        var size = new Size(image.PixelWidth * scale, image.PixelHeight * scale);
        return new Rect(new Point((preview.ActualWidth - size.Width) / 2, (preview.ActualHeight - size.Height) / 2), size);
    }

    internal bool BeginExclusion(Point point)
    {
        Rect bounds = PreviewBounds();
        if (markExclusion.IsChecked != true || !markExclusion.IsEnabled || renderedOptions is null || !bounds.Contains(point)) return false;
        exclusionPane = renderedOptions.Mode == ComparisonMode.SideBySide && point.X >= bounds.X + bounds.Width / 2 ? 1 : 0;
        exclusionStart = point;
        return true;
    }

    private void UpdateExclusion(Point point)
    {
        if (exclusionStart is not { } start || renderedOptions is null || a is null || b is null) return;
        var layout = ImageRegistration.Resolve(a.Width, a.Height, b.Width, b.Height, renderedOptions);
        var bounds = PreviewBounds();
        if (bounds.IsEmpty) return;
        double paneWidth = bounds.Width / (renderedOptions.Mode == ComparisonMode.SideBySide ? 2 : 1);
        double origin = bounds.X + exclusionPane * paneWidth;
        double X(double x) => Math.Clamp((x - origin) / paneWidth * layout.Width, 0, layout.Width);
        double Y(double y) => Math.Clamp((y - bounds.Y) / bounds.Height * layout.Height, 0, layout.Height);
        double x1 = X(start.X), x2 = X(point.X), y1 = Y(start.Y), y2 = Y(point.Y);
        int left = (int)Math.Floor(Math.Min(x1, x2)), top = (int)Math.Floor(Math.Min(y1, y2));
        int right = (int)Math.Ceiling(Math.Max(x1, x2)), bottom = (int)Math.Ceiling(Math.Max(y1, y2));
        draftRegion = x1 != x2 && y1 != y2 ? new(left - layout.AX, top - layout.AY, right - left, bottom - top) : null;
        DrawExclusions();
    }

    internal void EndExclusion(Point point)
    {
        if (exclusionStart is null) return;
        UpdateExclusion(point);
        var region = draftRegion;
        CancelExclusionDrag();
        if (region is null || renderedOptions is null || busyCommand || ignoredRegions.Contains(region.Value) ||
            ignoredRegions.Count >= ImageRegistration.MaximumIgnoredRegions) return;
        ignoredRegions.Add(region.Value);
        if (ignoredRegions.Count == ImageRegistration.MaximumIgnoredRegions) markExclusion.IsChecked = false;
        Schedule();
    }

    private void CancelExclusionDrag()
    {
        if (exclusionStart is null) return;
        exclusionStart = null;
        draftRegion = null;
        if (preview.IsMouseCaptured) preview.ReleaseMouseCapture();
        DrawExclusions();
    }

    private void DrawExclusions()
    {
        regionOverlay.Children.Clear();
        if (renderedOptions is null || metrics is null || a is null || b is null ||
            (ignoredRegions.Count == 0 && draftRegion is null)) return;
        var bounds = PreviewBounds();
        if (bounds.IsEmpty) return;
        var origin = preview.TranslatePoint(bounds.TopLeft, regionOverlay);
        int panes = renderedOptions.Mode == ComparisonMode.SideBySide ? 2 : 1;
        double paneWidth = bounds.Width / panes;
        int ax = -Math.Min(0, metrics.OffsetX), ay = -Math.Min(0, metrics.OffsetY);
        void Draw(ComparisonRegion region)
        {
            var visible = new Rect(region.X + ax, region.Y + ay, region.Width, region.Height);
            visible.Intersect(new Rect(0, 0, metrics.CanvasWidth, metrics.CanvasHeight));
            if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0) return;
            for (int i = 0; i < panes; i++)
            {
                var outline = new Rectangle { Stroke = Brushes.DodgerBlue, StrokeThickness = 2,
                    StrokeDashArray = [4, 2], Width = visible.Width * paneWidth / metrics.CanvasWidth,
                    Height = visible.Height * bounds.Height / metrics.CanvasHeight };
                Canvas.SetLeft(outline, origin.X + i * paneWidth + visible.X * paneWidth / metrics.CanvasWidth);
                Canvas.SetTop(outline, origin.Y + visible.Y * bounds.Height / metrics.CanvasHeight);
                regionOverlay.Children.Add(outline);
            }
        }
        foreach (var region in ignoredRegions) Draw(region);
        if (draftRegion is { } draft) Draw(draft);
    }
}
