using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Editor;

namespace SnapFusion.App.Diagnostics;

/// <summary>Opt-in synthetic rendering profile. No windows, desktop capture, clipboard or user images.</summary>
public static class PrivacyPerformanceProbe
{
    public static async Task<int> RunAsync(string directory, int width, int height)
    {
        if (width < 64 || height < 64 || (long)width * height > ImageTransfer.MaximumImagePixels)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("PRIVACY_PROFILE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        long peakPrivate = 0, peakWorking = 0;
        using var stop = new CancellationTokenSource();
        var sampling = Task.Run(async () =>
        {
            using var process = Process.GetCurrentProcess();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    process.Refresh();
                    peakPrivate = Math.Max(peakPrivate, process.PrivateMemorySize64);
                    peakWorking = Math.Max(peakWorking, process.WorkingSet64);
                    await Task.Delay(10, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
        var samples = new List<Sample>();
        string? failure = null;
        try
        {
            var pixels = new byte[checked(width * height * 4)];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                pixels[index] = (byte)(x * 7); pixels[index + 1] = (byte)(y * 11);
                pixels[index + 2] = (byte)(x + y); pixels[index + 3] = 255;
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze();
            var renderer = new AnnotationRenderer(image);
            var document = new AnnotationDocument(width, height);
            var rectangle = new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(8, 8, width - 16, height - 16), Color = "#ABCDEF", StrokeWidth = 16 };
            document.Add(rectangle);
            document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, width, height) });
            document.Add(new() { Kind = AnnotationKind.Blur, Bounds = new(0, 0, width, height) });
            string cold = Measure("cold");
            string cached = Measure("cached");
            if (cold != cached) throw new InvalidOperationException("PRIVACY_CACHE_PIXELS");
            document.Replace(rectangle with { Color = "#123456" });
            if (Measure("invalidated") == cold) throw new InvalidOperationException("PRIVACY_EDIT_PIXELS");

            string Measure(string phase)
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                var timer = Stopwatch.StartNew();
                BitmapSource output = renderer.Render(document);
                double elapsed = timer.Elapsed.TotalMilliseconds;
                long managed = GC.GetAllocatedBytesForCurrentThread() - allocated;
                using var process = Process.GetCurrentProcess(); process.Refresh();
                string digest = Hash(output);
                samples.Add(new(phase, elapsed, managed, process.PrivateMemorySize64, process.WorkingSet64, digest));
                return digest;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { stop.Cancel(); await sampling; }
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, width, height, layers = 2, sampleIntervalMs = 10,
            forcedGc = false, synchronousUiThreadRendering = true, peakPrivateBytes = peakPrivate,
            peakWorkingSetBytes = peakWorking, samples, failure
        }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

    private static string Hash(BitmapSource bitmap)
    {
        int rows = Math.Min(32, bitmap.PixelHeight), stride = checked(bitmap.PixelWidth * 4);
        byte[] buffer = new byte[checked(stride * rows)];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < bitmap.PixelHeight; y += rows)
        {
            int count = Math.Min(rows, bitmap.PixelHeight - y);
            bitmap.CopyPixels(new Int32Rect(0, y, bitmap.PixelWidth, count), buffer, stride, 0);
            hash.AppendData(buffer, 0, checked(stride * count));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed record Sample(string Phase, double RenderMs, long ManagedAllocatedBytes, long PrivateBytesAfter, long WorkingSetAfter, string OutputSha256);
}
