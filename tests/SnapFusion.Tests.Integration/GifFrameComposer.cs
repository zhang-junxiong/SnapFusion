using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.Tests.Integration;

// WIC decodes raw GIF frames; playback overlays transparent pixels using disposal metadata.
// Our writer emits full-canvas frames with disposal 1. Assert that contract rather than silently accepting others.
internal sealed class GifFrameComposer(int width, int height)
{
    private byte[]? previous;
    internal byte[] Append(BitmapFrame frame)
    {
        Assert.Equal(width, frame.PixelWidth); Assert.Equal(height, frame.PixelHeight);
        var metadata = Assert.IsType<BitmapMetadata>(frame.Metadata);
        Assert.Equal((byte)1, metadata.GetQuery("/grctlext/Disposal"));
        Assert.Equal((ushort)0, metadata.GetQuery("/imgdesc/Left")); Assert.Equal((ushort)0, metadata.GetQuery("/imgdesc/Top"));
        byte[] pixels = new byte[width * height * 4];
        new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        bool transparent = (bool)metadata.GetQuery("/grctlext/TransparencyFlag");
        if (transparent) Assert.NotNull(previous);
        bool invalidAlpha = false;
        for (int p = 0; p < pixels.Length; p += 4)
        {
            if (pixels[p + 3] == 255) continue;
            if (pixels[p + 3] != 0 || !transparent) { invalidAlpha = true; continue; }
            previous!.AsSpan(p, 4).CopyTo(pixels.AsSpan(p, 4));
        }
        Assert.False(invalidAlpha, "GIF playback requires binary alpha and a matching transparency flag.");
        previous = pixels; return pixels;
    }
}
