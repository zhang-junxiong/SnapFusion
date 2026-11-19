using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

/// <summary>G04: mixed 20-pin content/display independence and a continuous native wheel burst.</summary>
public sealed class PinTwentyInteractionTests
{
    [Fact]
    public Task MixedTwentyPinsPreserveSourceContentAndDisplayIndependence() => OnSta(() =>
    {
        using var dpi = new TestDpiScope();
        using var manager = new PinManager();
        var work = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
        var fixtures = new List<(BitmapSource Source, byte[] Pixels)>();
        var handles = new List<nint>();
        for (int index = 0; index < 20; index++)
        {
            (int width, int height) = (index % 5) switch
            {
                0 => (40, 30), 1 => (30, 40), 2 => (120, 20), 3 => (20, 120), _ => (64, 64)
            };
            var source = Fixture(width, height, (byte)(index * 12 % 256));
            fixtures.Add((source, Pixels(source)));
            var pin = manager.Create(source, new PixelPoint(work.X + 20 + index % 5 * 140, work.Y + 20 + index / 5 * 130));
            handles.Add(pin.WindowHandle);
            Assert.True(IsWindow(pin.WindowHandle));
            Assert.Equal(source.PixelWidth, pin.GetImage().PixelWidth);
            Assert.Equal(source.PixelHeight, pin.GetImage().PixelHeight);
            Assert.Equal(fixtures[^1].Pixels, Pixels(pin.GetImage()));
            var before = pin.PhysicalBounds; double zoom = pin.Zoom;
            Assert.Equal((int)Math.Round(source.PixelWidth * zoom), before.Width);
            Assert.Equal((int)Math.Round(source.PixelHeight * zoom), before.Height);

            pin.SetZoom(zoom * 1.5, new PixelPoint(before.X + before.Width / 2, before.Y + before.Height / 2));
            Assert.Equal(source.PixelWidth, pin.GetImage().PixelWidth);
            Assert.Equal(source.PixelHeight, pin.GetImage().PixelHeight);
            Assert.Equal(fixtures[^1].Pixels, Pixels(pin.GetImage()));
            Assert.Equal(fixtures[^1].Pixels, Pixels(source));
            Assert.True(pin.PhysicalBounds.Width > before.Width || pin.PhysicalBounds.Height > before.Height);
        }
        Assert.Equal(20, manager.Count);
        manager.CloseAll(); Pump();
        Assert.Equal(0, manager.Count);
        Assert.Equal(0, manager.SurfacePixels);
        Assert.All(handles, handle => Assert.False(IsWindow(handle)));
        Assert.All(fixtures, fixture => Assert.Equal(fixture.Pixels, Pixels(fixture.Source)));
    });

    [Fact]
    public Task TwentyPinNativeWheelBurstAppliesOneFinalSizePerWindow() => OnSta(() =>
    {
        using var dpi = new TestDpiScope();
        var geometry = new DisplayGeometryService();
        var cursor = geometry.GetCursorPosition();
        Assert.Contains(geometry.GetDisplays(), display => display.WorkingArea.Contains(cursor));
        using var manager = new PinManager();
        var pins = new List<(PinWindow Pin, PixelRect Before, PixelPoint Anchor)>();
        var hooks = new List<(HwndSource Source, HwndSourceHook Hook)>();
        var sizeCounts = new Dictionary<nint, int>();
        try
        {
            var work = geometry.GetDisplays()[0].WorkingArea;
            for (int index = 0; index < 20; index++)
                pins.Add((manager.Create(Fixture(100, 80, (byte)(index * 9)),
                    new PixelPoint(work.X + 20 + index % 5 * 160, work.Y + 20 + index / 5 * 150)), default, default));
            Pump();
            Assert.Equal(20, manager.Count);
            for (int index = 0; index < pins.Count; index++)
            {
                var (pin, _, _) = pins[index];
                var before = pin.PhysicalBounds;
                var anchor = new PixelPoint(before.X + Math.Max(1, before.Width / 2), before.Y + Math.Max(1, before.Height / 2));
                pins[index] = (pin, before, anchor);
                var source = HwndSource.FromHwnd(pin.WindowHandle)!;
                HwndSourceHook hook = (nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
                {
                    if (message == 0x0005) sizeCounts[hwnd] = sizeCounts.GetValueOrDefault(hwnd) + 1;
                    return 0;
                };
                source.AddHook(hook); hooks.Add((source, hook));
            }
            var elapsed = Stopwatch.StartNew();
            foreach (var (pin, _, anchor) in pins)
            {
                if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None)
                    Assert.Skip("A physical modifier is held; the sender path would change opacity instead of zoom.");
                for (int burst = 0; burst < 4; burst++) pin.HandleWheel(30, anchor, false);
                Assert.True(pin.IsWheelZoomPending);
            }
            PumpFor(TimeSpan.FromMilliseconds(150));
            elapsed.Stop();
            foreach (var (pin, before, anchor) in pins)
            {
                Assert.False(pin.IsWheelZoomPending);
                Assert.Equal(1.1, pin.Zoom, 10);
                int width = (int)Math.Round(100 * 1.1), height = (int)Math.Round(80 * 1.1);
                int expectedX = anchor.X - (int)Math.Round((anchor.X - before.X) * (double)width / before.Width);
                int expectedY = anchor.Y - (int)Math.Round((anchor.Y - before.Y) * (double)height / before.Height);
                Assert.Equal(new PixelRect(expectedX, expectedY, width, height), pin.PhysicalBounds);
                Assert.Equal(1, sizeCounts.GetValueOrDefault(pin.WindowHandle));
            }
            Assert.Equal(20, manager.Count);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"20-pin handle-wheel burst: {pins.Count * 4} model wheel deltas, final geometry for 20 windows, elapsed={elapsed.Elapsed.TotalMilliseconds:0.###}ms (single local sample, not P95; native one-pin routing is covered by NativeWheelBurst).");
        }
        finally
        {
            foreach (var (source, hook) in hooks) source.RemoveHook(hook);
            manager.CloseAll(); Pump();
        }
    });

    private static BitmapSource Fixture(int width, int height, byte alpha)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                pixels[index] = (byte)(x * 7 + y); pixels[index + 1] = (byte)(y * 11 + x); pixels[index + 2] = (byte)(x + y);
                pixels[index + 3] = y % 7 == 0 ? (byte)0 : alpha;
            }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze(); return image;
    }

    private static byte[] Pixels(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    private static void PumpFor(TimeSpan interval)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static async Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(() =>
            {
                try { action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    private sealed class TestDpiScope : IDisposable
    {
        private readonly nint previous = SetThreadDpiAwarenessContext(new nint(-4));
        public TestDpiScope() => Assert.NotEqual(nint.Zero, previous);
        public void Dispose() => SetThreadDpiAwarenessContext(previous);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
