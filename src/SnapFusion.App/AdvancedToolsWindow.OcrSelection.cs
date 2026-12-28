using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class AdvancedToolsWindow
{
    private sealed record OcrLine(int Start, int Length, Int32Rect Bounds);
    private readonly List<OcrLine> mappedLines = [];
    private readonly Grid previewPixels = new();
    private readonly Canvas lineOverlay = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly CheckBox chooseOcrArea = new() { Content = "框选局部", Margin = new(0, 7, 6, 0) };
    private readonly Button wholeImage = new() { Content = "恢复整图", Padding = new(6, 2, 6, 2) };
    private readonly System.Windows.Shapes.Rectangle areaShape = new()
    {
        Stroke = Brushes.DodgerBlue, Fill = new SolidColorBrush(Color.FromArgb(26, 30, 144, 255)),
        Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private Point? areaOrigin;
    private Int32Rect? ocrRegion;
    private readonly System.Windows.Shapes.Path selectionShape = new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(76, 0, 141, 227)), Stroke = Brushes.DodgerBlue,
        IsHitTestVisible = false
    };

    private Viewbox CreateOcrPreview()
    {
        previewPixels.Children.Add(sourcePreview);
        sourcePreview.Stretch = Stretch.Fill;
        previewPixels.Children.Add(lineOverlay);
        lineOverlay.Children.Add(selectionShape);
        lineOverlay.Children.Add(areaShape);
        chooseOcrArea.Click += (_, _) =>
        {
            if (chooseOcrArea.IsChecked == true) status.Text = "请在左侧图片上拖出要识别的范围。";
            lineOverlay.Cursor = chooseOcrArea.IsChecked == true ? Cursors.Cross : Cursors.Arrow;
        };
        wholeImage.Click += (_, _) => SetOcrRegion(null);
        lineOverlay.MouseLeftButtonDown += (_, e) =>
        {
            Point position = e.GetPosition(lineOverlay);
            if (chooseOcrArea.IsChecked != true) { e.Handled = SelectOcrLineAt(position); return; }
            if (!busy && input is not null && lineOverlay.CaptureMouse()) areaOrigin = position;
            e.Handled = true;
        };
        lineOverlay.MouseMove += (_, e) =>
        {
            if (areaOrigin is { } start && input is not null) DrawArea(ChosenArea(start, e.GetPosition(lineOverlay)));
        };
        lineOverlay.MouseLeftButtonUp += (_, e) =>
        {
            if (areaOrigin is not { } start || input is null) return;
            var box = ChosenArea(start, e.GetPosition(lineOverlay));
            SetOcrRegion(box.Width > 1 && box.Height > 1 ? box : ocrRegion);
            e.Handled = true;
        };
        lineOverlay.LostMouseCapture += (_, _) => { areaOrigin = null; DrawArea(ocrRegion); };
        return new Viewbox { Child = previewPixels, Stretch = Stretch.Uniform, MaxHeight = 360 };
    }

    private Int32Rect ChosenArea(Point start, Point end)
    {
        var box = Rect.Intersect(new Rect(start, end), new Rect(0, 0, previewPixels.Width, previewPixels.Height));
        if (box.IsEmpty) return Int32Rect.Empty;
        int left = (int)Math.Floor(box.Left), top = (int)Math.Floor(box.Top);
        return new(left, top, (int)Math.Ceiling(box.Right) - left, (int)Math.Ceiling(box.Bottom) - top);
    }

    private void DrawArea(Int32Rect? value)
    {
        if (value is not { } area) { areaShape.Visibility = Visibility.Collapsed; return; }
        Canvas.SetLeft(areaShape, area.X); Canvas.SetTop(areaShape, area.Y);
        areaShape.Width = area.Width; areaShape.Height = area.Height;
        areaShape.StrokeThickness = Math.Max(1, Math.Max(previewPixels.Width, previewPixels.Height) / 240);
        areaShape.Visibility = Visibility.Visible;
    }

    internal void SetOcrRegion(Int32Rect? area)
    {
        areaOrigin = null;
        if (lineOverlay.IsMouseCaptured) lineOverlay.ReleaseMouseCapture();
        chooseOcrArea.IsChecked = false;
        if (ocrRegion == area) { DrawArea(ocrRegion); return; }
        ocrRegion = area;
        DrawArea(area); ocrText.Clear(); ClearOcrSelection();
        status.Text = area is { } box ? $"局部 {box.Width} × {box.Height} 像素，请点击开始文字识别。" : "已恢复整图识别。";
        UpdateControls();
    }

    internal bool SelectOcrLineAt(Point point)
    {
        foreach (var line in mappedLines)
        {
            var bounds = line.Bounds;
            if (point.X < bounds.X || point.Y < bounds.Y || point.X >= bounds.X + bounds.Width || point.Y >= bounds.Y + bounds.Height) continue;
            ocrText.Focus();
            ocrText.Select(line.Start, line.Length);
            int displayLine = ocrText.GetLineIndexFromCharacterIndex(line.Start);
            if (displayLine >= 0) ocrText.ScrollToLine(displayLine);
            return true;
        }
        return false;
    }

    private void SetOcrSelection(IReadOnlyList<RecognitionItem> items)
    {
        mappedLines.Clear();
        int offset = 0;
        foreach (var item in items)
        {
            if (item.Bounds is { Width: > 0, Height: > 0 } bounds)
                mappedLines.Add(new OcrLine(offset, item.Text.Length, bounds));
            offset += item.Text.Length + Environment.NewLine.Length;
        }
        lineOverlay.Cursor = mappedLines.Count == 0 ? Cursors.Arrow : Cursors.IBeam;
        DrawOcrSelection();
    }

    private void DrawOcrSelection()
    {
        int start = ocrText.SelectionStart, end = start + ocrText.SelectionLength;
        var geometry = new GeometryGroup();
        foreach (var line in mappedLines)
        {
            if (end == start ? start < line.Start || start > line.Start + line.Length : end <= line.Start || start >= line.Start + line.Length) continue;
            var b = line.Bounds;
            geometry.Children.Add(new RectangleGeometry(new Rect(b.X, b.Y, b.Width, b.Height)));
        }
        geometry.Freeze();
        selectionShape.Data = geometry;
    }

    private void ClearOcrSelection()
    {
        mappedLines.Clear();
        selectionShape.Data = null;
        lineOverlay.Cursor = Cursors.Arrow;
    }
}
