namespace SnapFusion.Core.Geometry;

/// <summary>A physical-pixel rectangle. Right and Bottom are exclusive.</summary>
public readonly record struct PixelRect
{
    public PixelRect(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _ = checked(x + width);
        _ = checked(y + height);
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public PixelPoint Origin => new(X, Y);
    public bool IsEmpty => Width == 0 || Height == 0;

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, checked(right - left), checked(bottom - top));

    public static PixelRect FromPoints(PixelPoint first, PixelPoint second) =>
        FromEdges(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
            Math.Max(first.X, second.X), Math.Max(first.Y, second.Y));

    public bool Contains(PixelPoint point) =>
        point.X >= X && point.Y >= Y && point.X < Right && point.Y < Bottom;

    public bool Contains(PixelRect other) =>
        other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    public PixelRect Intersect(PixelRect other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top
            ? new PixelRect(left, top, 0, 0)
            : FromEdges(left, top, right, bottom);
    }

    /// <summary>Move inside bounds, reducing dimensions only if too large to fit.</summary>
    public PixelRect ClampInside(PixelRect bounds)
    {
        var width = Math.Min(Width, bounds.Width);
        var height = Math.Min(Height, bounds.Height);
        return new PixelRect(Math.Clamp(X, bounds.X, bounds.Right - width),
            Math.Clamp(Y, bounds.Y, bounds.Bottom - height), width, height);
    }
}
