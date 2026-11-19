using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Recording.Gif;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingGifTests
{
    [Fact]
    public Task SceneCutsReplacePreviousColorsWhileRepeatedFramesStayIdentical() => RunSta(() => WithDirectory(directory =>
    {
        const int width = 320, height = 180;
        byte[] light = GifAnimationFixture.Pixels(0, width, height), dark = light.ToArray();
        for (int i = 0; i < dark.Length; i++) if (i % 4 != 3) dark[i] = (byte)(255 - dark[i]);
        byte[][] sources = [light, dark, light, light, dark, dark];
        string path = Path.Combine(directory, "cuts.gif");
        using (var writer = new BgraGifWriter(path, width, height))
        {
            byte[] reused = new byte[light.Length];
            foreach (byte[] source in sources)
            {
                source.CopyTo(reused, 0); writer.AppendFrame(reused, TimeSpan.FromMilliseconds(100));
                Array.Clear(reused); // Recording callers release/clear each decoded input after the append returns.
            }
            writer.Complete();
        }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(sources.Length, decoder.Frames.Count); var composer = new GifFrameComposer(width, height);
        using var playback = new GifSystemPlayback(path, width, height, sources.Length);
        byte[]? previous = null;
        for (int frame = 0; frame < sources.Length; frame++)
        {
            byte[] pixels = composer.Append(decoder.Frames[frame]); playback.AssertFrame(frame, pixels, width, height);
            long error = 0;
            for (int p = 0; p < pixels.Length; p++) if (p % 4 != 3) error += Math.Abs(pixels[p] - sources[frame][p]);
            Assert.InRange(error / (width * height * 3d), 0, 4);
            if (frame is 3 or 5) Assert.Equal(previous, pixels);
            previous = pixels;
        }
    }));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task DeltaTransparencyPreservesCompositedPixelsAndResetsAfterExactFrames(bool alpha) => RunSta(() => WithDirectory(directory =>
    {
        const int width = 320, height = 180;
        byte[] first = GifAnimationFixture.Pixels(0, width, height), equivalent = first.ToArray();
        if (alpha) for (int p = 0; p < first.Length; p += 4)
        {
            equivalent[p + 3] = 128;
            for (int c = 0; c < 3; c++) first[p + c] = (byte)Composite(equivalent[p + c], 128);
        }
        byte[] exact = new byte[first.Length];
        for (int p = 0; p < exact.Length; p += 4) { exact[p + 2] = (byte)(p / 4); exact[p + 3] = 255; }
        string path = Path.Combine(directory, "reset.gif");
        using (var writer = new BgraGifWriter(path, width, height))
        {
            foreach (byte[] source in new[] { first, equivalent, exact, first, equivalent })
                writer.AppendFrame(source, TimeSpan.FromMilliseconds(100));
            writer.Complete();
        }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(new[] { false, true, false, false, true }, decoder.Frames.Select(f => (bool)((BitmapMetadata)f.Metadata).GetQuery("/grctlext/TransparencyFlag")));
        var composer = new GifFrameComposer(width, height); byte[] baseline = composer.Append(decoder.Frames[0]);
        Assert.Equal(baseline, composer.Append(decoder.Frames[1]));
        Assert.Equal(exact, composer.Append(decoder.Frames[2]));
        Assert.Equal(baseline, composer.Append(decoder.Frames[3]));
        Assert.Equal(baseline, composer.Append(decoder.Frames[4]));
        foreach (int frame in new[] { 1, 4 })
        {
            byte[] raw = new byte[first.Length]; new FormatConvertedBitmap(decoder.Frames[frame], PixelFormats.Bgra32, null, 0).CopyPixels(raw, width * 4, 0);
            Assert.True(Enumerable.Range(0, width * height).All(i => raw[i * 4 + 3] == 0));
        }
    }));

    [Fact]
    public Task MovingUiAnimationRetainsFrameOrderTimingAndStableBackgroundColors() => RunSta(() => WithDirectory(directory =>
    {
        const int width = 320, height = 180;
        string path = Path.Combine(directory, "animation.gif"); var elapsed = Stopwatch.StartNew();
        using (var writer = new BgraGifWriter(path, width, height))
        {
            for (int frame = 0; frame < GifAnimationFixture.FrameCount; frame++)
                writer.AppendFrame(GifAnimationFixture.Pixels(frame, width, height),
                    TimeSpan.FromTicks(GifAnimationFixture.Time(frame + 1) - GifAnimationFixture.Time(frame)), TestContext.Current.CancellationToken);
            writer.Complete(TestContext.Current.CancellationToken);
        }
        elapsed.Stop();
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_ANIMATION_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(evidence)) { Directory.CreateDirectory(evidence); File.Copy(path, Path.Combine(evidence, "animation.gif"), false); }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(GifAnimationFixture.FrameCount, decoder.Frames.Count);
        using var playback = new GifSystemPlayback(path, width, height, GifAnimationFixture.FrameCount);
        long delay = 0; byte[]? previous = null; var composer = new GifFrameComposer(width, height);
        var samples = new List<object>(); double maxMean = 0, maxStaticMean = 0; int maxStaticP99 = 0;
        for (int frame = 0; frame < decoder.Frames.Count; frame++)
        {
            byte[] original = GifAnimationFixture.Pixels(frame, width, height), pixels = composer.Append(decoder.Frames[frame]);
            playback.AssertFrame(frame, pixels, width, height);
            Assert.Equal(frame, GifAnimationFixture.Index(pixels, width, height));
            delay += (ushort)((BitmapMetadata)decoder.Frames[frame].Metadata).GetQuery("/grctlext/Delay");
            long error = 0, staticDifference = 0; int staticValues = 0; var histogram = new int[256];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) for (int c = 0; c < 3; c++)
            {
                int p = (y * width + x) * 4 + c; error += Math.Abs(pixels[p] - original[p]);
                if (previous is not null && x is >= 16 and < 304 && y is >= 16 and < 80)
                {
                    int difference = Math.Abs(pixels[p] - previous[p]); staticDifference += difference; histogram[difference]++; staticValues++;
                }
            }
            double mean = error / (width * height * 3d), staticMean = staticValues == 0 ? 0 : staticDifference / (double)staticValues;
            int p99 = 0, count = 0;
            if (staticValues > 0) for (; p99 < 255; p99++) { count += histogram[p99]; if (count >= Math.Ceiling(staticValues * .99)) break; }
            maxMean = Math.Max(maxMean, mean); maxStaticMean = Math.Max(maxStaticMean, staticMean); maxStaticP99 = Math.Max(maxStaticP99, p99);
            samples.Add(new { frame, mean, staticMean, staticP99 = p99 }); previous = pixels;
        }
        if (!string.IsNullOrWhiteSpace(evidence)) File.WriteAllText(Path.Combine(evidence, "animation-metrics.json"), JsonSerializer.Serialize(samples));
        TestContext.Current.TestOutputHelper!.WriteLine($"animation frames={decoder.Frames.Count};durationCs={delay};encodeMs={elapsed.Elapsed.TotalMilliseconds:F1};maxMeanRgb={maxMean:F4};maxStaticMeanDelta={maxStaticMean:F4};maxStaticP99Delta={maxStaticP99};bytes={new FileInfo(path).Length}");
        Assert.Equal(800, delay);
        Assert.InRange(maxMean, 0, 4);
        Assert.InRange(maxStaticMean, 0, 3);
        Assert.InRange(maxStaticP99, 0, 16);
        Assert.Equal(0, maxStaticMean); Assert.Equal(0, maxStaticP99);
    }));
}

internal static class GifAnimationFixture
{
    internal const int FrameCount = 120;
    internal static long Time(int frame) => frame * TimeSpan.TicksPerSecond / 15;
    internal static byte[] Pixels(int frame, int width, int height)
    {
        byte[] pixels = new byte[width * height * 4]; int left = frame % 30 * 9;
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int sx = x * 320 / width, sy = y * 180 / height, p = (y * width + x) * 4;
            pixels[p] = (byte)(91 + (sx + sy) / 10); pixels[p + 1] = (byte)(48 + sy / 4); pixels[p + 2] = (byte)(24 + sx / 4); pixels[p + 3] = 255;
            if (sy is >= 96 and < 144 && sx >= left && sx < left + 48)
            { pixels[p] = (byte)(frame / 5 % 3 == 0 ? 230 : 30); pixels[p + 1] = (byte)(frame / 5 % 3 == 1 ? 230 : 30); pixels[p + 2] = (byte)(frame / 5 % 3 == 2 ? 230 : 30); }
            if (sy is >= 162 and < 178 && sx is >= 12 and < 152)
            { int bit = (sx - 12) / 20; byte color = (frame & 1 << bit) == 0 ? (byte)0 : (byte)255; pixels[p] = pixels[p + 1] = pixels[p + 2] = color; }
        }
        return pixels;
    }
    internal static int Index(byte[] pixels, int width, int height)
    {
        int value = 0;
        for (int bit = 0; bit < 7; bit++)
        {
            int p = ((170 * height / 180) * width + (20 + bit * 20) * width / 320) * 4;
            if (pixels[p] + pixels[p + 1] + pixels[p + 2] > 384) value |= 1 << bit;
        }
        return value;
    }
}
