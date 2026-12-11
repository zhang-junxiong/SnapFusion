using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

/// <summary>Draw frozen desktop pixels outside the protected annotation backing.</summary>
internal sealed class FrozenRangePreview : FrameworkElement
{
    private const int TileSize = 256;
    private const int VisibleTileLimit = 48;
    private const int CacheLimit = 64; // 16 MiB tile cache; the retained drawing also holds its visible tiles.
    private readonly Dictionary<(int X, int Y, int Step), (BitmapSource Bitmap, long Use)> tiles = [];
    private long clock;
    private byte[]? scratch;
    private CaptureFrame? frame;
    private PixelRect output, backing;
    private double scale = 1;
    private bool fullResolution;

    internal FrozenRangePreview()
    {
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    internal void ShowRange(CaptureFrame source, PixelRect range, PixelRect protectedBacking, PixelPoint windowOrigin,
        double dpiScale, bool fullResolution = false)
    {
        bool sourceChanged = !ReferenceEquals(frame, source) || backing != protectedBacking;
        if (sourceChanged)
        {
            tiles.Clear();
            frame = source;
        }
        bool redraw = sourceChanged || range != output || scale != dpiScale || Visibility != Visibility.Visible ||
            this.fullResolution != fullResolution;
        output = range;
        backing = protectedBacking;
        scale = dpiScale;
        this.fullResolution = fullResolution;
        Width = range.Width / scale;
        Height = range.Height / scale;
        Canvas.SetLeft(this, (range.X - windowOrigin.X) / scale);
        Canvas.SetTop(this, (range.Y - windowOrigin.Y) / scale);
        Visibility = Visibility.Visible;
        if (redraw) InvalidateVisual();
    }

    internal void ClearRange()
    {
        if (Visibility == Visibility.Collapsed) return;
        Visibility = Visibility.Collapsed;
        // Release cached source pixels when the frozen background is no longer needed.
        frame = null;
        tiles.Clear();
        scratch = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (frame is null || output.IsEmpty) return;
        Rect Local(PixelRect r) => new((r.X - output.X) / scale, (r.Y - output.Y) / scale, r.Width / scale, r.Height / scale);
        var visible = new RectangleGeometry(Local(output));
        var covered = output.Intersect(backing);
        Geometry clip = covered.IsEmpty ? visible : new CombinedGeometry(GeometryCombineMode.Exclude, visible, new RectangleGeometry(Local(covered)));
        clip.Freeze();
        // Never paint unmasked source pixels within the current backing, even if its
        // overlay is temporarily unavailable. This also protects mosaics after undo/redo.
        context.PushClip(clip);
        context.DrawRectangle(Brushes.DarkSlateGray, null, visible.Rect);
        int step = 1;
        while (!fullResolution && VisitTiles(step, false) > VisibleTileLimit) step *= 2;
        VisitTiles(step, true);
        context.Pop();

        int VisitTiles(int sampling, bool draw)
        {
            int side = checked(TileSize * sampling);
            int count = 0;
            for (int y = (output.Y - frame.Origin.Y) / side; y <= (output.Bottom - 1 - frame.Origin.Y) / side; y++)
            for (int x = (output.X - frame.Origin.X) / side; x <= (output.Right - 1 - frame.Origin.X) / side; x++)
            {
                int sx = x * side, sy = y * side;
                var physical = new PixelRect(frame.Origin.X + sx, frame.Origin.Y + sy,
                    Math.Min(side, frame.Width - sx), Math.Min(side, frame.Height - sy));
                if (backing.Contains(physical.Intersect(output))) continue;
                if (++count > VisibleTileLimit && !draw) return count;
                if (draw)
                {
                    var bitmap = GetTile(frame, sx, sy, physical.Width, physical.Height, sampling);
                    // The last sampled pixel on each axis can straddle the edge of the
                    // source; the output clip cuts it off without stretching the tile.
                    var rect = Local(physical);
                    context.DrawImage(bitmap, new Rect(rect.Location, new Size(bitmap.PixelWidth * sampling / scale,
                        bitmap.PixelHeight * sampling / scale)));
                }
            }
            return count;
        }
    }

    private BitmapSource GetTile(CaptureFrame source, int sx, int sy, int width, int height, int step)
    {
        var key = (sx, sy, step);
        if (tiles.TryGetValue(key, out var entry))
        {
            tiles[key] = (entry.Bitmap, ++clock);
            return entry.Bitmap;
        }
        if (tiles.Count == CacheLimit) tiles.Remove(tiles.MinBy(pair => pair.Value.Use).Key);
        int w = (width + step - 1) / step, h = (height + step - 1) / step, stride = w * 4;
        scratch ??= new byte[TileSize * TileSize * 4];
        for (int y = 0; y < h; y++)
        {
            int row = (sy + y * step) * source.Stride + sx * 4;
            if (step == 1) Buffer.BlockCopy(source.Bgra32, row, scratch, y * stride, stride);
            else for (int x = 0; x < w; x++)
                source.Bgra32.AsSpan(row + x * step * 4, 4).CopyTo(scratch.AsSpan(y * stride + x * 4, 4));
        }
        // The clip alone is insufficient with fractional DPI or downsampling: a sample
        // taken from a masked source pixel could spill onto its uncovered neighbour. Keep
        // the actual protected colours out of the WPF bitmap (and its filters) entirely.
        var tile = new PixelRect(source.Origin.X + sx, source.Origin.Y + sy, width, height);
        PixelRect masked = backing.Intersect(tile);
        if (!masked.IsEmpty)
        {
            int left = (masked.X - tile.X + step - 1) / step;
            int right = (masked.Right - tile.X + step - 1) / step;
            int top = (masked.Y - tile.Y + step - 1) / step;
            int bottom = (masked.Bottom - tile.Y + step - 1) / step;
            for (int y = top; y < bottom; y++) Array.Clear(scratch, y * stride + left * 4, (right - left) * 4);
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, scratch, stride);
        result.Freeze();
        tiles[key] = (result, ++clock);
        return result;
    }
}
