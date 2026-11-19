using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static class PinCapacityProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("PIN_CAPACITY_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        using var process = Process.GetCurrentProcess(); using var pins = new PinManager();
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); string? failure = null;
        var displayEnumerationMs = new List<double>();
        Resource? baseline = null; long observedPeakPrivate = 0, observedPeakWorkingSet = 0;
        try
        {
            var work = new PixelRect(-7680, 0, 7680, 4280);
            var placement = PinPlacement.Fit(8000, 4000, new(-100, 0), work, PinManager.MaximumSurfacePixelsPerWindow);
            checks["synthetic-8k-placement-within-budget"] = work.Contains(placement.Bounds) &&
                (long)placement.Bounds.Width * placement.Bounds.Height <= PinManager.MaximumSurfacePixelsPerWindow && placement.Zoom < .96;
            Warm(pins); await Settle(); pins.CloseAll(); await Settle(); baseline = Read(process);
            for (int sample = 0; sample < 5; sample++)
            {
                var watch = Stopwatch.StartNew(); _ = new SnapFusion.Capture.Windows.DisplayGeometryService().GetDisplays();
                displayEnumerationMs.Add(watch.Elapsed.TotalMilliseconds);
            }
            foreach (var phase in new[] { "two-32mp-first", "two-32mp-repeat", "twenty-3.2mp" })
            {
                int count = phase.StartsWith("twenty", StringComparison.Ordinal) ? 20 : 2;
                int width = count == 20 ? 1600 : 8000, height = count == 20 ? 2000 : 4000;
                var watch = Stopwatch.StartNew(); var references = CreateBatch(pins, width, height, count);
                await Settle(); double presentedMs = watch.Elapsed.TotalMilliseconds;
                var live = Read(process); Observe(live);
                long actualSurface = pins.Windows.Sum(pin => (long)pin.PhysicalBounds.Width * pin.PhysicalBounds.Height);
                checks[phase + "-full-source-and-surface-budget"] = pins.Count == count && actualSurface == pins.SurfacePixels &&
                    pins.SurfacePixels <= PinManager.DefaultMaximumTotalSurfacePixels && pins.Windows.All(pin =>
                    pin.GetImage().PixelWidth == width && pin.GetImage().PixelHeight == height &&
                    (long)pin.PhysicalBounds.Width * pin.PhysicalBounds.Height <= PinManager.MaximumSurfacePixelsPerWindow);
                bool rejected = false; try { pins.Create(Pattern(1, 1)); } catch (InvalidOperationException) { rejected = true; }
                checks[phase + "-rejects-source-overflow"] = rejected && pins.Count == count && pins.SurfacePixels == actualSurface;
                bool nativeSizeFeedback = true;
                var actionTimes = new List<double>(); var zoomTimes = new List<double>(); var opacityTimes = new List<double>();
                foreach (var pin in pins.Windows)
                {
                    int sizeMessages = 0;
                    var source = System.Windows.Interop.HwndSource.FromHwnd(pin.WindowHandle)!;
                    nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
                    { if (message == 0x0005) sizeMessages++; return 0; }
                    source.AddHook(Hook);
                    try
                    {
                        watch.Restart(); pin.SetZoom(pin.Zoom * .9); double zoomMs = watch.Elapsed.TotalMilliseconds;
                        pin.SetOpacity(.8); double totalMs = watch.Elapsed.TotalMilliseconds;
                        zoomTimes.Add(zoomMs); opacityTimes.Add(totalMs - zoomMs); actionTimes.Add(totalMs);
                        var bounds = pin.PhysicalBounds;
                        uint dpi = new SnapFusion.Capture.Windows.DisplayGeometryService().GetDpiForWindow(pin.WindowHandle);
                        nativeSizeFeedback &= sizeMessages == 1 && Math.Abs(pin.Width - bounds.Width * 96d / dpi) < .000001 &&
                            Math.Abs(pin.Height - bounds.Height * 96d / dpi) < .000001;
                    }
                    finally { source.RemoveHook(Hook); }
                }
                checks[phase + "-single-native-size-feedback"] = nativeSizeFeedback;
                await Settle(); var afterActions = Read(process); Observe(afterActions);
                nint[] handles = pins.Windows.Select(pin => pin.WindowHandle).ToArray(); pins.CloseAll(); await Settle();
                var afterCloseWithoutGc = Read(process);
                checks[phase + "-closed-hwnds-and-capacity"] = handles.All(handle => !IsWindow(handle)) && pins.Count == 0 && pins.SurfacePixels == 0;
                // Diagnostic-only collection distinguishes retained objects from managed/native cleanup deferral.
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Settle(); var afterDiagnosticGc = Read(process);
                checks[phase + "-source-and-window-released"] = references.Windows.All(reference => !reference.TryGetTarget(out _)) && references.Images.All(reference => !reference.TryGetTarget(out _));
                checks[phase + "-gdi-reclaimed-without-gc"] = afterCloseWithoutGc.Gdi <= baseline.Gdi + 16;
                samples.Add(new { phase, width, height, count, totalSourcePixels = (long)width * height * count,
                    presentedMs, live, afterActions, afterCloseWithoutGc, afterDiagnosticGc,
                    actionP95Ms = actionTimes.Order().ElementAt((int)Math.Ceiling(actionTimes.Count * .95) - 1),
                    zoomP95Ms = zoomTimes.Order().ElementAt((int)Math.Ceiling(zoomTimes.Count * .95) - 1),
                    opacityP95Ms = opacityTimes.Order().ElementAt((int)Math.Ceiling(opacityTimes.Count * .95) - 1), zoomTimes, opacityTimes });
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { pins.CloseAll(); }
        checks["finished-with-no-pins"] = pins.Count == 0 && pins.SurfacePixels == 0;
        bool passed = failure is null && checks.Count == 20 && checks.Values.All(value => value);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, checks, baseline, samples, displayEnumerationMs, observedPeakPrivateBytes = observedPeakPrivate,
            observedPeakWorkingSet, failure, passed,
            limitations = new[] { "Generated images and owned non-topmost windows only; no clipboard or physical input.",
                "8K work area is arithmetic simulation, not an 8K display test. Native windows use the current physical display.",
                "API timing is not end-to-end input latency. Resources are snapshots, not continuous peak sampling or long-term stability.",
                "Diagnostic GC is not product behavior; both pre-GC and post-GC memory are reported. Active 64MP memory is not the idle 150MB target." }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
        void Observe(Resource resource) { observedPeakPrivate = Math.Max(observedPeakPrivate, resource.PrivateBytes); observedPeakWorkingSet = Math.Max(observedPeakWorkingSet, resource.WorkingSet); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Warm(PinManager pins) { var pin = pins.Create(Pattern(320, 180), new(50, 50)); pin.Topmost = false; }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static References CreateBatch(PinManager pins, int width, int height, int count)
    {
        var windows = new List<WeakReference<PinWindow>>(); var images = new List<WeakReference<BitmapSource>>();
        for (int index = 0; index < count; index++)
        {
            var bitmap = Pattern(width, height); var pin = pins.Create(bitmap, new(80 + index % 5 * 20, 80 + index / 5 * 20)); pin.Topmost = false;
            windows.Add(new(pin)); images.Add(new(bitmap));
        }
        return new(windows.ToArray(), images.ToArray());
    }
    private sealed record References(WeakReference<PinWindow>[] Windows, WeakReference<BitmapSource>[] Images);
    private static async Task Settle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(150); DwmFlush(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
    private static Resource Read(Process process) { process.Refresh(); return new(process.PrivateMemorySize64, process.WorkingSet64, process.HandleCount, GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1)); }
    private sealed record Resource(long PrivateBytes, long WorkingSet, int Handles, uint Gdi, uint User);
    private static BitmapSource Pattern(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flag);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
