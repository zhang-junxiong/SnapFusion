using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

internal sealed partial class LocalTableLayout
{
    private sealed record GridCell(int Row, int Col, int LastColumn, Int32Rect Bounds);
    private sealed record CellStrip(BitmapSource Image, List<(GridCell Cell, int Start, int End)> Bands);

    internal static async Task<LocalTableLayout> ReadAsync(BitmapSource image, IReadOnlyList<RecognitionItem> firstRead,
        Func<BitmapSource, CancellationToken, Task<IReadOnlyList<RecognitionItem>>> recognize, CancellationToken token)
    {
        var layout = await Task.Run(() => Read(image, firstRead, token), token).ConfigureAwait(false);
        if (!layout.hasRuledGrid) return layout;
        var grid = await Task.Run(() => layout.InspectCells(image, token), token).ConfigureAwait(false);
        if (grid.Count == 0) return layout;
        // Keep distant table columns out of the same OCR line. Map the recognized
        // text back through the strip's recorded bands rather than guessing where to split it.
        int index = 0;
        while (index < grid.Count)
        {
            token.ThrowIfCancellationRequested();
            int first = index, height = 0, width = 0;
            while (index < grid.Count)
            {
                var b = grid[index].Bounds;
                int bandHeight = b.Height * ScaleFor(b) + 24;
                int newWidth = Math.Max(width, b.Width * ScaleFor(b) + 32);
                if (index > first && (height + bandHeight > 2000 || (long)newWidth * (height + bandHeight) > 4000000)) break;
                height += bandHeight; width = newWidth; index++;
            }
            if (width > 16384 || height > 16384 || (long)width * height > 16000000) { layout.NeedsReview = true; continue; }
            var strip = await Task.Run(() => Pack(image, grid.GetRange(first, index - first), width, height, token), token).ConfigureAwait(false);
            var lines = await recognize(strip.Image, token).ConfigureAwait(false);
            foreach (var (cell, start, end) in strip.Bands)
            {
                var parts = lines.Where(l => l.Bounds is { } b && b.Y + b.Height / 2 >= start && b.Y + b.Height / 2 < end)
                    .OrderBy(l => l.Bounds!.Value.Y).ThenBy(l => l.Bounds!.Value.X).Select(l => l.Text.Trim())
                    .Where(text => text.Length > 0).ToArray();
                if (parts.Length == 0) { layout.NeedsReview = true; continue; }
                layout.Cells[cell.Row, cell.Col] = string.Join(" ", parts);
                for (int col = cell.Col + 1; col <= cell.LastColumn; col++) layout.Cells[cell.Row, col] = "";
            }
        }
        return layout;
    }

    private static int ScaleFor(Int32Rect bounds) => bounds.Height <= 44 && bounds.Width <= 1500 ? 2 : 1;

    private List<GridCell> InspectCells(BitmapSource input, CancellationToken token)
    {
        var image = input.Format == PixelFormats.Bgra32 ? input : new FormatConvertedBitmap(input, PixelFormats.Bgra32, null, 0);
        int width = image.PixelWidth, stride = width * 4;
        byte[] pixels = new byte[checked(stride * image.PixelHeight)];
        image.CopyPixels(pixels, stride, 0);
        List<GridCell> cells = [];
        bool recheck = NeedsReview;
        try
        {
            for (int row = 0; row + 1 < Y.Length; row++)
            {
                token.ThrowIfCancellationRequested();
                for (int col = 0; col + 1 < X.Length; col++)
                {
                    int end = col;
                    // A merged heading has no vertical rule in its own row.
                    while (end + 2 < X.Length && !HasDivider(X[end + 1], Y[row], Y[row + 1])) end++;
                    var r = new Int32Rect(X[col] + 1, Y[row] + 1, Math.Max(0, X[end + 1] - X[col] - 2), Math.Max(0, Y[row + 1] - Y[row] - 2));
                    if (r.Width > 1 && r.Height > 1 && HasInk(r))
                    {
                        cells.Add(new(row, col, end, r));
                        if (string.IsNullOrEmpty(Cells[row, col])) recheck = true;
                    }
                    col = end;
                }
            }
        }
        finally { Array.Clear(pixels); }
        return recheck ? cells : [];

        int Luma(int x, int y)
        {
            int p = y * stride + x * 4;
            return (pixels[p] + 2 * pixels[p + 1] + pixels[p + 2]) / 4;
        }
        bool HasDivider(int x, int top, int bottom)
        {
            int count = 0;
            for (int y = top + 2; y < bottom - 1; y++)
            {
                bool rule = false;
                for (int px = Math.Max(2, x - 1); px <= Math.Min(width - 3, x + 1); px++)
                {
                    int a = Luma(px - 2, y) - Luma(px, y), b = Luma(px + 2, y) - Luma(px, y);
                    if (a >= 18 && b >= 18 || a <= -18 && b <= -18) { rule = true; break; }
                }
                if (rule) count++;
            }
            return count >= Math.Max(2, (bottom - top - 3) * .48);
        }
        bool HasInk(Int32Rect r)
        {
            int background = Luma(r.X, r.Y), contrasting = 0;
            for (int y = r.Y + 1; y < r.Y + r.Height - 1; y++)
                for (int x = r.X + 1; x < r.X + r.Width - 1; x++)
                    if (Math.Abs(Luma(x,y) - background) > 42 && ++contrasting >= 5) return true;
            return false;
        }
    }

    private static CellStrip Pack(BitmapSource source, List<GridCell> cells, int width, int height, CancellationToken token)
    {
        var image = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] canvas = new byte[checked(width * height * 4)];
        Array.Fill(canvas, (byte)255);
        var bands = new List<(GridCell Cell, int Start, int End)>(cells.Count);
        try
        {
            int top = 0;
            foreach (var cell in cells)
            {
                token.ThrowIfCancellationRequested();
                var b = cell.Bounds;
                int scale = ScaleFor(b), next = top + b.Height * scale + 24;
                byte[] pixels = new byte[b.Width * b.Height * 4];
                try
                {
                    image.CopyPixels(b, pixels, b.Width * 4, 0);
                    for (int y = 0; y < b.Height; y++)
                    {
                        int dst = ((top + 12 + y * scale) * width + 16) * 4;
                        if (scale == 1) Buffer.BlockCopy(pixels, y * b.Width * 4, canvas, dst, b.Width * 4);
                        else
                        {
                            var inputRow = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(y * b.Width * 4, b.Width * 4));
                            var outputRow = MemoryMarshal.Cast<byte, uint>(canvas.AsSpan(dst, b.Width * 8));
                            for (int x = 0; x < inputRow.Length; x++)
                            {
                                outputRow[2 * x] = inputRow[x];
                                outputRow[2 * x + 1] = inputRow[x];
                            }
                            Buffer.BlockCopy(canvas, dst, canvas, dst + width * 4, b.Width * 8);
                        }
                    }
                }
                finally { Array.Clear(pixels); }
                bands.Add((cell, top, next)); top = next;
            }
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, canvas, width * 4);
            result.Freeze();
            return new(result, bands);
        }
        finally { Array.Clear(canvas); }
    }
}
