using System.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

public sealed partial class QuickEditWindow
{
    private static PixelRect ToolbarAvailableArea(PixelRect work, int margin)
    {
        margin = Math.Clamp(margin, 0, Math.Min(work.Width, work.Height) / 4);
        return new(work.X + margin, work.Y + margin, Math.Max(1, work.Width - margin * 2),
            Math.Max(1, work.Height - margin * 2));
    }

    internal static PixelRect CalculateToolbarBounds(PixelRect selection, PixelRect workArea, int width,
        int height, int gap, int margin, bool preferAbove = false)
    {
        var image = ScreenRect(selection);
        var placed = PlaceAdjacent(image, image, ScreenRect(ToolbarAvailableArea(workArea, margin)),
            width, height, gap, preferAbove, alignRight: true);
        return new((int)placed.X, (int)placed.Y, (int)placed.Width, (int)placed.Height);
    }

    private static Rect ScreenRect(PixelRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    // Try both vertical positions before the sides. If every position overlaps,
    // protect as much of the selection as possible, then the control that opened the menu.
    private static Rect PlaceAdjacent(Rect target, Rect selection, Rect available,
        double width, double height, double gap, bool preferAbove, bool alignRight)
    {
        width = Math.Clamp(width, 1, available.Width);
        height = Math.Clamp(height, 1, available.Height);
        double x = alignRight ? target.Right - width : target.X;
        double above = target.Y - height - gap, below = target.Bottom + gap;
        Span<Point> origins =
        [
            new(x, preferAbove ? above : below), new(x, preferAbove ? below : above),
            new(target.Right + gap, target.Y), new(target.X - width - gap, target.Y)
        ];
        Rect best = default;
        double bestSelectionOverlap = double.PositiveInfinity, bestTargetOverlap = double.PositiveInfinity;
        for (int i = 0; i < origins.Length; i++)
        {
            var origin = origins[i];
            var candidate = new Rect(Math.Clamp(origin.X, available.X, available.Right - width),
                Math.Clamp(origin.Y, available.Y, available.Bottom - height), width, height);
            double selectionOverlap = Area(Rect.Intersect(candidate, selection));
            double targetOverlap = Area(Rect.Intersect(candidate, target));
            // Sliding along an edge is fine. Clamping on the placement axis can
            // move a nominally lower toolbar above a tiny selection in the margin.
            bool fitsOnSide = i < 2 ? candidate.Y == origin.Y : candidate.X == origin.X;
            if (fitsOnSide && selectionOverlap == 0 && targetOverlap == 0) return candidate;
            if (selectionOverlap < bestSelectionOverlap ||
                (selectionOverlap == bestSelectionOverlap && targetOverlap < bestTargetOverlap))
            {
                best = candidate;
                bestSelectionOverlap = selectionOverlap;
                bestTargetOverlap = targetOverlap;
            }
        }
        return best;

        static double Area(Rect rect) => rect.IsEmpty ? 0 : rect.Width * rect.Height;
    }
}
