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
        lineOverlay.MouseLeftButtonDown += (_, e) => e.Handled = SelectOcrLineAt(e.GetPosition(lineOverlay));
        return new Viewbox { Child = previewPixels, Stretch = Stretch.Uniform, MaxHeight = 360 };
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
