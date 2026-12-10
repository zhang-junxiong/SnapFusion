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
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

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
            var window = new CaptureOverlayWindow(TestFrame(), new TestLocator(_ => []), () => new(40, 40));
            try
            {
                var update = typeof(CaptureOverlayWindow).GetMethod("UpdatePointerPosition", Private)!
                    .CreateDelegate<Action<PixelPoint>>(window);
                var bounds = new PixelRect(20, 20, 150, 120);
                update(new PixelPoint(40, 40));
                ApplyCandidates(window, [new(1, bounds, false)], new(40, 40));
                Assert.Equal<PixelRect?>(bounds, Hover(window));

                update(new PixelPoint(153, 90));
                Assert.Equal<PixelRect?>(bounds, Hover(window));
                Assert.Single(window.CandidateSnapshot);

                update(new PixelPoint(bounds.Right, 90));
                Assert.Null(Hover(window));
                Assert.Empty(window.CandidateSnapshot);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MovingPointerUsesMatchingAsyncHitsAndIgnoresObsoleteMisses(bool obsoleteMiss) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var began = new TaskCompletionSource<PixelPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new TaskCompletionSource<IReadOnlyList<WindowCandidate>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var app = new WindowCandidate(1, new(20, 20, 260, 180), false);
            var child = new WindowCandidate(2, new(30, 30, 130, 130), true);
            var start = new PixelPoint(80, 60);
            var moved = new PixelPoint(180, 60);
            var locator = new TestLocator(point =>
            {
                began.TrySetResult(point);
                return result.Task.WaitAsync(token).GetAwaiter().GetResult();
            });
            var window = new CaptureOverlayWindow(TestFrame(), locator, () => start);
            try
            {
                var update = typeof(CaptureOverlayWindow).GetMethod("UpdatePointerPosition", Private)!
                    .CreateDelegate<Action<PixelPoint>>(window);
                var query = typeof(CaptureOverlayWindow).GetMethod("QueryCandidatesAsync", Private)!
                    .CreateDelegate<Func<PixelPoint, Task>>(window);
                if (obsoleteMiss) ApplyCandidates(window, [child, app], start);
                var pending = query(start);
                Assert.Equal(start, await began.Task.WaitAsync(TimeSpan.FromSeconds(3), token));
                update(moved);
                Assert.Equal<PixelRect?>(obsoleteMiss ? app.Bounds : null, Hover(window));

                result.TrySetResult(obsoleteMiss ? [] : [child, app]);
                await pending.WaitAsync(TimeSpan.FromSeconds(3), token);
                Assert.Equal<PixelRect?>(app.Bounds, Hover(window));
                Assert.Equal(app, window.CandidateSnapshot[window.CandidateIndex]);

                if (!obsoleteMiss)
                {
                    // The hit at B retained only the parent. Returning to A must find
                    // the child again, even if the next timer tick has not run.
                    update(start);
                    var resolve = typeof(CaptureOverlayWindow).GetMethod("HoverBoundsForSelection", Private)!
                        .CreateDelegate<Func<PixelRect?>>(window);
                    Assert.Equal<PixelRect?>(child.Bounds, resolve());
                    update(moved);
                }

                // A miss for the current pointer is authoritative (the app may
                // have moved, closed, or been covered since the previous scan).
                ApplyCandidates(window, [], moved);
                Assert.Null(Hover(window));
                Assert.Empty(window.CandidateSnapshot);
            }
            finally { result.TrySetResult([]); window.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task RefreshKeepsTheWindowExplicitlyChosenWithTab() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            var point = new PixelPoint(80, 60);
            var app = new WindowCandidate(1, new(20, 20, 260, 180), false);
            var oldChild = new WindowCandidate(2, new(30, 30, 130, 130), true);
            var newChild = new WindowCandidate(3, new(20, 30, 150, 130), true);
            var window = new CaptureOverlayWindow(TestFrame(), new TestLocator(_ => []), () => point);
            try
            {
                ApplyCandidates(window, [oldChild, app], point);
                typeof(CaptureOverlayWindow).GetField("candidateIndex", Private)!.SetValue(window, 1);
                typeof(CaptureOverlayWindow).GetField("tabbedCandidate", Private)!.SetValue(window, (nint?)app.Handle);
                ApplyCandidates(window, [newChild, app], point);
                Assert.Equal(app, window.CandidateSnapshot[window.CandidateIndex]);
                Assert.Equal<PixelRect?>(app.Bounds, Hover(window));
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task MagnifierSamplingPreservesFrozenPixelsAndMeasuresUpdateCost() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            const BindingFlags flags = Private;
            var pixels = new byte[640 * 480 * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 17 % 251);
            var frame = new CaptureFrame(new(-30, -20), 640, 480, 640 * 4, pixels);
            var window = new CaptureOverlayWindow(frame, new TestLocator(_ => []), () => new(0, 0));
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

    private static CaptureFrame TestFrame() => new(new(0, 0), 320, 240, 320 * 4, new byte[320 * 240 * 4]);

    private static PixelRect? Hover(CaptureOverlayWindow window) =>
        (PixelRect?)typeof(CaptureOverlayWindow).GetProperty("HoverBounds", Private)!.GetValue(window);

    private static void ApplyCandidates(CaptureOverlayWindow window, IReadOnlyList<WindowCandidate> candidates, PixelPoint point) =>
        typeof(CaptureOverlayWindow).GetMethod("ApplyCandidates", Private)!.Invoke(window, [candidates, point]);

    private sealed class TestLocator(Func<PixelPoint, IReadOnlyList<WindowCandidate>> find) : IWindowLocator
    {
        public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint physicalPixel, bool includeInvisibleBorders = false) => find(physicalPixel);
    }
}
