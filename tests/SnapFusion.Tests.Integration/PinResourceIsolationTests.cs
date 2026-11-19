using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed class PinResourceIsolationTests
{
    [Theory]
    [InlineData("none")]
    [InlineData("zoom")]
    [InlineData("opacity")]
    [InlineData("pass")]
    [InlineData("topmost")]
    [InlineData("hide-show")]
    [InlineData("transform")]
    [InlineData("all")]
    [InlineData("software")]
    [InlineData("plain-opaque")]
    [InlineData("plain-layered")]
    public async Task IsolateRenderedWindowResourceLifetime(string operation)
    {
        string report = string.Empty;
        await OnSta(() =>
        {
            nint previousDpi = SetThreadDpiAwarenessContext(new nint(-4));
            Assert.NotEqual(nint.Zero, previousDpi);
            try
            {
                using var process = Process.GetCurrentProcess();
                using var manager = new PinManager();
                var warmup = manager.Create(Fixture());
                PumpFor(TimeSpan.FromMilliseconds(200)); DwmFlush();
                warmup.Close();
                Settle(collect: false);
                uint before = GetGuiResources(process.Handle, 0);
                var plain = new List<Window>();
                for (int index = 0; index < 10; index++)
                {
                    if (operation.StartsWith("plain-", StringComparison.Ordinal))
                    {
                        var window = new Window
                        {
                            Width = 128, Height = 72, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                            AllowsTransparency = operation == "plain-layered", Background = Brushes.Transparent,
                            ShowActivated = false, ShowInTaskbar = false,
                            Content = new Image { Source = Fixture() }
                        };
                        window.Show(); plain.Add(window);
                    }
                    else
                    {
                        var pin = manager.Create(Fixture());
                        if (operation == "software")
                        {
                            var target = HwndSource.FromHwnd(pin.WindowHandle)?.CompositionTarget;
                            Assert.NotNull(target);
                            target.RenderMode = RenderMode.SoftwareOnly;
                        }
                    }
                }
                PumpFor(TimeSpan.FromMilliseconds(200)); DwmFlush();
                foreach (var pin in manager.Windows)
                {
                    if (operation is "zoom" or "all") pin.SetZoom(.75);
                    if (operation is "opacity" or "all") pin.SetOpacity(.75);
                    if (operation is "pass" or "all") { pin.SetPassThrough(true); pin.SetPassThrough(false); }
                    if (operation is "topmost" or "all") pin.Topmost = false;
                    if (operation is "transform" or "all") { pin.Rotate90(); pin.Mirror(); }
                }
                if (operation is "hide-show" or "all") { manager.ToggleVisibility(); manager.ToggleVisibility(); }
                PumpFor(TimeSpan.FromMilliseconds(200)); DwmFlush();
                uint live = GetGuiResources(process.Handle, 0);
                manager.CloseAll();
                foreach (var window in plain)
                {
                    if (window.Content is Image view) view.Source = null;
                    window.Content = null; window.Close();
                }
                plain.Clear();
                Settle(collect: false);
                uint afterSettle = GetGuiResources(process.Handle, 0);
                Settle(collect: true);
                uint afterCollection = GetGuiResources(process.Handle, 0);
                report = $"{operation}: before={before}, live={live}, after close without GC={afterSettle}, after GC={afterCollection}; no sentinel or rendering pulse; first-batch shared-cache allowance=16, five-batch fixed-baseline stability checked separately";
                // The raw hardware-layered WPF window is an observational control, not the product pin path.
                if (operation != "plain-layered") Assert.True(afterSettle <= before + 16, report);
            }
            finally { SetThreadDpiAwarenessContext(previousDpi); }
        });
        TestContext.Current.TestOutputHelper?.WriteLine(report);
    }

    private static void Settle(bool collect)
    {
        PumpFor(TimeSpan.FromMilliseconds(200)); DwmFlush();
        if (collect) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        PumpFor(TimeSpan.FromMilliseconds(200)); DwmFlush();
    }

    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static BitmapSource Fixture()
    {
        byte[] pixels = new byte[128 * 72 * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 83; pixels[offset + 1] = 151; pixels[offset + 2] = 219; pixels[offset + 3] = 255;
        }
        var image = BitmapSource.Create(128, 72, 96, 96, PixelFormats.Bgra32, null, pixels, 128 * 4);
        image.Freeze(); return image;
    }

    private static async Task OnSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "SnapFusion pin resource isolation" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
