using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class CaptureExtrasTests
{
    [Fact]
    public Task CountdownCompletesAfterThreeSecondsWithoutActivatingAndReleasesItsWindowAndEsc() => OnSta(async () =>
    {
        var window = new CaptureCountdownWindow(3);
        try
        {
            var elapsed = Stopwatch.StartNew();
            var finished = window.WaitAsync(TestContext.Current.CancellationToken);
            await Idle();
            nint hwnd = new WindowInteropHelper(window).Handle;
            Assert.True(IsWindow(hwnd));
            Assert.NotEqual(hwnd, GetForegroundWindow());
            Assert.False(window.ShowActivated);
            Assert.NotEqual(0, GetWindowLongPtr(hwnd, -20).ToInt64() & 0x08000000L);
            bool registeredEsc = Descendants<TextBlock>(window).Any(text => text.Text == "按 Esc 或点击下方按钮取消。");
            Assert.True(await finished.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken));
            Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(3));
            Assert.False(IsWindow(hwnd));
            if (registeredEsc)
            {
                using var after = new HotkeyService();
                Assert.True(after.TrySet(new Hotkey(0, 0x1B)), "Countdown did not release its temporary Esc registration.");
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public Task CancellationStopsEachSupportedDelayBeforeCapture(int seconds) => OnSta(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        var window = new CaptureCountdownWindow(seconds);
        try
        {
            var waiting = window.WaitAsync(cancellation.Token);
            await Idle();
            nint hwnd = new WindowInteropHelper(window).Handle;
            cancellation.Cancel();
            Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
            Assert.False(IsWindow(hwnd));
            Assert.False(await window.WaitAsync(TestContext.Current.CancellationToken));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ConflictingEscExplainsTheCancelButtonAndButtonReallyCancels() => OnSta(async () =>
    {
        using var blocker = new HotkeyService();
        // If another application already owns Esc the same fallback must apply; never unregister its binding.
        _ = blocker.TrySet(new Hotkey(0, 0x1B));
        var window = new CaptureCountdownWindow(10);
        try
        {
            var waiting = window.WaitAsync(TestContext.Current.CancellationToken);
            await Idle();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text.Contains("Esc 已被占用", StringComparison.Ordinal));
            var button = Assert.Single(Descendants<Button>(window));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task WindowLocalEscapeAndClosingBothCancelCountdown() => OnSta(async () =>
    {
        foreach (bool useEscape in new[] { true, false })
        {
            var window = new CaptureCountdownWindow(5);
            try
            {
                var waiting = window.WaitAsync(TestContext.Current.CancellationToken);
                await Idle();
                if (useEscape) RaiseKey(window, Key.Escape); else window.Close();
                Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public Task PickColorArrowsRemainStableDuringPointerPollingAndEnterReturnsExactFrozenPixel() => OnSta(async () =>
    {
        var frame = Fixture();
        var window = new CaptureOverlayWindow(frame, pickColor: true, aspectWidth: 16, aspectHeight: 9);
        try
        {
            var selected = window.SelectAsync();
            await Idle();
            var before = Assert.IsType<PixelRect>(window.SelectedBounds);
            Assert.Equal(1, before.Width); Assert.Equal(1, before.Height);
            RaiseKey(window, Key.Right); RaiseKey(window, Key.Down);
            var expected = new PixelRect(before.X + 1, before.Y + 1, 1, 1).ClampInside(frame.Bounds);
            Assert.Equal(expected, window.SelectedBounds);
            await Task.Delay(180, TestContext.Current.CancellationToken);
            Assert.Equal(expected, window.SelectedBounds);
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text.Contains(frame.GetPixel(expected.Origin).Hex, StringComparison.Ordinal));
            RaiseKey(window, Key.Enter);
            var result = await selected.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            Assert.NotNull(result); Assert.Equal(expected, result.Bounds);
            Assert.Equal(frame.GetPixel(expected.Origin), result.GetPixel(expected.Origin));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task PickColorMouseClickImmediatelyCompletesOnePixelAndEscapeNeverProducesAnImage() => OnSta(async () =>
    {
        var frame = Fixture();
        foreach (bool cancel in new[] { false, true })
        {
            var window = new CaptureOverlayWindow(frame, pickColor: true);
            try
            {
                var selected = window.SelectAsync();
                await Idle();
                var before = Assert.IsType<PixelRect>(window.SelectedBounds);
                if (cancel) RaiseKey(window, Key.Escape);
                else
                {
                    // Route an actual owned-HWND click through image space. A synthetic event at the
                    // physical cursor can land on the taller 200%-DPI toolbar and correctly be ignored.
                    nint handle = new WindowInteropHelper(window).Handle;
                    nint point = G02TestSupport.MakeLParam(3, frame.Height - 3);
                    SendMessage(handle, 0x0200, 0, point);
                    SendMessage(handle, 0x0201, 1, point);
                }
                var result = await selected.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
                if (cancel) Assert.Null(result);
                else
                {
                    Assert.NotNull(result); Assert.Equal(1, result.Width); Assert.Equal(1, result.Height);
                    Assert.Equal(before.Origin, result.Origin);
                    Assert.Equal(frame.GetPixel(before.Origin), result.GetPixel(result.Origin));
                }
            }
            finally { window.Close(); }
        }
    });

    private static CaptureFrame Fixture()
    {
        var cursor = new DisplayGeometryService().GetCursorPosition();
        const int width = 640, height = 480;
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            pixels[offset] = (byte)x; pixels[offset + 1] = (byte)y;
            pixels[offset + 2] = (byte)(x + y); pixels[offset + 3] = 255;
        }
        return new(new PixelPoint(cursor.X - width / 2, cursor.Y - height * 3 / 4), width, height, width * 4, pixels);
    }

    private static void RaiseKey(Window window, Key key) => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
        PresentationSource.FromVisual(window)!, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static async Task Idle()
    {
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(100, TestContext.Current.CancellationToken);
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception error) { completion.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion countdown and color test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
}
