using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Capture;

/// <summary>All editing uses physical pixel boundaries; the right and bottom edges are exclusive.</summary>
public sealed class SelectionModel
{
    private PixelPoint anchor;

    public SelectionModel(PixelRect desktopBounds, int aspectWidth = 1, int aspectHeight = 1)
    {
        if (desktopBounds.IsEmpty) throw new ArgumentException("Selection bounds cannot be empty.", nameof(desktopBounds));
        if (aspectWidth is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(aspectWidth));
        if (aspectHeight is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(aspectHeight));
        Bounds = desktopBounds;
        AspectWidth = aspectWidth;
        AspectHeight = aspectHeight;
    }

    public PixelRect Bounds { get; }
    public int AspectWidth { get; }
    public int AspectHeight { get; }
    public PixelRect? Selection { get; private set; }
    public bool IsDragging { get; private set; }

    public void BeginDrag(PixelPoint point)
    {
        anchor = ClampBoundary(point);
        Selection = new PixelRect(anchor.X, anchor.Y, 0, 0);
        IsDragging = true;
    }

    public void UpdateDrag(PixelPoint point, bool constrainAspectRatio = false)
    {
        if (!IsDragging) return;
        point = ClampBoundary(point);
        if (constrainAspectRatio)
        {
            var dx = (long)point.X - anchor.X;
            var dy = (long)point.Y - anchor.Y;
            var directionX = dx < 0 ? -1 : 1;
            var directionY = dy < 0 ? -1 : 1;
            var availableX = directionX < 0 ? (long)anchor.X - Bounds.X : (long)Bounds.Right - anchor.X;
            var availableY = directionY < 0 ? (long)anchor.Y - Bounds.Y : (long)Bounds.Bottom - anchor.Y;
            double requested = Math.Max(Math.Abs(dx) / (double)AspectWidth, Math.Abs(dy) / (double)AspectHeight);
            double scale = Math.Min(requested, Math.Min(availableX / (double)AspectWidth, availableY / (double)AspectHeight));
            // Raster boundaries are whole pixels. Round each extent once; do not accumulate
            // error between pointer moves or force large integer multiples of a custom ratio.
            long width = scale == 0 ? 0 : Math.Min(availableX, Math.Max(1, (long)Math.Round(AspectWidth * scale, MidpointRounding.AwayFromZero)));
            long height = scale == 0 ? 0 : Math.Min(availableY, Math.Max(1, (long)Math.Round(AspectHeight * scale, MidpointRounding.AwayFromZero)));
            point = new PixelPoint(checked((int)(anchor.X + directionX * width)), checked((int)(anchor.Y + directionY * height)));
        }
        Selection = PixelRect.FromPoints(anchor, point);
    }

    public void EndDrag()
    {
        IsDragging = false;
        if (Selection is { IsEmpty: true }) Selection = null;
    }

    public void Select(PixelRect rectangle)
    {
        IsDragging = false;
        var clipped = rectangle.Intersect(Bounds);
        Selection = clipped.IsEmpty ? null : clipped;
    }

    public void Move(int dx, int dy)
    {
        if (IsDragging || Selection is not { } selection) return;
        var x = (int)Math.Clamp((long)selection.X + dx, Bounds.X, Bounds.Right - selection.Width);
        var y = (int)Math.Clamp((long)selection.Y + dy, Bounds.Y, Bounds.Bottom - selection.Height);
        Selection = new PixelRect(x, y, selection.Width, selection.Height);
    }

    public void Resize(int widthDelta, int heightDelta)
    {
        if (IsDragging || Selection is not { } selection) return;
        var width = (int)Math.Clamp((long)selection.Width + widthDelta, 1, Bounds.Right - selection.X);
        var height = (int)Math.Clamp((long)selection.Height + heightDelta, 1, Bounds.Bottom - selection.Y);
        Selection = new PixelRect(selection.X, selection.Y, width, height);
    }

    public void Clear()
    {
        IsDragging = false;
        Selection = null;
    }

    private PixelPoint ClampBoundary(PixelPoint point) =>
        new(Math.Clamp(point.X, Bounds.X, Bounds.Right), Math.Clamp(point.Y, Bounds.Y, Bounds.Bottom));
}
