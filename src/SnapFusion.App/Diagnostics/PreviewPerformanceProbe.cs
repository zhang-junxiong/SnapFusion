using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.App.Diagnostics;

/// <summary>Owned editor and generated 4K image; no desktop, clipboard or physical input.</summary>
public static class PreviewPerformanceProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("PREVIEW_PROFILE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        const int width = 3840, height = 2160;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); source.Freeze();
        var editor = new EditorView(source);
        var window = new Window { Title = "SnapFusion owned asynchronous preview", Content = editor, Width = 900, Height = 640, ShowInTaskbar = false, ShowActivated = false };
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); string? failure = null;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Measure("cold", () =>
            {
                editor.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, width, height) });
                editor.Document.Add(new() { Kind = AnnotationKind.Blur, Bounds = new(0, 0, width, height) });
            });
            await Measure("invalidated", () => editor.Document.Replace(editor.Document.Items[0] with { StrokeWidth = 12 }));
            checks["no-preview-error"] = !editor.HasPreviewError;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { window.Close(); }
        checks["owned-window-closed"] = !window.IsVisible;
        bool passed = failure is null && checks.Count == 6 && checks.Values.All(x => x);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, width, height, checks, samples, failure, passed,
            limitations = new[] { "Synthetic 4K editor preview only; no physical input, clipboard or full hotkey path.",
                "Preview composition is asynchronous; export and final WPF presentation are not proven nonblocking.",
                "No eight-hour, Win10, mixed-DPI or memory-peak acceptance." }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;

        async Task Measure(string phase, Action change)
        {
            var timer = Stopwatch.StartNew(); double previous = 0, maximumGap = 0; int ticks = 0;
            var heartbeat = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
            heartbeat.Tick += (_, _) =>
            {
                double now = timer.Elapsed.TotalMilliseconds; maximumGap = Math.Max(maximumGap, now - previous); previous = now;
                if (editor.IsPreviewPending) ticks++;
            };
            heartbeat.Start();
            try
            {
                change(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                checks[phase + "-pending"] = editor.IsPreviewPending;
                SaveView(window, Path.Combine(directory, phase + "-pending.png"));
                await editor.PreviewReady.WaitAsync(TimeSpan.FromSeconds(20));
                double completed = timer.Elapsed.TotalMilliseconds;
                maximumGap = Math.Max(maximumGap, completed - previous);
                checks[phase + "-dispatcher-progress"] = ticks > 0 && !editor.HasPreviewError;
                samples.Add(new { phase, readyMs = completed, heartbeatTicksWhilePending = ticks, maximumDispatcherGapMs = maximumGap });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                SaveView(window, Path.Combine(directory, phase + "-ready.png"));
            }
            finally { heartbeat.Stop(); }
        }
    }

    private static void SaveView(Window window, string path)
    {
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush((Visual)window.Content), null, new Rect(0, 0, 900, 600));
        var bitmap = new RenderTargetBitmap(900, 600, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
