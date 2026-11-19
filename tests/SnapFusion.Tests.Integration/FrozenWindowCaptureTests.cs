using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class FrozenWindowCaptureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeSelectionKeepsFrozenPixelsAfterSourceChangesOrCloses(bool closeSource)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(-4); var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                var source = new Window { Width = 320, Height = 200, Left = 100, Top = 100, WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false, Background = Brushes.Red };
                CaptureOverlayWindow? overlay = null;
                try
                {
                    source.Show(); await Settle(); nint sourceHandle = new WindowInteropHelper(source).Handle;
                    Assert.True(GetWindowRect(sourceHandle, out var rect));
                    var bounds = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                    var center = new PixelPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                    var capture = new GdiCaptureProvider();
                    var frozen = await capture.CaptureAsync(new CaptureRequest(bounds), TestContext.Current.CancellationToken);
                    Assert.Equal(new PixelColor(255, 0, 0, 255), frozen.GetPixel(center));
                    overlay = new CaptureOverlayWindow(frozen); var selected = overlay.SelectAsync(); await Settle();
                    nint overlayHandle = new WindowInteropHelper(overlay).Handle;
                    if (closeSource) source.Close(); else source.Background = Brushes.Lime;
                    await Settle();
                    SendKey(overlayHandle, 0x27);
                    await UntilAsync(() => overlay.SelectedBounds is not null);
                    var initial = overlay.SelectedBounds!.Value;
                    // Arrow initialization may select a hovered window, rather than a single pixel.
                    var desired = new PixelPoint(Math.Clamp(center.X - initial.Width / 2, bounds.X, bounds.Right - initial.Width),
                        Math.Clamp(center.Y - initial.Height / 2, bounds.Y, bounds.Bottom - initial.Height));
                    for (int i = 0; i < Math.Abs(desired.X - initial.X); i++) SendKey(overlayHandle, desired.X < initial.X ? 0x25 : 0x27);
                    for (int i = 0; i < Math.Abs(desired.Y - initial.Y); i++) SendKey(overlayHandle, desired.Y < initial.Y ? 0x26 : 0x28);
                    await UntilAsync(() => overlay.SelectedBounds?.Origin == desired);
                    Assert.True(overlay.SelectedBounds!.Value.Contains(center));
                    SendKey(overlayHandle, 0x0D);
                    var result = await selected.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
                    Assert.NotNull(result); Assert.Equal(new PixelColor(255, 0, 0, 255), result.GetPixel(center));
                    Assert.False(IsWindow(overlayHandle));
                    if (closeSource) Assert.False(IsWindow(sourceHandle));
                    else
                    {
                        await Settle(); var changed = await capture.CaptureAsync(new CaptureRequest(bounds), TestContext.Current.CancellationToken);
                        Assert.Equal(new PixelColor(0, 255, 0, 255), changed.GetPixel(center));
                        Assert.Equal(new PixelColor(255, 0, 0, 255), frozen.GetPixel(center));
                    }
                    completed.TrySetResult();
                }
                catch (Exception error) { completed.TrySetException(error); }
                finally { overlay?.Close(); source.Close(); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }
    private static async Task Settle()
    { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(200, TestContext.Current.CancellationToken); Marshal.ThrowExceptionForHR(DwmFlush()); }
    private static async Task UntilAsync(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready()) { Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3)); await Task.Delay(10, TestContext.Current.CancellationToken); }
    }
    private static void SendKey(nint hwnd, int key)
    { Assert.True(PostMessage(hwnd, 0x0100, key, 1)); Assert.True(PostMessage(hwnd, 0x0101, key, unchecked((nint)0xC0000001))); }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out Rect rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
