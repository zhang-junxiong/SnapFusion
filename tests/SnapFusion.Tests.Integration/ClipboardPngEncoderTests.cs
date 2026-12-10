using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData(1, 9)]
    [InlineData(3, 2)]
    [InlineData(7, 59)]
    [InlineData(2049, 129)]
    public Task ClipboardPngPreservesChannelsAlphaAndDensity(int width, int height) => OnSta(() =>
    {
        byte[] expected = new byte[width * height * 4];
        new Random(927).NextBytes(expected);
        // Distinct red and blue, including otherwise invisible RGB on alpha zero.
        expected[0] = 79; expected[1] = 13; expected[2] = 201; expected[3] = 0;
        var source = BitmapSource.Create(width, height, 144, 120, PixelFormats.Bgra32, null, expected, width * 4);
        source.Freeze();
        var encoded = ClipboardPngEncoder.Encode(source, CancellationToken.None);
        using var stream = new MemoryStream(encoded);
        var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        Assert.InRange(decoded.DpiX, 143.97, 144.03);
        Assert.InRange(decoded.DpiY, 119.97, 120.03);
        var pixels = new byte[expected.Length];
        BitmapSource bgra = decoded.Format == PixelFormats.Bgra32 ? decoded : new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
        bgra.CopyPixels(pixels, width * 4, 0);
        Assert.Equal(expected, pixels);
        Assert.Throws<OperationCanceledException>(() => ClipboardPngEncoder.Encode(source, new CancellationToken(true)));
        return Task.CompletedTask;
    });
}
