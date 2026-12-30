using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Diagnostics;

internal static class DisplayConversionProbe
{
    internal static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var path = Path.Combine(output, "report.json");
        if (File.Exists(path)) throw new IOException("报告已存在。");
        var measurements = new List<object>();
        bool allMatched = true;
        foreach (var (width, height) in new[] { (2560, 1440), (3840, 2160), (7680, 2160) })
        {
            int stride = checked(width * 4);
            byte[] pixels = new byte[stride * height];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(i / 4);
                pixels[i + 1] = (byte)(i / stride * 3);
                pixels[i + 2] = (byte)(i / 128);
                pixels[i + 3] = 255;
            }
            var known = new CaptureFrame(default, width, height, stride, pixels);
            var scanned = new CaptureFrame(default, width, height, stride, pixels);
            bool matched = Verify(known, pixels, PixelFormats.Bgr32, skipScanExperiment: true) && Verify(scanned, pixels, PixelFormats.Bgr32);
            allMatched &= matched;
            var normal = new double[30];
            var optimized = new double[30];
            for (int i = 0; i < 30; i++)
            {
                // Alternate order to balance thermal and cache effects. Both branches convert
                // the same buffer with the same formatter. Release previous native bitmaps outside timing.
                if ((i & 1) == 0) { normal[i] = Sample(scanned); optimized[i] = Sample(known, skipScanExperiment: true); }
                else { optimized[i] = Sample(known, skipScanExperiment: true); normal[i] = Sample(scanned); }
            }
            measurements.Add(new
            {
                width, height, pixelsMatched = matched, scanMs = normal, knownOpaqueMs = optimized,
                scanP50Ms = DesktopTimingProbe.Percentile(normal, .50), scanP95Ms = DesktopTimingProbe.Percentile(normal, .95),
                knownP50Ms = DesktopTimingProbe.Percentile(optimized, .50), knownP95Ms = DesktopTimingProbe.Percentile(optimized, .95)
            });
        }
        byte[] translucent = [17, 29, 63, 87, 45, 55, 65, 255];
        bool alphaPreserved = Verify(new CaptureFrame(default, 2, 1, 8, translucent), translucent, PixelFormats.Bgra32);
        var report = new
        {
            version = typeof(DisplayConversionProbe).Assembly.GetName().Version?.ToString(), runtime = Environment.Version.ToString(),
            virtualProcessors = Environment.ProcessorCount, os = Environment.OSVersion.VersionString,
            scope = "Production ImageTransfer.ToDisplayBitmap versus a diagnostic-only alternative that skips scanning before allocating and freezing the WPF bitmap. Synthetic memory, two untimed pixel-check warmups, 30 alternating paired conversions. GC collected outside each timed section. Does not measure keyboard, GDI readback, desktop presentation, or physical frames.",
            alphaPreserved, measurements
        };
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return allMatched && alphaPreserved ? 0 : 1;
    }

    private static double Sample(CaptureFrame frame, bool skipScanExperiment = false)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long start = Stopwatch.GetTimestamp();
        var image = MakeDisplayBitmap(frame, skipScanExperiment);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        GC.KeepAlive(image);
        return elapsed;
    }

    // Experimental control kept only in the diagnostic. Production retains opacity detection.
    private static BitmapSource MakeDisplayBitmap(CaptureFrame frame, bool skipScanExperiment)
    {
        if (!skipScanExperiment) return ImageTransfer.ToDisplayBitmap(frame);
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.Bgra32, frame.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static bool Verify(CaptureFrame frame, byte[] expected, PixelFormat format, bool skipScanExperiment = false)
    {
        BitmapSource bitmap = MakeDisplayBitmap(frame, skipScanExperiment);
        if (bitmap.Format != format) return false;
        byte[] row = new byte[frame.Width * 4];
        for (int y = 0; y < frame.Height; y++)
        {
            bitmap.CopyPixels(new Int32Rect(0, y, frame.Width, 1), row, row.Length, 0);
            var original = expected.AsSpan(y * frame.Stride, row.Length);
            if (format == PixelFormats.Bgra32)
            {
                if (!original.SequenceEqual(row)) return false;
            }
            else
            {
                // The fourth BGR32 channel is padding.
                for (int x = 0; x < row.Length; x += 4)
                    if (row[x] != original[x] || row[x + 1] != original[x + 1] || row[x + 2] != original[x + 2]) return false;
            }
        }
        return true;
    }
}