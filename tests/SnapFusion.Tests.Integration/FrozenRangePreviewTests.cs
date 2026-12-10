using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using SnapFusion.App;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task DownsampledFrozenRangeDoesNotLeakProtectedSamplesAcrossMaskEdges() => OnSta(() =>
    {
        const int side = 7 * 256; // 49 source tiles, deliberately exceeding the full-resolution preview budget.
        var output = new PixelRect(0, 0, side, side);
        var source = new CaptureFrame(output.Origin, side, side, side * 4, new byte[side * side * 4]);
        for (int i = 0; i < source.Bgra32.Length; i += 4)
        {
            source.Bgra32[i] = 200;
            source.Bgra32[i + 3] = 255;
        }
        var protectedArea = new PixelRect(98, 128, 3, 3); // Last sensitive sample at x=100 spans x=101 at 2:1.
        for (int y = protectedArea.Y; y < protectedArea.Bottom; y++)
        for (int x = protectedArea.X; x < protectedArea.Right; x++)
            source.Bgra32[(y * side + x) * 4 + 2] = 255;

        var layer = new FrozenRangePreview();
        // Prime tiles without this protection boundary. The cache cannot reuse those raw samples.
        _ = Draw(new PixelRect(side - 4, side - 4, 3, 3));
        var target = Draw(protectedArea);
        byte[] neighbourhood = new byte[7 * 7 * 4];
        target.CopyPixels(new Int32Rect(96, 126, 7, 7), neighbourhood, 7 * 4, 0);
        for (int i = 0; i < neighbourhood.Length; i += 4) Assert.InRange(neighbourhood[i + 2], (byte)0, (byte)50);
        layer.ClearRange();
        return Task.CompletedTask;

        RenderTargetBitmap Draw(PixelRect masked)
        {
            layer.ShowRange(source, output, masked, output.Origin, 1.5);
            var size = new Size(side / 1.5, side / 1.5);
            layer.Measure(size);
            layer.Arrange(new Rect(size));
            layer.UpdateLayout();
            var target = new RenderTargetBitmap(side, side, 144, 144, PixelFormats.Pbgra32);
            target.Render(layer);
            return target;
        }
    });

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public Task FrozenRangeShowsTargetPixelsDuringDragAndNeverPaintsTheAnnotationBacking(double scale) => OnSta(() =>
    {
        // A real frozen frame with padding, negative origin and distinct pixels on both sides of a tile seam.
        const int width = 516, height = 40, stride = width * 4 + 16;
        var source = new CaptureFrame(new PixelPoint(-450, -24), width, height, stride, new byte[stride * height]);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = y * stride + x * 4;
            source.Bgra32[i] = (byte)x;
            source.Bgra32[i + 1] = (byte)y;
            source.Bgra32[i + 2] = 219;
            source.Bgra32[i + 3] = 255;
        }
        var backing = new PixelRect(-197, -12, 16, 16);
        var layer = new FrozenRangePreview();
        var first = new PixelRect(-210, -18, 42, 28);
        var second = new PixelRect(-198, -16, 37, 17);
        CheckAllPixels(first);
        CheckAllPixels(second);
        layer.ClearRange();
        Assert.Equal(Visibility.Collapsed, layer.Visibility);
        return Task.CompletedTask;

        void CheckAllPixels(PixelRect output)
        {
            layer.ShowRange(source, output, backing, output.Origin, scale);
            var size = new Size(output.Width / scale, output.Height / scale);
            layer.Measure(size);
            layer.Arrange(new Rect(size));
            layer.UpdateLayout();
            var target = new RenderTargetBitmap(output.Width, output.Height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            target.Render(layer);
            var pixels = new byte[output.Width * output.Height * 4];
            target.CopyPixels(pixels, output.Width * 4, 0);
            var expected = new byte[pixels.Length];
            for (int y = 0; y < output.Height; y++)
            for (int x = 0; x < output.Width; x++)
            {
                var pos = new PixelPoint(output.X + x, output.Y + y);
                if (backing.Contains(pos)) continue; // Raw pixels must be transparent here even if privacy rendering is delayed.
                Buffer.BlockCopy(source.Bgra32, (pos.Y - source.Origin.Y) * stride + (pos.X - source.Origin.X) * 4,
                    expected, (y * output.Width + x) * 4, 4);
            }
            Assert.Equal(expected, pixels);
        }
    });
}
