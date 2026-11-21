using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class CaptureFeedbackTests(ITestOutputHelper output)
{
    [Fact]
    public Task CopyOnlyRestoresForegroundFromTheEditorAndConfirmationDoesNotActivate() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            static Window Fixture() => new() { Width = 260, Height = 180, ShowInTaskbar = false };
            var destination = Fixture();
            var editor = Fixture();
            var other = Fixture();
            var notice = new CaptureCopyNotice(new DisplayGeometryService(), null);
            try
            {
                destination.Show();
                destination.Activate();
                nint destinationHandle = new WindowInteropHelper(destination).Handle;
                Assert.SkipWhen(G02TestSupport.GetForegroundWindow() != destinationHandle,
                    "This Windows session denied foreground ownership to the fixture.");
                var previous = CaptureReturnFocus.Remember();
                destination.Hide();

                editor.Show();
                editor.Activate();
                nint editorHandle = new WindowInteropHelper(editor).Handle;
                Assert.Equal(editorHandle, G02TestSupport.GetForegroundWindow());
                previous.TryRestore(editorHandle, destination);
                Assert.True(destination.IsVisible);
                Assert.Equal(destinationHandle, G02TestSupport.GetForegroundWindow());

                notice.Show();
                Assert.Equal(destinationHandle, G02TestSupport.GetForegroundWindow());

                other.Show();
                other.Activate();
                nint otherHandle = new WindowInteropHelper(other).Handle;
                Assert.Equal(otherHandle, G02TestSupport.GetForegroundWindow());
                previous.TryRestore(editorHandle, destination);
                Assert.Equal(otherHandle, G02TestSupport.GetForegroundWindow());
            }
            finally { notice.Close(); other.Close(); editor.Close(); destination.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task WindowHighlightStaysVisibleWhileThePointerRemainsInsideTheCandidate() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var window = new CaptureOverlayWindow(new CaptureFrame(new(0, 0), 320, 240, 320 * 4, new byte[320 * 240 * 4]));
            try
            {
                var update = typeof(CaptureOverlayWindow).GetMethod("UpdatePointerPosition", flags)!
                    .CreateDelegate<Action<PixelPoint>>(window);
                var candidates = typeof(CaptureOverlayWindow).GetField("candidates", flags)!;
                var hover = typeof(CaptureOverlayWindow).GetProperty("HoverBounds", flags)!;
                var bounds = new PixelRect(20, 20, 150, 120);
                update(new PixelPoint(40, 40));
                candidates.SetValue(window, new WindowCandidate[] { new((nint)1, bounds, false) });
                Assert.Equal<PixelRect?>(bounds, (PixelRect?)hover.GetValue(window));

                update(new PixelPoint(153, 90));
                Assert.Equal<PixelRect?>(bounds, (PixelRect?)hover.GetValue(window));
                Assert.Single(window.CandidateSnapshot);

                update(new PixelPoint(bounds.Right, 90));
                Assert.Null(hover.GetValue(window));
                Assert.Empty(window.CandidateSnapshot);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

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
