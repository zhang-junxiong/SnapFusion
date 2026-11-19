using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Recording.Gif;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingGifTests
{
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(16)] [InlineData(256)]
    public Task LowColorFramesRetainExactCompositedColorsAcrossPaletteChanges(int colors) => RunSta(() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "exact.gif"); var expected = new List<byte[]>();
        using (var writer = new BgraGifWriter(path, 64, 16))
        {
            for (int phase = 0; phase < 3; phase++)
            {
                byte[] pixels = new byte[64 * 16 * 4], composited = new byte[pixels.Length];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int color = (i / 4) % colors;
                    pixels[i] = (byte)(60 + color * 17 + phase * 59);
                    pixels[i + 1] = (byte)(40 + color * 91 + phase * 33);
                    pixels[i + 2] = (byte)(220 + color * 47 + phase * 13);
                    pixels[i + 3] = phase == 2 ? (byte)128 : (byte)255;
                    for (int c = 0; c < 3; c++) composited[i + c] = (byte)Composite(pixels[i + c], pixels[i + 3]);
                    composited[i + 3] = 255;
                }
                byte[] original = pixels.ToArray();
                writer.AppendFrame(pixels, TimeSpan.FromMilliseconds(100));
                Assert.Equal(original, pixels); expected.Add(composited);
            }
            writer.Complete();
        }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(3, decoder.Frames.Count);
        for (int phase = 0; phase < 3; phase++)
        {
            var frame = new FormatConvertedBitmap(decoder.Frames[phase], PixelFormats.Bgra32, null, 0);
            byte[] actual = new byte[expected[phase].Length]; frame.CopyPixels(actual, 64 * 4, 0);
            Assert.Equal(expected[phase], actual);
        }
    }));

    [Fact]
    public Task AdaptivePaletteImprovesSmoothUiGradientComparedWithRgb332() => RunSta(() => WithDirectory(directory =>
    {
        byte[] pixels = new byte[256 * 64 * 4];
        for (int y = 0; y < 64; y++) for (int x = 0; x < 256; x++)
        {
            int p = (y * 256 + x) * 4; pixels[p] = (byte)(91 + (x + y) / 8);
            pixels[p + 1] = (byte)(48 + y / 2); pixels[p + 2] = (byte)(24 + x / 4); pixels[p + 3] = 255;
        }
        string path = Path.Combine(directory, "gradient.gif");
        using (var writer = new BgraGifWriter(path, 256, 64)) { writer.AppendFrame(pixels, TimeSpan.FromMilliseconds(100)); writer.Complete(); }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        byte[] actual = new byte[pixels.Length]; new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0).CopyPixels(actual, 256 * 4, 0);
        long error = 0, legacyError = 0;
        for (int p = 0; p < pixels.Length; p += 4) for (int c = 0; c < 3; c++)
        {
            int levels = c == 0 ? 3 : 7, value = pixels[p + c];
            int legacy = ((value * levels + 127) / 255 * 255 + levels / 2) / levels;
            legacyError += Math.Abs(legacy - value); error += Math.Abs(actual[p + c] - value);
        }
        double mean = error / (256d * 64 * 3), previous = legacyError / (256d * 64 * 3);
        TestContext.Current.TestOutputHelper!.WriteLine($"palette count={decoder.Frames[0].Palette.Colors.Count}");
        for (int p = 0; p < pixels.Length; p += 4 * 137)
        {
            int Distance(int r, int g, int b) => (r - pixels[p + 2]) * (r - pixels[p + 2]) +
                (g - pixels[p + 1]) * (g - pixels[p + 1]) + (b - pixels[p]) * (b - pixels[p]);
            Assert.Equal(decoder.Frames[0].Palette.Colors.Min(c => Distance(c.R, c.G, c.B)), Distance(actual[p + 2], actual[p + 1], actual[p]));
        }
        long bestError = 0;
        for (int p = 0; p < pixels.Length; p += 4)
            bestError += decoder.Frames[0].Palette.Colors.Min(c => Math.Abs(c.B - pixels[p]) + Math.Abs(c.G - pixels[p + 1]) + Math.Abs(c.R - pixels[p + 2]));
        TestContext.Current.TestOutputHelper!.WriteLine($"gradient meanRgbError={mean:F4};legacyRgb332={previous:F4};nearestPaletteMean={bestError / (256d * 64 * 3):F4}");
        Assert.InRange(mean, 0, 3); Assert.True(mean < previous / 2);
    }));
    [Fact]
    public Task ExactAndAdaptiveFramesCanAlternateWithoutReusingOldIndices() => RunSta(() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "mixed.gif"); var sources = new List<byte[]>();
        using (var writer = new BgraGifWriter(path, 64, 48))
        {
            for (int phase = 0; phase < 4; phase++)
            {
                byte[] pixels = new byte[64 * 48 * 4];
                for (int i = 0; i < 64 * 48; i++)
                {
                    pixels[i * 4] = phase % 2 == 0 ? (byte)(60 + phase) : (byte)(i * 17);
                    pixels[i * 4 + 1] = phase % 2 == 0 ? (byte)40 : (byte)(i / 8);
                    pixels[i * 4 + 2] = phase % 2 == 0 ? (byte)220 : (byte)(i * 37 + phase);
                    pixels[i * 4 + 3] = 255;
                }
                sources.Add(pixels); writer.AppendFrame(pixels, TimeSpan.FromMilliseconds(100));
            }
            writer.Complete();
        }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(4, decoder.Frames.Count);
        for (int phase = 0; phase < 4; phase++)
        {
            byte[] pixels = new byte[sources[phase].Length];
            new FormatConvertedBitmap(decoder.Frames[phase], PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 64 * 4, 0);
            if (phase % 2 == 0) Assert.Equal(sources[phase], pixels);
            else
            {
                long error = 0;
                for (int p = 0; p < pixels.Length; p++) if (p % 4 != 3) error += Math.Abs(pixels[p] - sources[phase][p]);
                Assert.InRange(error / (64d * 48 * 3), 0, 15);
            }
        }
    }));

}
