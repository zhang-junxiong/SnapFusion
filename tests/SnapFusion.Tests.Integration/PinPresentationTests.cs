using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Fact]
    public Task ContrastRimIsVisibleButNeverChangesTheExportedPixels() => OnSta(() =>
    {
        byte[] pixels = Enumerable.Repeat((byte)240, 100 * 80 * 4).ToArray();
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var bitmap = BitmapSource.Create(100, 80, 96, 96, PixelFormats.Bgra32, null, pixels, 400); bitmap.Freeze();
        using var manager = new PinManager(); var pin = manager.Create(bitmap, new PixelPoint(100, 100));
        Pump(); pin.UpdateLayout();
        var root = (FrameworkElement)pin.Content;
        var rendered = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rendered.Render(root);
        byte[] shown = new byte[rendered.PixelWidth * rendered.PixelHeight * 4]; rendered.CopyPixels(shown, rendered.PixelWidth * 4, 0);
        Assert.True(shown[0] < 220, "The outer contrast rim must be visible on a pale image.");
        int center = (rendered.PixelHeight / 2 * rendered.PixelWidth + rendered.PixelWidth / 2) * 4;
        Assert.Equal((byte)240, shown[center]);
        byte[] exported = new byte[pixels.Length]; pin.GetImage().CopyPixels(exported, 400, 0);
        Assert.Equal(pixels, exported); Assert.Equal(100, pin.PhysicalBounds.Width); Assert.Equal(80, pin.PhysicalBounds.Height);
    });
}
