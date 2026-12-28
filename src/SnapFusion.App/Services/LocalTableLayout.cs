using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

/// <summary>Rows and columns in coordinates of the composed image given to OCR.</summary>
internal sealed partial class LocalTableLayout
{
    internal int[] X { get; }
    internal int[] Y { get; }
    internal string[,] Cells { get; }
    private bool hasRuledGrid;
    internal bool NeedsReview { get; private set; }

    private LocalTableLayout(int[] x, int[] y)
    {
        X = x;
        Y = y;
        Cells = new string[y.Length - 1, x.Length - 1];
    }

    internal static LocalTableLayout Read(BitmapSource bitmap, IReadOnlyList<RecognitionItem> items, CancellationToken token)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var blocks = items.Where(b => b.Bounds is { Width: > 0, Height: > 0 }).ToArray();
        if (blocks.Length == 0) throw new InvalidOperationException("未识别到可定位的表格文字，请缩小选区或提高文字清晰度。");
        var source = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        int[] sx = new int[width], sy = new int[height];
        try
        {
            source.CopyPixels(pixels, stride, 0);
            for (int y = 2; y < height - 2; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 2; x < width - 2; x++)
                {
                    int p = y * stride + 4 * x;
                    int luma = Light(p);
                    // A narrow rule contrasts with its surroundings in both directions.
                    if (Rule(luma, Light(p - 8), Light(p + 8))) sx[x]++;
                    if (Rule(luma, Light(p - 2 * stride), Light(p + 2 * stride))) sy[y]++;
                }
            }
        }
        finally { Array.Clear(pixels); }
        return Arrange(width, height, blocks, Rules(sx, height), Rules(sy, width));

        int Light(int p) => (pixels[p] + 2 * pixels[p + 1] + pixels[p + 2]) / 4;
        static bool Rule(int value, int before, int after) =>
            (before - value >= 18 && after - value >= 18) || (value - before >= 18 && value - after >= 18);
    }

    private static List<int> Rules(int[] scores, int span)
    {
        List<int> rules = [];
        for (int i = 0; i < scores.Length; i++)
        {
            if (scores[i] < Math.Max(6, span * .50)) continue;
            int start = i;
            while (i + 1 < scores.Length && scores[i + 1] >= Math.Max(6, span * .50)) i++;
            rules.Add((start + i) / 2);
        }
        return rules;
    }

    internal static LocalTableLayout Arrange(int width, int height, IReadOnlyList<RecognitionItem> blocks,
        IReadOnlyList<int> vertical, IReadOnlyList<int> horizontal)
    {
        var boxes = blocks.Select(b => b.Bounds!.Value).ToArray();
        int typicalHeight = boxes.Select(b => b.Height).Order().ElementAt(boxes.Length / 2);
        var y = Edges(height, horizontal, boxes, false, typicalHeight);
        var x = Edges(width, vertical, boxes, true, typicalHeight, y);
        if (x.Length > 129 || y.Length > 1025 || (long)(x.Length - 1) * (y.Length - 1) > 20000)
            throw new InvalidOperationException("识别到的表格过大，请分段框选。");
        var table = new LocalTableLayout(x, y) { hasRuledGrid = vertical.Count >= 2 && horizontal.Count >= 2 };
        foreach (var block in blocks.OrderBy(b => b.Bounds!.Value.Y).ThenBy(b => b.Bounds!.Value.X))
        {
            var b = block.Bounds!.Value;
            int row = table.RowAt(b.Y + b.Height / 2);
            int tolerance = Math.Max(4, Math.Min(b.Height / 4, b.Width / 2));
            int leftCol = table.ColumnAt(b.X + tolerance);
            int rightCol = table.ColumnAt(b.X + b.Width - 1 - tolerance);
            int col = leftCol == rightCol ? table.ColumnAt(b.X + b.Width / 2) : leftCol;
            string previous = table.Cells[row, col] ?? "";
            table.Cells[row, col] = previous.Length == 0 ? block.Text : previous + " " + block.Text;
            if (leftCol != rightCol) table.NeedsReview = true;
        }
        return table;
    }

    private static int[] Edges(int extent, IReadOnlyList<int> rules, Int32Rect[] boxes, bool across, int typicalHeight,
        int[]? rowEdges = null)
    {
        var inside = rules.Where(v => v >= 5 && v <= extent - 5).Order().ToList();
        if (inside.Count > 0)
        {
            // Preserve empty interior rows/columns, trimming only bands outside an observed table border.
            int first = across ? boxes.Min(b => b.X) : boxes.Min(b => b.Y);
            int last = across ? boxes.Max(b => b.X + b.Width) : boxes.Max(b => b.Y + b.Height);
            int overhang = Math.Clamp(typicalHeight / 3, 4, 10);
            if (inside[0] > first + overhang) inside.Insert(0, 0);
            if (inside[^1] < last - overhang) inside.Add(extent);
            if (inside.Count >= 2) return inside.ToArray();
        }

        if (across)
        {
            // A right-aligned column has many different left edges. Learn the actual
            // inter-column gaps from complete rows instead of promoting those edges to columns.
            var rows = boxes.GroupBy(b => IndexOf(rowEdges!, b.Y + b.Height / 2))
                .Select(row => row.OrderBy(b => b.X).ToArray()).ToArray();
            int columnCount = rows.Max(row => row.Length);
            var complete = rows.Where(row => row.Length == columnCount).ToArray();
            List<int> boundaries = [0];
            for (int col = 1; col < columnCount; col++)
            {
                int priorRight = complete.Max(row => row[col - 1].X + row[col - 1].Width);
                int nextLeft = complete.Min(row => row[col].X);
                int mid = (priorRight + nextLeft) / 2;
                if (priorRight > nextLeft)
                {
                    var centers = complete.Select(row => (row[col - 1].X + row[col - 1].Width + row[col].X) / 2).Order().ToArray();
                    mid = centers[centers.Length / 2];
                }
                if (mid > boundaries[^1] && mid < extent) boundaries.Add(mid);
            }
            boundaries.Add(extent);
            return boundaries.ToArray();
        }

        var points = boxes.Select(b => b.Y + b.Height / 2).Order().ToArray();
        List<int> anchors = [];
        int tolerance = Math.Max(4, (int)(typicalHeight * .65));
        foreach (int p in points)
            if (anchors.Count == 0 || p - anchors[^1] > tolerance) anchors.Add(p);
        List<int> result = [0];
        for (int i = 1; i < anchors.Count; i++)
        {
            int edge = (anchors[i - 1] + anchors[i]) / 2;
            if (edge > result[^1] && edge < extent) result.Add(edge);
        }
        result.Add(extent);
        return result.ToArray();
    }

    internal int RowAt(int y) => IndexOf(Y, y);
    internal int ColumnAt(int x) => IndexOf(X, x);
    private static int IndexOf(int[] edges, int value)
    {
        int index = Array.BinarySearch(edges, value);
        return Math.Clamp(index >= 0 ? index : ~index - 1, 0, edges.Length - 2);
    }

    internal static string ToTsv(IEnumerable<IEnumerable<string>> rows, bool identifiersAsText = false) =>
        string.Join(Environment.NewLine, rows.Select(row => string.Join("\t", row.Select(cell =>
        {
            string safe = ScreenshotAiFormat.SafeCell(cell);
            return identifiersAsText && safe.Length > 1 && (safe[0] == '0' || safe.Length > 15) &&
                safe.All(char.IsAsciiDigit) ? "'" + safe : safe;
        }))));
}
