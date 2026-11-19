using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task OrdinaryQuickSurfacePresentsFrozenPixelsAndOwnsAdjacentGapAndToolbarCorners() => OnSta(async () =>
    {
        var scene = NewNativeSurfaceBackdrop();
        var session = InputSession(100, 60);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            nint own = new WindowInteropHelper(window).Handle, behind = new WindowInteropHelper(scene).Handle;
            Assert.False(window.AllowsTransparency);
            Assert.Equal(0, (long)GetInlineWindowStyle(own, -20) & 0x00080000); // WS_EX_LAYERED
            var roi = session.Selection; var bar = window.ToolbarBounds;
            Assert.True(bar.Y > roi.Bottom || bar.Bottom < roi.Y, "The fixture must expose a genuine toolbar gap.");
            int x = Math.Clamp(roi.X + roi.Width / 2, bar.X + 20, bar.Right - 20);
            var gap = new PixelPoint(x, bar.Y > roi.Bottom ? (roi.Bottom + bar.Y) / 2 : (bar.Bottom + roi.Y) / 2);
            var corner = new PixelPoint(bar.X + 1, bar.Y + 1);
            var image = new PixelPoint(roi.X + roi.Width / 2, roi.Y + roi.Height / 2);
            Assert.Equal(own, NativeSurfaceAt(gap));
            Assert.Equal(own, NativeSurfaceAt(corner));
            Assert.Equal(own, NativeSurfaceAt(image));
            await WaitForOwnedScreenPixel(gap, 0x002F2826, own);
            await WaitForOwnedScreenPixel(corner, 0x002F2826, own);
            await WaitForOwnedScreenPixel(image, 0x00AC6824, own);
            Assert.Equal(behind, NativeSurfaceAt(new(roi.Right + 30, roi.Y + 10)));

            // Range handles and the short bridge are owned; unrelated desktop
            // outside the selection and toolbar remains outside this HWND.
            await NativeClick(window, "调整范围");
            bar = window.ToolbarBounds;
            int handleOffset = Math.Max(2, (int)Math.Round(window.Scale * 2));
            var handle = new PixelPoint(roi.X + roi.Width / 2, bar.Y > roi.Bottom ? roi.Bottom + handleOffset : roi.Y - handleOffset);
            Assert.Equal(own, NativeSurfaceAt(handle));
            await WaitForOwnedScreenPixel(handle, 0x00FFFFFF, own);
            Assert.Equal(own, NativeSurfaceAt(new(bar.X + 1, bar.Y + 1)));
            await NativeClick(window, "文字");
            Assert.Contains("文字工具", window.StatusText);
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }
    });

    [Fact]
    public Task OrdinaryQuickRangeExpansionShowsOpaquePendingAndThenOnlyFrozenPixels() => OnSta(async () =>
    {
        var scene = NewNativeSurfaceBackdrop();
        var session = InputSession(100, 60);
        var original = session.Selection;
        var window = new QuickEditWindow(session, NoOutputServices());
        using var pointer = new NativeSurfacePointer();
        int moves = 0;
        window.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler((_, args) =>
        {
            if (++moves <= 12) ReportState($"move {moves}: local={args.GetPosition(window)}");
        }), true);
        try
        {
            _ = window.RunAsync(); await Ready(window); await NativeClick(window, "调整范围");
            var target = new PixelPoint(original.X - 20, original.Y - 30);
            await NativeMouse(window, 0x0201, ImagePoint(window, 1, 1), 1);
            await NativeMouse(window, 0x0200, Local(target), 1);
            // A captured native window receives real queued WM_MOUSEMOVE after its
            // geometry changes. Keep the physical cursor at this already-owned
            // drag target while awaiting presentation, just as an actual drag does.
            await pointer.MoveAsync(target, new WindowInteropHelper(window).Handle);
            Assert.True(window.IsMouseCaptured);
            Assert.Equal(original, session.Selection);
            ReportState("after controlled expansion");
            var newlyExposed = new PixelPoint(original.X + 15, original.Y - 10);
            nint own = new WindowInteropHelper(window).Handle;
            try { await WaitForOwnedScreenPixel(newlyExposed, 0x004F4F2F, own); } // DarkSlateGray, not the magenta desktop.
            catch { ReportState("pending pixel failure"); throw; }
            await NativeMouse(window, 0x0202, Local(target), 0);
            await window.PreviewReady;
            Assert.Equal(new PixelRect(target.X, target.Y, original.Width + 20, original.Height + 30), session.OutputBounds);
            await WaitForOwnedScreenPixel(newlyExposed, 0x00AC6824, own);
            session.Document.Undo();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PreviewReady;
            Assert.Equal(original, session.OutputBounds);
            Assert.False(session.Document.CanUndo);
            Assert.Equal(own, NativeSurfaceAt(newlyExposed)); // Expanded backing remains opaque after Undo.

            Point Local(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
                (point.Y - window.WindowBounds.Y) / window.Scale);
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }

        void ReportState(string stage)
        {
            G02TestSupport.GetCursorPos(out var cursor);
            var shade = Descendants<System.Windows.Shapes.Path>(window).SingleOrDefault(path => ReferenceEquals(path.Fill, Brushes.DarkSlateGray));
            var toolbar = Descendants<Border>(window).FirstOrDefault(border => border.CornerRadius.TopLeft == 10);
            string actualToolbar = toolbar is { IsVisible: true } ? $"{toolbar.PointToScreen(new())}/{toolbar.ActualWidth},{toolbar.ActualHeight}" : "not visible";
            TestContext.Current.TestOutputHelper?.WriteLine($"NativeSurface {stage}; cursor={cursor.X},{cursor.Y}; window={window.WindowBounds}; toolbar={window.ToolbarBounds}; actualToolbar={actualToolbar}; shade={shade?.Visibility}/{shade?.Data?.Bounds}; captured={window.IsMouseCaptured}");
        }
    });

    [Fact]
    public Task FailedInitialSurfaceCreationClosesItsHwndAndSession() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        nint created = 0;
        window.SourceInitialized += (_, _) =>
        {
            created = new WindowInteropHelper(window).Handle;
            throw new InvalidOperationException("owned native initialization failure");
        };
        var error = Assert.Throws<InvalidOperationException>(() => { _ = window.RunAsync(TestContext.Current.CancellationToken); });
        Assert.Equal("owned native initialization failure", error.Message);
        await window.CleanupTask;
        Assert.NotEqual(0, created);
        Assert.False(G02TestSupport.IsWindow(created));
        Assert.False(window.IsVisible);
        Assert.Equal(CaptureSessionState.Closed, session.State);
    });

    private static Window NewNativeSurfaceBackdrop()
    {
        var bounds = new DisplayGeometryService().GetVirtualBounds();
        var scene = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.Magenta };
        scene.Show();
        Assert.True(G02TestSupport.SetWindowPos(new WindowInteropHelper(scene).Handle, new nint(-1),
            bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010));
        return scene;
    }

    private static nint NativeSurfaceAt(PixelPoint point) => G02TestSupport.WindowFromPoint(
        new G02TestSupport.NativePoint { X = point.X, Y = point.Y });

    private sealed class NativeSurfacePointer : IDisposable
    {
        private readonly PixelPoint original = Read();
        private PixelPoint? last;
        public async Task MoveAsync(PixelPoint target, nint owner)
        {
            PixelPoint previous = last ?? original;
            if (Read() != previous) throw new InvalidOperationException("User moved the pointer; owned native drag stopped.");
            Assert.Equal(owner, NativeSurfaceAt(target));
            if (target == previous) return;
            Assert.True(SetSurfaceCursorPos(target.X, target.Y));
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                PixelPoint current = Read();
                if (current == target) { last = target; Assert.Equal(owner, NativeSurfaceAt(target)); return; }
                if (current != previous) throw new InvalidOperationException("User moved the pointer during the owned drag.");
                Assert.True(elapsed.Elapsed < TimeSpan.FromMilliseconds(500), "The owned pointer move was not observed.");
                await Dispatcher.Yield(DispatcherPriority.Input);
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        }
        public void Dispose()
        {
            // Do not overwrite a user's intervening mouse movement.
            if (last is { } expected && Read() == expected) SetSurfaceCursorPos(original.X, original.Y);
        }
        private static PixelPoint Read()
        {
            Assert.True(G02TestSupport.GetCursorPos(out var current));
            return new(current.X, current.Y);
        }
    }

    private static async Task WaitForOwnedScreenPixel(PixelPoint point, uint expected, nint owner)
    {
        var elapsed = Stopwatch.StartNew();
        uint actual;
        do
        {
            Assert.Equal(owner, NativeSurfaceAt(point));
            nint dc = GetSurfaceScreenDC(0);
            Assert.NotEqual(0, dc);
            try { actual = GetSurfacePixel(dc, point.X, point.Y); }
            finally { ReleaseSurfaceScreenDC(0, dc); }
            if (actual == expected) return;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            G02TestSupport.DwmFlush();
            await Task.Delay(1, TestContext.Current.CancellationToken);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Fail($"Owned pixel {point} expected COLORREF {expected:X6}, got {actual:X8} after {elapsed.ElapsedMilliseconds} ms.");
    }

    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern nint GetSurfaceScreenDC(nint window);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int ReleaseSurfaceScreenDC(nint window, nint dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint GetSurfacePixel(nint dc, int x, int y);
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSurfaceCursorPos(int x, int y);
}
