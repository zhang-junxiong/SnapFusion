using System.Diagnostics;
using System.Reflection;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class CaptureFeedbackTests(ITestOutputHelper output)
{
    [Fact]
    public Task MagnifierSamplingPreservesFrozenPixelsAndMeasuresUpdateCost() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var pixels = new byte[640 * 480 * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 17 % 251);
            var frame = new CaptureFrame(new(-30, -20), 640, 480, 640 * 4, pixels);
            var window = new CaptureOverlayWindow(frame);
            try
            {
                var cursor = typeof(CaptureOverlayWindow).GetField("cursor", flags)!;
                var update = typeof(CaptureOverlayWindow).GetMethod("UpdateMagnifier", flags)!.CreateDelegate<Action>(window);
                var sample = typeof(CaptureOverlayWindow).GetField("sampleBitmap", flags)!;
                for (int i = 0; i < 30; i++) update();
                var times = new double[1000];
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < times.Length; i++)
                {
                    cursor.SetValue(window, new PixelPoint(i % 640 - 30, i % 480 - 20));
                    long start = Stopwatch.GetTimestamp(); update();
                    times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Array.Sort(times);
                output.WriteLine($"Magnifier: samples=1000 p50={times[499]:F4}ms p95={times[949]:F4}ms allocated={allocated} bytes");
                var bitmap = (BitmapSource)sample.GetValue(window)!;
                var bounds = (PixelRect)typeof(CaptureOverlayWindow).GetField("sampleBounds", flags)!.GetValue(window)!;
                var actual = new byte[bounds.Width * bounds.Height * 4];
                bitmap.CopyPixels(actual, bounds.Width * 4, 0);
                Assert.Equal(frame.Crop(bounds).Bgra32, actual);
                Assert.Same(frame, typeof(CaptureOverlayWindow).GetField("frozenFrame", flags)!.GetValue(window));
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);
}
