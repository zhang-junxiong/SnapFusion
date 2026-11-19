using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static class PinWheelProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("PIN_WHEEL_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        using var pins = new PinManager(); var checks = new Dictionary<string, bool>();
        string? failure = null; double directMs = 0, enqueueMs = 0, completedMs = 0;
        int directSizes = 0, burstSizes = 0, heartbeats = 0;
        try
        {
            var bitmap = Pattern(); var pin = pins.Create(bitmap, new(80, 80)); pin.Topmost = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(150);
            double initialZoom = pin.Zoom; var anchor = pin.PhysicalBounds.Origin;
            var source = HwndSource.FromHwnd(pin.WindowHandle)!; int sizeMessages = 0;
            nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
            { if (message == 0x0005) sizeMessages++; return 0; }
            source.AddHook(Hook);
            try
            {
                var watch = Stopwatch.StartNew();
                for (int index = 0; index < 16; index++) pin.SetZoom(pin.Zoom * Math.Pow(1.1, -.25), anchor);
                directMs = watch.Elapsed.TotalMilliseconds; directSizes = sizeMessages;
                var reference = pin.GetSnapshot(); checks["direct-reference-has-sixteen-resizes"] = directSizes == 16;
                pin.SetZoom(initialZoom, anchor); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(150);
                sizeMessages = 0;
                var heartbeat = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(5) };
                heartbeat.Tick += (_, _) => { if (pin.IsWheelZoomPending) heartbeats++; };
                heartbeat.Start(); watch.Restart();
                try
                {
                    for (int index = 0; index < 16; index++) pin.HandleWheel(-30, anchor, false);
                    enqueueMs = watch.Elapsed.TotalMilliseconds;
                    checks["input-burst-does-not-resize-synchronously"] = pin.IsWheelZoomPending && pin.Zoom == initialZoom && sizeMessages == 0;
                    await WaitForWheel(pin); completedMs = watch.Elapsed.TotalMilliseconds; burstSizes = sizeMessages;
                }
                finally { heartbeat.Stop(); }
                checks["burst-has-one-native-resize"] = burstSizes == 1;
                checks["same-final-zoom-and-anchor"] = Math.Abs(pin.Zoom - reference.Zoom) < 1e-12 && pin.PhysicalBounds == reference.Bounds;
                checks["source-and-surface-budget-preserved"] = ReferenceEquals(bitmap, pin.GetImage()) && pin.GetImage().PixelWidth == 8000 &&
                    pins.SurfacePixels == (long)pin.PhysicalBounds.Width * pin.PhysicalBounds.Height;
                checks["dispatcher-progress-during-pending-input"] = heartbeats > 0;
                Snapshot(pin, Path.Combine(directory, "owned-wheel-result.png"));
                double beforeLock = pin.Zoom;
                pin.HandleWheel(120, anchor, false); pin.SetLocked(true); await Task.Delay(50);
                checks["lock-cancels-pending-zoom"] = !pin.IsWheelZoomPending && pin.Zoom == beforeLock;
                pin.SetOpacity(.5); pin.HandleWheel(30, anchor, true);
                checks["fractional-control-wheel-while-locked"] = Math.Abs(pin.Opacity - .5125) < 1e-12 && !pin.IsWheelZoomPending;
                pin.SetLocked(false); pin.HandleWheel(120, anchor, false); await WaitForWheel(pin);
                checks["unlock-allows-next-wheel-input"] = Math.Abs(pin.Zoom - beforeLock * 1.1) < 1e-12;
                pin.HandleWheel(120, anchor, false); nint handle = pin.WindowHandle;
                pin.Close(); await Task.Delay(50);
                checks["close-cancels-pending-and-releases-window"] = !pin.IsWheelZoomPending && !IsWindow(handle) && pins.Count == 0 && pins.SurfacePixels == 0;
            }
            finally { source.RemoveHook(Hook); }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { pins.CloseAll(); }
        bool passed = failure is null && checks.Count == 10 && checks.Values.All(value => value);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, checks, width = 8000, height = 4000, events = 16, deltaPerEvent = -30,
            directMs, enqueueMs, coalescedCompletedMs = completedMs, directSizes, burstSizes, heartbeats, failure, passed,
            limitations = new[] { "Generated pixels and owned non-topmost windows only; common wheel handler invoked with supplied coordinates, no physical input or clipboard.",
                "Single burst and synchronous reference sample; not continuous hardware input or final presentation latency.",
                "16ms is a scheduling request, not a frame-time guarantee. The final native resize still runs synchronously." }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
    private static async Task WaitForWheel(PinWindow pin)
    {
        var watch = Stopwatch.StartNew();
        while (pin.IsWheelZoomPending)
        { if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("OWNED_WHEEL_TIMEOUT"); await Task.Delay(5); }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
    private static void Snapshot(PinWindow pin, string path)
    {
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush((Visual)pin.Content), null, new Rect(0, 0, 640, 320));
        var image = new RenderTargetBitmap(640, 320, 96, 96, PixelFormats.Pbgra32); image.Render(visual); ImageTransfer.Save(image, path);
    }
    private static BitmapSource Pattern()
    {
        const int width = 8000, height = 4000; var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); bitmap.Freeze(); return bitmap;
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint handle);
}
