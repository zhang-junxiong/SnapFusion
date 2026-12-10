using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Services;

internal static class ScrollAxis
{
    // Transpose, rather than rotate: the leftmost column must become the first row.
    // Stitchers and their isolated worker continue to use the same bounded row protocol.
    internal static Task<CaptureFrame> ToRowsAsync(CaptureFrame frame, bool horizontal, CancellationToken token)
    {
        if (!horizontal) return Task.FromResult(frame);
        return Task.Run(() =>
        {
            int width = frame.Width, height = frame.Height;
            var pixels = new byte[checked(width * height * 4)];
            var dst = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            var src = MemoryMarshal.Cast<byte, uint>(frame.Bgra32.AsSpan());
            int stride = frame.Stride / 4;
            for (int block = 0; block < width; block += 32)
            {
                token.ThrowIfCancellationRequested();
                int end = Math.Min(block + 32, width);
                for (int y = 0; y < height; y++)
                    for (int x = block; x < end; x++)
                        dst[x * height + y] = src[y * stride + x];
            }
            return new CaptureFrame(new(0, 0), height, width, height * 4, pixels);
        }, token);
    }

    internal static BitmapSource ToScreen(BitmapSource rows, bool horizontal)
    {
        if (!horizontal) return rows;
        var transform = new MatrixTransform(0, 1, 1, 0, 0, 0);
        transform.Freeze();
        var result = new TransformedBitmap(rows, transform);
        result.Freeze();
        return result;
    }
}
