using System.Globalization;
using System.Windows;

namespace SnapFusion.App.Services;

// Offsets always refer to the original string. Never split a surrogate pair or a combining sequence.
internal readonly record struct RecognitionRun(int Line, int Start, int End, string Text, Int32Rect? Bounds)
{
    internal static RecognitionRun[] Between(IReadOnlyList<RecognitionItem> items, int first, int last,
        double? startX = null, double? endX = null)
    {
        if (first > last || first == last && startX > endX)
        {
            (first, last) = (last, first);
            (startX, endX) = (endX, startX);
        }
        var runs = new RecognitionRun[last - first + 1];
        for (int i = first; i <= last; i++)
        {
            var item = items[i];
            int start = 0, end = item.Text.Length;
            var bounds = item.Bounds;
            if (bounds is { } b && (i == first && startX.HasValue || i == last && endX.HasValue) &&
                item.CharacterEdges is { Length: > 1 } edges && edges[0] == 0 && edges[^1] == b.Width)
            {
                var starts = StringInfo.ParseCombiningCharacters(item.Text);
                if (edges.Length == starts.Length + 1)
                {
                    int left = i == first && startX is { } x1 ? Hit(edges, x1 - b.X) : 0;
                    int right = i == last && endX is { } x2 ? Hit(edges, x2 - b.X) + 1 : starts.Length;
                    if (left < right && edges[left] >= 0 && edges[right] <= b.Width && edges[right] > edges[left])
                    {
                        start = starts[left];
                        end = right == starts.Length ? item.Text.Length : starts[right];
                        bounds = new Int32Rect(b.X + edges[left], b.Y, edges[right] - edges[left], b.Height);
                    }
                }
            }
            runs[i - first] = new(i, start, end, item.Text[start..end], bounds);
        }
        return runs;
    }

    private static int Hit(int[] edges, double x)
    {
        int i = Array.BinarySearch(edges, (int)Math.Floor(x));
        return Math.Clamp(i < 0 ? ~i - 1 : i, 0, edges.Length - 2);
    }
}
