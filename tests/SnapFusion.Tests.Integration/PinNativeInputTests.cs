using System.Windows.Input;
using System.Windows.Interop;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Theory]
    [InlineData(30, "flush")]
    [InlineData(-30, "flush")]
    [InlineData(30, "menu")]
    [InlineData(-30, "menu")]
    [InlineData(30, "close")]
    [InlineData(-30, "close")]
    public Task NativeWheelBurstHonorsAnchorAndMenuOrCloseCancelsQueuedResize(int delta, string finish) => OnSta(() =>
    {
        using var dpi = new TestDpiScope();
        var geometry = new DisplayGeometryService(); var anchor = geometry.GetCursorPosition();
        if (Keyboard.Modifiers != ModifierKeys.None || !geometry.GetDisplays().Any(display => display.WorkingArea.Contains(anchor)))
            Assert.Skip("The pointer is outside a work area or a physical modifier is held; no global input is changed.");
        using var manager = new PinManager(maxCount: 1, maxPixels: 320 * 200, maxSurfacePixels: 100_000);
        var bitmap = CreateImage(320, 200);
        var pin = manager.Create(bitmap, new PixelPoint(anchor.X - 80, anchor.Y - 60));
        Pump();
        nint handle = pin.WindowHandle;
        var before = pin.PhysicalBounds;
        Assert.Equal(1, pin.Zoom); Assert.True(before.Contains(anchor));
        int sizeMessages = 0;
        var source = HwndSource.FromHwnd(handle)!;
        nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        { if (message == 0x0005) sizeMessages++; return 0; }
        source.AddHook(Hook);
        try
        {
            int packedPoint = (anchor.X & 0xffff) | (anchor.Y << 16);
            int clientPoint = ((anchor.X - before.X) & 0xffff) | ((anchor.Y - before.Y) << 16);
            SendMessage(handle, 0x0200, 0, clientPoint);
            for (int index = 0; index < 8; index++)
            {
                RequireStableInput();
                SendMessage(handle, 0x020A, delta << 16, packedPoint); // WM_MOUSEWHEEL carries signed high-word delta.
                RequireStableInput();
            }
            Assert.True(pin.IsWheelZoomPending);
            Assert.Equal(0, sizeMessages); Assert.Equal(before, pin.PhysicalBounds);
            if (finish == "flush")
            {
                PumpFor(TimeSpan.FromMilliseconds(100));
                double zoom = Math.Pow(1.1, 8 * delta / 120d);
                int width = (int)Math.Round(320 * zoom), height = (int)Math.Round(200 * zoom);
                var expected = new PixelRect(anchor.X - (int)Math.Round((anchor.X - before.X) * (double)width / before.Width),
                    anchor.Y - (int)Math.Round((anchor.Y - before.Y) * (double)height / before.Height), width, height);
                Assert.Equal(zoom, pin.Zoom, 10); Assert.Equal(expected, pin.PhysicalBounds);
                Assert.Equal(1, sizeMessages); Assert.Equal((long)width * height, manager.SurfacePixels);
                Assert.Same(bitmap, pin.GetImage()); Assert.False(pin.IsWheelZoomPending);
            }
            else if (finish == "menu")
            {
                // Use the real right-button input sequence, including ContextMenuOpening cancellation.
                SendMessage(handle, 0x0200, 0, clientPoint);
                SendMessage(handle, 0x0204, 2, clientPoint);
                SendMessage(handle, 0x0205, 0, clientPoint);
                Pump();
                Assert.True(pin.ContextMenu!.IsOpen); Assert.False(pin.IsWheelZoomPending);
                PumpFor(TimeSpan.FromMilliseconds(100));
                Assert.Equal(1, pin.Zoom); Assert.Equal(before, pin.PhysicalBounds); Assert.Equal(0, sizeMessages);
                var menuSource = (HwndSource)System.Windows.PresentationSource.FromVisual(pin.ContextMenu)!;
                Assert.NotEqual(0, menuSource.Handle);
                var close = pin.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => Equals(item.Header, "关闭贴图"));
                var point = close.TranslatePoint(new System.Windows.Point(close.ActualWidth / 2, close.ActualHeight / 2), (System.Windows.UIElement)menuSource.RootVisual);
                point = menuSource.CompositionTarget.TransformToDevice.Transform(point);
                int menuPoint = ((int)Math.Round(point.X) & 0xffff) | ((int)Math.Round(point.Y) << 16);
                nint menuHandle = menuSource.Handle;
                SendMessage(menuHandle, 0x0200, 0, menuPoint);
                SendMessage(menuHandle, 0x0201, 1, menuPoint);
                SendMessage(menuHandle, 0x0202, 0, menuPoint);
                Pump(); Assert.False(IsWindow(handle));
            }
            // WM_CLOSE must drain pending wheel work and release native/image/surface ownership.
            if (finish != "menu") SendMessage(handle, 0x0010, 0, 0);
            PumpFor(TimeSpan.FromMilliseconds(100));
            Assert.False(IsWindow(handle)); Assert.Equal(0, pin.WindowHandle);
            Assert.False(pin.IsWheelZoomPending); Assert.Equal(0, manager.Count); Assert.Equal(0, manager.SurfacePixels);
            Assert.Null(pin.Content); Assert.Null(pin.ContextMenu);
            Assert.Throws<ObjectDisposedException>(() => pin.GetImage());
            var next = manager.Create(bitmap, before.Origin);
            Assert.Equal(320L * 200, manager.SurfacePixels);
            next.Close(); Assert.Equal(0, manager.SurfacePixels);

            void RequireStableInput()
            {
                if (geometry.GetCursorPosition() != anchor || Keyboard.Modifiers != ModifierKeys.None)
                    Assert.Skip("Physical input changed during the owned-window probe; anchor evidence is inconclusive.");
            }
        }
        finally { if (IsWindow(handle)) source.RemoveHook(Hook); }
    });
}
