using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task DesktopReadyCapturesExactOwnedPixelsAfterBothCoverWindowsDisappear() => OnSta(async () =>
    {
        var fixture = Fixture(); fixture.Topmost = true;
        var first = Fixture(new PixelRect(60, 60, 160, 200)); first.Topmost = true; first.Background = Brushes.Blue;
        var second = Fixture(new PixelRect(220, 60, 160, 200)); second.Topmost = true; second.Background = Brushes.Lime;
        try
        {
            fixture.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(PriorityDwmFlush());
            var bounds = ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle);
            var expected = new PixelColor(220, 40, 60, 255);
            await WaitForKnownDesktopReadyFixtureAsync(fixture, bounds, expected);
            first.Show(); second.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(PriorityDwmFlush());
            var provider = new GdiCaptureProvider();
            var covered = await provider.CaptureAsync(new CaptureRequest(bounds), TestContext.Current.CancellationToken);
            Assert.NotEqual(expected, covered.GetPixel(new PixelPoint(bounds.X + 20, bounds.Y + 30)));
            using var transitions = CaptureWindowTransitions.Disable(first, second);
            for (int sample = 0; sample < 3; sample++)
            {
                first.Hide(); second.Hide();
                await transitions.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken);
                var frame = await provider.CaptureAsync(new CaptureRequest(bounds), TestContext.Current.CancellationToken);
                for (int y = 8; y < frame.Height - 8; y++)
                    for (int x = 8; x < frame.Width - 8; x++)
                        Assert.Equal(expected, frame.GetPixel(new PixelPoint(bounds.X + x, bounds.Y + y)));
                if (sample < 2)
                {
                    first.Show(); second.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Marshal.ThrowExceptionForHR(PriorityDwmFlush());
                }
            }
        }
        finally { second.Close(); first.Close(); fixture.Close(); }
    });

    private static async Task WaitForKnownDesktopReadyFixtureAsync(Window fixture, PixelRect bounds, PixelColor expected)
    {
        Assert.Equal(Color.FromRgb(expected.R, expected.G, expected.B), Assert.IsType<SolidColorBrush>(fixture.Background).Color);
        nint handle = new WindowInteropHelper(fixture).Handle;
        PixelPoint[] points = [new(bounds.X + 8, bounds.Y + 8), new(bounds.Right - 9, bounds.Y + 8),
            new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
            new(bounds.X + 8, bounds.Bottom - 9), new(bounds.Right - 9, bounds.Bottom - 9)];
        var deadline = Stopwatch.StartNew(); int consecutive = 0;
        PixelColor last = default; nint lastOwner = 0;
        while (deadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(PriorityDwmFlush());
            nint dc = PriorityGetDC(0); Assert.NotEqual(0, dc);
            bool ready = true;
            try
            {
                foreach (PixelPoint point in points)
                {
                    lastOwner = CursorWindowFromPoint(new CursorPoint { X = point.X, Y = point.Y });
                    uint color = PriorityGetPixel(dc, point.X, point.Y); Assert.NotEqual(uint.MaxValue, color);
                    last = new((byte)color, (byte)(color >> 8), (byte)(color >> 16), 255);
                    if (lastOwner != handle || last != expected) { ready = false; break; }
                }
            }
            finally { Assert.Equal(1, PriorityReleaseDC(0, dc)); }
            // Showing an HWND and one DWM flush can precede WPF's first red present.
            // Only independently read, known fixture pixels establish this precondition;
            // never adopt a transient black/covered desktop pixel as the expected result.
            consecutive = ready ? consecutive + 1 : 0;
            if (consecutive == 3) return;
            await Task.Delay(16, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"Owned red fixture did not present three stable samples before cover-window testing. Expected={expected}; last={last}; expected HWND={handle}; last HWND={lastOwner}.");
    }

    [Fact]
    public Task DesktopReadyRejectsVisibleWindowsBeforeFlushingOrCapturing() => OnSta(async () =>
    {
        var window = Fixture(); int flushes = 0, captures = 0;
        try
        {
            window.Show(); using var transitions = CaptureWindowTransitions.Disable(window);
            var synchronizer = new DesktopCompositionSynchronizer(() => { Interlocked.Increment(ref flushes); return 0; });
            await Assert.ThrowsAsync<CapturePreparationException>(async () =>
            {
                await transitions.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken, synchronizer); captures++;
            });
            Assert.Equal(0, flushes); Assert.Equal(0, captures);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task DesktopReadyRechecksAWindowShownWhileTheCompositorWasBusy() => OnSta(async () =>
    {
        var window = Fixture(); using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show(); using var transitions = CaptureWindowTransitions.Disable(window); window.Hide();
            var synchronizer = new DesktopCompositionSynchronizer(() =>
            {
                entered.TrySetResult();
                try { release.Wait(TestContext.Current.CancellationToken); return 0; } finally { finished.TrySetResult(); }
            });
            Task pending = transitions.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken, synchronizer);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            window.Show(); release.Set();
            var error = await Assert.ThrowsAsync<CapturePreparationException>(() => pending);
            Assert.Contains("尚未完全隐藏", error.Message);
        }
        finally
        {
            release.Set();
            if (entered.Task.IsCompleted) await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            window.Close();
        }
    });

    [Fact]
    public Task DesktopReadyTimeoutNeverStartsASecondNativeWaitOrCaptures() => OnSta(async () =>
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int flushes = 0, captures = 0;
        var synchronizer = new DesktopCompositionSynchronizer(() =>
        {
            Interlocked.Increment(ref flushes); entered.TrySetResult();
            try { release.Wait(TestContext.Current.CancellationToken); return 0; } finally { finished.TrySetResult(); }
        });
        try
        {
            using (var transitions = CaptureWindowTransitions.Disable())
            {
                var error = await Assert.ThrowsAsync<CapturePreparationException>(async () =>
                {
                    await transitions.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken, synchronizer); captures++;
                });
                Assert.Contains("尚未准备好", error.Message);
            }
            using var next = CaptureWindowTransitions.Disable();
            var busy = await Assert.ThrowsAsync<CapturePreparationException>(() => next.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken, synchronizer));
            Assert.Contains("同步仍在进行", busy.Message);
            Assert.Equal(1, flushes); Assert.Equal(0, captures);
        }
        finally
        {
            release.Set();
            if (entered.Task.IsCompleted) await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    });

    [Fact]
    public Task DesktopReadyCancellationAndNativeFailureDoNotCapture() => OnSta(async () =>
    {
        using var transitions = CaptureWindowTransitions.Disable(); int flushes = 0;
        var failed = new DesktopCompositionSynchronizer(() => { Interlocked.Increment(ref flushes); return unchecked((int)0x80004005); });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transitions.WaitForHiddenDesktopAsync(cancellation.Token, failed));
        Assert.Equal(0, flushes);
        var error = await Assert.ThrowsAsync<CapturePreparationException>(() => transitions.WaitForHiddenDesktopAsync(TestContext.Current.CancellationToken, failed));
        Assert.Contains("无法同步桌面画面", error.Message); Assert.Equal(1, flushes);
    });
}
