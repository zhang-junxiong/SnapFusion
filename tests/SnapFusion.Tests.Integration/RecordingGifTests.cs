using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Recording.Gif;
using Xunit;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingGifTests
{
    [Fact]
    public Task ArbitraryBgraRetainsBoundedColorErrorDelaysAndLoop() => RunSta(() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "colors.gif"); byte[] source = Pattern(64, 48), original = source.ToArray();
        using (var writer = new BgraGifWriter(path, 64, 48))
        {
            writer.AppendFrame(source, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            writer.AppendFrame(source, TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            writer.AppendFrame(source, TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
            writer.Complete(TestContext.Current.CancellationToken); Assert.Equal(3, writer.FrameCount); Assert.Equal(TimeSpan.FromMilliseconds(600), writer.Duration);
        }
        Assert.Equal(original, source);
        using var stream = File.OpenRead(path); var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(new ushort[] { 10, 20, 30 }, decoder.Frames.Select(f => Convert.ToUInt16(((BitmapMetadata)f.Metadata).GetQuery("/grctlext/Delay"))));
        var metadata = Assert.IsType<BitmapMetadata>(decoder.Metadata);
        Assert.Equal("NETSCAPE2.0", Encoding.ASCII.GetString(Assert.IsType<byte[]>(metadata.GetQuery("/appext/Application"))));
        Assert.Equal(new byte[] { 3, 1, 0, 0 }, Assert.IsType<byte[]>(metadata.GetQuery("/appext/Data")));
        foreach (var frame in decoder.Frames)
        {
            Assert.Equal(1, Convert.ToInt32(((BitmapMetadata)frame.Metadata).GetQuery("/grctlext/Disposal")));
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0); byte[] pixels = new byte[source.Length]; converted.CopyPixels(pixels, 64 * 4, 0);
            for (int p = 0; p < pixels.Length; p += 4)
            {
                int a = source[p + 3];
                Assert.InRange(Math.Abs(pixels[p] - Composite(source[p], a)), 0, 42);
                Assert.InRange(Math.Abs(pixels[p + 1] - Composite(source[p + 1], a)), 0, 18);
                Assert.InRange(Math.Abs(pixels[p + 2] - Composite(source[p + 2], a)), 0, 18);
                Assert.Equal(255, pixels[p + 3]);
            }
        }
    }));

    [Fact]
    public Task FractionalFrameDurationsUseCumulativeCentiseconds() => RunSta(() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "timing.gif"); TimeSpan duration = TimeSpan.FromTicks(333333);
        using (var writer = new BgraGifWriter(path, 8, 8))
        {
            for (int i = 0; i < 60; i++) writer.AppendFrame(Pattern(8, 8), duration, TestContext.Current.CancellationToken);
            writer.Complete(TestContext.Current.CancellationToken);
            Assert.InRange((duration * 60 - writer.Duration).Ticks, 0, TimeSpan.TicksPerMillisecond * 10 - 1);
        }
        using var stream = File.OpenRead(path); var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var delays = decoder.Frames.Select(f => Convert.ToInt32(((BitmapMetadata)f.Metadata).GetQuery("/grctlext/Delay"))).ToArray();
        Assert.Equal(60, delays.Length); Assert.Equal(199, delays.Sum()); Assert.Contains(3, delays); Assert.Contains(4, delays);
    }));

    [Fact]
    public void LimitsCancellationAndLifecycleLeavePreviouslyAcceptedFrameUsable() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "state.gif");
        var writer = new BgraGifWriter(path, 4, 3, new GifRecordingLimits { MaxFrames = 1, MaxDuration = TimeSpan.FromSeconds(1) });
        try
        {
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => writer.AppendFrame(Pattern(4, 3), TimeSpan.FromMilliseconds(100), cancelled.Token));
            Assert.Throws<InvalidOperationException>(() => writer.Complete(TestContext.Current.CancellationToken));
            Assert.Throws<ArgumentException>(() => writer.AppendFrame(new byte[47], TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
            writer.AppendFrame(Pattern(4, 3), TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            Assert.Throws<InvalidDataException>(() => writer.AppendFrame(Pattern(4, 3), TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
            writer.Complete(TestContext.Current.CancellationToken); writer.Complete(TestContext.Current.CancellationToken);
            Assert.Throws<InvalidOperationException>(() => writer.AppendFrame(Pattern(4, 3), TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
        }
        finally { writer.Dispose(); writer.Dispose(); }
        Assert.Throws<ObjectDisposedException>(() => writer.Complete(TestContext.Current.CancellationToken));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); Assert.True(exclusive.Length > 0);
    });

    [Fact]
    public void OutputBudgetIsHardAndExistingFileIsNeverOverwritten() => WithDirectory(directory =>
    {
        string path = Path.Combine(directory, "budget.gif");
        Assert.Throws<InvalidDataException>(() =>
        {
            using var writer = new BgraGifWriter(path, 32, 32, new GifRecordingLimits { MaxOutputBytes = 512 });
            byte[] pixels = new byte[32 * 32 * 4];
            for (int i = 0; i < 1024; i++) { pixels[i * 4] = (byte)i; pixels[i * 4 + 1] = (byte)(i >> 2); pixels[i * 4 + 2] = (byte)(i * 73); pixels[i * 4 + 3] = 255; }
            writer.AppendFrame(pixels, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            writer.Complete(TestContext.Current.CancellationToken);
        });
        Assert.InRange(new FileInfo(path).Length, 0, 512);
        byte[] existing = File.ReadAllBytes(path);
        Assert.Throws<IOException>(() => new BgraGifWriter(path, 32, 32)); Assert.Equal(existing, File.ReadAllBytes(path));
    });

    [Fact]
    public void PixelAndDurationLimitsRejectBeforeMutation() => WithDirectory(directory =>
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BgraGifWriter(Path.Combine(directory, "oversized.gif"), 65536, 1));
        using var writer = new BgraGifWriter(Path.Combine(directory, "duration.gif"), 1, 1, new GifRecordingLimits { MaxDuration = TimeSpan.FromMilliseconds(100) });
        Assert.Throws<InvalidDataException>(() => writer.AppendFrame(new byte[4], TimeSpan.FromMilliseconds(101), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendFrame(new byte[4], TimeSpan.FromTicks(1), TestContext.Current.CancellationToken));
        Assert.Equal(0, writer.FrameCount);
    });

    private static int Composite(int channel, int alpha) => (channel * alpha + 255 * (255 - alpha) + 127) / 255;
    private static byte[] Pattern(int width, int height)
    {
        byte[] result = new byte[width * height * 4];
        for (int i = 0; i < result.Length; i++) result[i] = (byte)(i * 73 + i / 7);
        return result;
    }
    private static void WithDirectory(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-Gif-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { action(directory); } finally { Directory.Delete(directory, recursive: true); }
    }
    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { action(); completion.SetResult(); } catch (Exception error) { completion.SetException(error); } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
}
