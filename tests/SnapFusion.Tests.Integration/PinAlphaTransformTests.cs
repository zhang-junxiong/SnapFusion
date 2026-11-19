using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public Task TransformedPinPreservesEveryAlphaAndColorByte(int turns, bool mirror) => OnSta(() =>
    {
        const int width = 19, height = 17;
        byte[] original = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++)
        {
            original[index * 4] = (byte)(index * 17 + 11);
            original[index * 4 + 1] = (byte)(index * 31 + 29);
            original[index * 4 + 2] = (byte)(index * 7 + 93);
            original[index * 4 + 3] = (byte)index;
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, original, width * 4);
        source.Freeze();
        BitmapSource? copied = null, saved = null;
        using var manager = new PinManager(image => copied = image, image => saved = image);
        var pin = manager.Create(source); pin.Topmost = false;
        for (int step = 0; step < turns; step++) Click("顺时针旋转 90°");
        if (mirror) Click("水平镜像");
        pin.SetZoom(.75); pin.SetOpacity(.25);
        int targetWidth = turns % 2 == 0 ? width : height;
        int targetHeight = turns % 2 == 0 ? height : width;
        byte[] expected = new byte[original.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (tx, ty) = turns switch
                {
                    0 => (x, y), 1 => (height - 1 - y, x),
                    2 => (width - 1 - x, height - 1 - y), _ => (y, width - 1 - x)
                };
                if (mirror) tx = targetWidth - 1 - tx;
                Array.Copy(original, (y * width + x) * 4, expected, (ty * targetWidth + tx) * 4, 4);
            }
        Assert.Equal(targetWidth, pin.GetImage().PixelWidth);
        Assert.Equal(targetHeight, pin.GetImage().PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, pin.GetImage().Format);
        Assert.Equal(expected, Pixels(pin.GetImage()));
        Click("复制图片"); Click("保存图片…");
        Assert.NotNull(copied); Assert.NotNull(saved);
        Assert.Equal(expected, Pixels(copied));
        Assert.Equal(expected, Pixels(ImageTransfer.LoadPng(ImageTransfer.EncodePng(saved))));
        Assert.Equal(original, Pixels(source));
        for (int step = 0; step < 4; step++) Click("顺时针旋转 90°");
        Click("水平镜像"); Click("水平镜像");
        Assert.Equal(expected, Pixels(pin.GetImage()));
        void Click(string label) => pin.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    });
}
