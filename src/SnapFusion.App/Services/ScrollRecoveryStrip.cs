using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Services;

internal sealed record ScrollRecoveryStrip(BitmapSource Image, int First, int Last)
{
    // Copy a bounded strip independently of the tall overview, without retaining its source frame.
    internal static ScrollRecoveryStrip FromAccepted(CaptureFrame rows, ScrollProgress progress, bool horizontal)
    {
        int body = rows.Height - progress.HeaderRows - progress.FooterRows;
        int count = Math.Min(body, Math.Clamp(body / 3, 24, 240));
        int start = rows.Height - progress.FooterRows - count;
        double scale = Math.Min(1, Math.Min(480d / rows.Width, 160d / count));
        int width = Math.Max(1, (int)(rows.Width * scale)), height = Math.Max(1, (int)(count * scale));
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            int sourceRow = start + (2 * y + 1) * count / (2 * height);
            for (int x = 0; x < width; x++)
            {
                int sourceColumn = (2 * x + 1) * rows.Width / (2 * width);
                rows.Bgra32.AsSpan(sourceRow * rows.Stride + sourceColumn * 4, 4)
                    .CopyTo(pixels.AsSpan((y * width + x) * 4, 4));
            }
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        int last = progress.Code is "Prepended" or "Revisited"
            ? progress.ViewTop + rows.Height - progress.FooterRows
            : progress.Height - progress.FooterRows;
        return new(ScrollAxis.ToScreen(image, horizontal), last - count + 1, last);
    }
}
