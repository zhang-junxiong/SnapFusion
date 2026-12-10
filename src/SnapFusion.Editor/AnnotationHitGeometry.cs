using System.Windows;

namespace SnapFusion.Editor;

/// <summary>Picking and drawing use the same source-pixel coordinates and arrowhead.</summary>
public static class AnnotationHitGeometry
{
    public static AnnotationObject? Topmost(IReadOnlyList<AnnotationObject> items, Point point, double slop)
    {
        for (int i = items.Count - 1; i >= 0; i--)
            if (Contains(items[i], point, slop)) return items[i];
        return null;
    }

    private static bool Contains(AnnotationObject item, Point p, double slop)
    {
        var b = item.Bounds;
        bool path = item.Kind is AnnotationKind.Line or AnnotationKind.Arrow or AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge;
        double reach = slop + (path ? item.StrokeWidth * .5 : 0);
        // A horizontal arrow's filled head extends above and below its otherwise narrow bounds.
        double margin = item.Kind == AnnotationKind.Arrow ? Math.Max(reach, slop + .45 * Math.Max(10, 4 * item.StrokeWidth)) : reach;
        if (p.X < b.X - margin || p.X > b.Right + margin || p.Y < b.Y - margin || p.Y > b.Bottom + margin) return false;
        if (!path) return true; // Existing area-picking behaviour for shapes, text and privacy blocks.

        if (item.Kind is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge)
        {
            if (item.Points.Count == 0) return false;
            var previous = PointAt(item, item.Points[0]);
            for (int i = 1; i < item.Points.Count; i++)
            {
                var next = PointAt(item, item.Points[i]);
                if (NearSegment(p, previous, next, reach)) return true;
                previous = next;
            }
            return false;
        }

        var start = PointAt(item, item.Points.Count >= 2 ? item.Points[0] : new(0, 0));
        var end = PointAt(item, item.Points.Count >= 2 ? item.Points[^1] : new(1, 1));
        if (NearSegment(p, start, end, reach)) return true;
        if (item.Kind != AnnotationKind.Arrow || !TryArrowHead(start, end, item.StrokeWidth, out var left, out var right)) return false;
        double a = Vector.CrossProduct(left - end, p - end), c = Vector.CrossProduct(right - left, p - left),
            d = Vector.CrossProduct(end - right, p - right);
        return (a >= 0 && c >= 0 && d >= 0) || (a <= 0 && c <= 0 && d <= 0) ||
            NearSegment(p, end, left, slop) || NearSegment(p, left, right, slop) || NearSegment(p, right, end, slop);
    }

    private static bool NearSegment(Point p, Point a, Point b, double radius)
    {
        Vector delta = b - a, fromA = p - a;
        double lengthSquared = delta.LengthSquared;
        double t = lengthSquared == 0 ? 0 : Math.Clamp(Vector.Multiply(fromA, delta) / lengthSquared, 0, 1);
        return (fromA - t * delta).LengthSquared <= radius * radius;
    }

    internal static Point PointAt(AnnotationObject item, AnnotationPoint point) =>
        new(item.Bounds.X + item.Bounds.Width * point.X, item.Bounds.Y + item.Bounds.Height * point.Y);

    internal static bool TryArrowHead(Point start, Point end, double thickness, out Point left, out Point right)
    {
        var direction = end - start;
        double size = direction.Length;
        if (size < .001) { left = right = end; return false; }
        var length = Math.Min(size * .5, Math.Max(10, thickness * 4));
        direction /= size;
        var rear = end - direction * length;
        var wing = new Vector(-direction.Y, direction.X) * (length * .45);
        left = rear + wing;
        right = rear - wing;
        return true;
    }
}
