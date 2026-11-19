using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class ImportPerformanceProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("IMPORT_PROFILE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory); string data = Path.Combine(directory, "data");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
        { HistoryEnabled = false, SensitiveMode = true, RestorePins = false, StartupEnabled = false, CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false });
        var window = new WorkbenchWindow(false, data) { ShowActivated = false };
        var checks = new Dictionary<string, bool>(); string? failure = null;
        double completedMs = 0, maximumGap = 0; int ticks = 0;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
            window.SetImage(Pattern(128, 96));
            window.NavigateTo(WorkbenchPage.Pins);
            window.UpdateLayout();
            string path = Path.Combine(directory, "owned-32mp.png");
            var source = Pattern(8000, 4000); string expected = Digest(source); await ImageTransfer.SaveAsync(source, path);
            var elapsed = Stopwatch.StartNew(); double previous = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) => { double now = elapsed.Elapsed.TotalMilliseconds; maximumGap = Math.Max(maximumGap, now - previous); previous = now; if (window.IsImportPending) ticks++; };
            timer.Start();
            try
            {
                Task import = window.OpenImageAsync(false, () => path);
                checks["import-controls-pending"] = window.IsImportPending &&
                    !Buttons(window).Single(x => Equals(x.Content, "打开图片…")).IsEnabled &&
                    !Buttons(window).Single(x => Equals(x.Content, "文件贴图…")).IsEnabled &&
                    Buttons(window).Single(x => Equals(x.Content, "取消导入")).IsEnabled &&
                    Buttons(window).Single(x => Equals(x.Content, "区域 / 窗口截图")).IsEnabled;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(window, Path.Combine(directory, "import-pending.png"));
                await import.WaitAsync(TimeSpan.FromSeconds(30));
                completedMs = elapsed.Elapsed.TotalMilliseconds; maximumGap = Math.Max(maximumGap, completedMs - previous);
            }
            finally { timer.Stop(); }
            checks["import-dispatcher-progress"] = ticks > 0 && !window.IsImportPending;
            checks["full-resolution-import"] = window.Editor!.Document.ImageWidth == 8000 && window.Editor.Document.ImageHeight == 4000;
            checks["pixels-match-reference"] = Digest(await window.Editor.ExportAsync()) == expected;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { checks["source-file-released"] = true; }
            window.SetImage(Pattern(128, 96)); var before = window.Editor;
            Task cancelled = window.OpenImageAsync(true, () => path);
            Buttons(window).Single(x => Equals(x.Content, "取消导入")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await cancelled.WaitAsync(TimeSpan.FromSeconds(30));
            checks["cancel-preserves-editor-and-pins"] = ReferenceEquals(before, window.Editor) && window.Pins.Count == 0;
            checks["cancel-releases-import-state"] = !window.IsImportPending && Buttons(window).Single(x => Equals(x.Content, "文件贴图…")).IsEnabled;
            string small = Path.Combine(directory, "owned-small.png"); await ImageTransfer.SaveAsync(Pattern(128, 96), small);
            await window.OpenImageAsync(true, () => small);
            foreach (var pin in window.Pins.Windows) pin.Topmost = false;
            checks["retry-creates-real-file-pin"] = window.Pins.Count == 1 && window.Pins.Windows[0].GetImage().PixelWidth == 128 && ReferenceEquals(before, window.Editor);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { window.SetImage(Pattern(16, 16)); await window.CloseSessionAsync(); }
        checks["owned-window-closed"] = !window.IsVisible;
        bool passed = failure is null && checks.Count == 9 && checks.Values.All(x => x);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, width = 8000, height = 4000, checks, completedMs, heartbeatTicksWhilePending = ticks,
            maximumDispatcherGapMs = maximumGap, failure, passed,
            limitations = new[] { "Generated images and owned windows only; no clipboard, physical input or native file dialog.",
                "Single PNG sample includes decoding, editor replacement and synchronous diagnostic snapshot; reference preparation and pixel verification excluded.",
                "Not a latency percentile or full device acceptance. Cancellation is checked around native decoding, not an immediate interruption." }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
    private static void Snapshot(Window window, string path)
    {
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background ?? SystemColors.WindowBrush, null, new Rect(0, 0, 1100, 780));
            dc.DrawRectangle(new VisualBrush((Visual)window.Content), null, new Rect(0, 0, 1100, 780));
        }
        var snapshot = new RenderTargetBitmap(1100, 780, 96, 96, PixelFormats.Pbgra32); snapshot.Render(visual); ImageTransfer.Save(snapshot, path);
    }
    private static string Digest(BitmapSource image)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var row = new byte[image.PixelWidth * 4];
        for (int y = 0; y < image.PixelHeight; y++) { image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, 1), row, row.Length, 0); hash.AppendData(row); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static BitmapSource Pattern(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is Button button) yield return button; foreach (var next in Buttons(child)) yield return next; }
    }
}
