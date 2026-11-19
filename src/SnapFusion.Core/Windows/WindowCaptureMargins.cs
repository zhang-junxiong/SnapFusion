using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Windows;

/// <summary>User-selected physical-pixel margins, not an estimate of a system shadow.</summary>
public readonly record struct WindowCaptureMargins
{
    public const int Maximum = 512;

    public WindowCaptureMargins(int left, int top, int right, int bottom)
    {
        if (left is < 0 or > Maximum || top is < 0 or > Maximum ||
            right is < 0 or > Maximum || bottom is < 0 or > Maximum)
            throw new ArgumentOutOfRangeException(nameof(left), "Window margins must be between 0 and 512 physical pixels.");
        Left = left; Top = top; Right = right; Bottom = bottom;
    }

    public int Left { get; }
    public int Top { get; }
    public int Right { get; }
    public int Bottom { get; }

    /// <summary>Changes output bounds only; candidate hit testing and child clipping remain unchanged.</summary>
    public PixelRect ApplyTo(WindowCandidate candidate, PixelRect frozenBounds)
    {
        var visible = candidate.Bounds.Intersect(frozenBounds);
        if (candidate.IsChild || visible.IsEmpty) return visible;
        // Expand in long before clamping; a valid window can touch either Int32 coordinate limit.
        int left = (int)Math.Max(frozenBounds.X, (long)candidate.Bounds.X - Left);
        int top = (int)Math.Max(frozenBounds.Y, (long)candidate.Bounds.Y - Top);
        int right = (int)Math.Min(frozenBounds.Right, (long)candidate.Bounds.Right + Right);
        int bottom = (int)Math.Min(frozenBounds.Bottom, (long)candidate.Bounds.Bottom + Bottom);
        return PixelRect.FromEdges(left, top, right, bottom);
    }
}
