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
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class OutputPerformanceProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("OUTPUT_PROFILE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory); string data = Path.Combine(directory, "data");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
        { HistoryEnabled = false, SensitiveMode = true, RestorePins = false, StartupEnabled = false, CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false });
        var window = new WorkbenchWindow(false, data) { ShowActivated = false };
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); string? failure = null;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
            var source = Pattern(3840, 2160); window.SetImage(source);
            var editor = window.Editor!;
            editor.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, 3840, 2160) });
            editor.Document.Add(new() { Kind = AnnotationKind.Blur, Bounds = new(0, 0, 3840, 2160) });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await editor.PreviewReady;
            // Reference preparation is outside the measured operation.
            string expected = Digest(ImageTransfer.EncodePng(editor.Export()));
            string saved = Path.Combine(directory, "owned-output.png");
            await Measure("save", () => window.SaveCurrentAsync(async (bitmap, token) => { await ImageTransfer.SaveAsync(bitmap, saved, token); return true; }));
            checks["saved-png-matches-reference"] = File.Exists(saved) && Digest(File.ReadAllBytes(saved)) == expected;
            checks["save-acknowledges-version"] = window.ConfirmReplace(() => false);
            editor.Document.Replace(editor.Document.Items[0] with { StrokeWidth = 12 });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await editor.PreviewReady;
            var expectedCopy = editor.Export();
            string expectedPixels = PixelDigest(expectedCopy);
            bool copied = false; int uiThread = Environment.CurrentManagedThreadId;
            byte[]? copiedPng = null; BitmapSource? copiedBitmap = null;
            await Measure("copy", () => window.CopyCurrentAsync((bitmap, token) => ImageTransfer.CopyAsync(bitmap, (payload, persistent) =>
            {
                var formats = (DataObject)payload;
                if (formats.GetData("PNG") is MemoryStream png && formats.GetData(DataFormats.Bitmap) is BitmapSource actual)
                {
                    copiedPng = png.ToArray(); copiedBitmap = actual;
                    copied = persistent && Environment.CurrentManagedThreadId == uiThread;
                }
            }, token)));
            // Clipboard and file encoders can produce different lossless PNG bytes. Validate both
            // clipboard representations against the rendered pixels, outside the timed copy path.
            bool MatchesReference(BitmapSource image) => image.PixelWidth == expectedCopy.PixelWidth &&
                image.PixelHeight == expectedCopy.PixelHeight && PixelDigest(image) == expectedPixels;
            checks["copy-dual-format-on-ui-thread"] = copied && copiedPng is not null && copiedBitmap is not null &&
                MatchesReference(ImageTransfer.LoadPng(copiedPng)) && MatchesReference(copiedBitmap);
            checks["copy-acknowledges-version"] = window.ConfirmReplace(() => false);
            int writes = 0;
            Task cancelled = window.CopyCurrentAsync(_ => { writes++; return Task.CompletedTask; });
            Descendants(window).OfType<Button>().Single(x => Equals(x.Content, "取消输出")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await cancelled;
            checks["cancel-before-output-has-no-side-effect"] = writes == 0 && !window.IsOutputPending;
            window.SetImage(Pattern(128, 96)); await window.PinCurrentAsync();
            foreach (var pin in window.Pins.Windows) pin.Topmost = false;
            checks["cancelled-output-can-retry-as-real-pin"] = window.Pins.Count == 1 && window.Pins.Windows[0].GetImage().PixelWidth == 128;
            var pinImage = window.Pins.Windows[0].GetImage(); var retainedEditor = window.Editor;
            string pinPath = Path.Combine(directory, "pin-output.png"); ImageTransfer.Save(pinImage, pinPath); byte[] prior = File.ReadAllBytes(pinPath);
            await window.SavePinnedImageAsync(pinImage, () => null);
            checks["pin-save-picker-cancel-retains-pin"] = window.Pins.Count == 1 && ReferenceEquals(retainedEditor, window.Editor) &&
                Descendants(window).OfType<TextBlock>().Any(block => block.Text == "已取消保存，贴图仍保留。");
            using (var locked = new FileStream(pinPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.SavePinnedImageAsync(pinImage, () => pinPath);
                checks["pin-save-locked-target-retained"] = File.ReadAllBytes(pinPath).SequenceEqual(prior) && window.Pins.Count == 1 &&
                    Descendants(window).OfType<TextBlock>().Any(block => block.Text.Contains("贴图仍保留，可重试", StringComparison.Ordinal)) && Directory.GetFiles(directory, "*.tmp").Length == 0;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var visual = new DrawingVisual(); using (var drawing = visual.RenderOpen())
                {
                    drawing.DrawRectangle(window.Background ?? SystemColors.WindowBrush, null, new Rect(0, 0, 1100, 780));
                    drawing.DrawRectangle(new VisualBrush((Visual)window.Content), null, new Rect(0, 0, 1100, 780));
                }
                var snapshot = new RenderTargetBitmap(1100, 780, 96, 96, PixelFormats.Pbgra32); snapshot.Render(visual);
                ImageTransfer.Save(snapshot, Path.Combine(directory, "pin-save-locked.png"));
            }
            await window.SavePinnedImageAsync(pinImage, () => pinPath);
            checks["pin-save-retry-keeps-editor"] = ImageTransfer.LoadFile(pinPath).PixelWidth == 128 && ReferenceEquals(retainedEditor, window.Editor);
            var releases = Enumerable.Range(0, 2).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            var entered = Enumerable.Range(0, 2).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            CancellationToken[] tokens = new CancellationToken[2]; Task? exit = null;
            async Task Save(int index, BitmapSource bitmap, CancellationToken token)
            { tokens[index] = token; entered[index].SetResult(); await releases[index].Task; await ImageTransfer.SaveAsync(bitmap, pinPath, token); }
            Task pinOutput = window.SavePinnedImageAsync(pinImage, () => pinPath, (bitmap, _, token) => Save(0, bitmap, token));
            Task editorOutput = window.SaveCurrentAsync(async (bitmap, token) => { await Save(1, bitmap, token); return true; });
            try
            {
                await Task.WhenAll(entered.Select(item => item.Task)).WaitAsync(TimeSpan.FromSeconds(10));
                exit = window.CloseSessionAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool waiting = !exit.IsCompleted && tokens.All(token => token.IsCancellationRequested);
                releases[0].SetResult(); await pinOutput; waiting &= !exit.IsCompleted;
                releases[1].SetResult(); await editorOutput; await exit;
                checks["core-output-exit-cancels-and-drains-all"] = waiting && !window.IsVisible && File.ReadAllBytes(pinPath).SequenceEqual(prior) && Directory.GetFiles(directory, "*.tmp").Length == 0;
            }
            finally
            {
                foreach (var release in releases) release.TrySetResult(); await Task.WhenAll(pinOutput, editorOutput); if (exit is not null) await exit;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally { if (window.IsVisible) window.SetImage(Pattern(16, 16)); await window.CloseSessionAsync(); }
        checks["owned-window-closed"] = !window.IsVisible;
        bool passed = failure is null && checks.Count == 13 && checks.Values.All(x => x);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, width = 3840, height = 2160, checks, samples, failure, passed,
            limitations = new[] { "Generated pixels and owned windows only; clipboard writer is intercepted, not the real clipboard.",
                "Includes render, PNG encoding, file flush or dual-format preparation; excludes native file dialog and physical input.",
                "Single samples with synchronous diagnostic window snapshots; not P95 or full hotkey/clipboard acceptance." }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;

        async Task Measure(string phase, Func<Task> action)
        {
            var elapsed = Stopwatch.StartNew(); double previous = 0, maximumGap = 0; int ticks = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) => { double now = elapsed.Elapsed.TotalMilliseconds; maximumGap = Math.Max(maximumGap, now - previous); previous = now; if (window.IsOutputPending) ticks++; };
            timer.Start();
            try
            {
                Task output = action(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(window.Background ?? SystemColors.WindowBrush, null, new Rect(0, 0, 1100, 780));
                    dc.DrawRectangle(new VisualBrush((Visual)window.Content), null, new Rect(0, 0, 1100, 780));
                }
                var snapshot = new RenderTargetBitmap(1100, 780, 96, 96, PixelFormats.Pbgra32); snapshot.Render(visual);
                ImageTransfer.Save(snapshot, Path.Combine(directory, phase + "-pending.png"));
                await output.WaitAsync(TimeSpan.FromSeconds(30));
                double completed = elapsed.Elapsed.TotalMilliseconds; maximumGap = Math.Max(maximumGap, completed - previous);
                samples.Add(new { phase, completedMs = completed, heartbeatTicksWhilePending = ticks, maximumDispatcherGapMs = maximumGap });
                checks[phase + "-dispatcher-progress"] = ticks > 0 && !window.IsOutputPending;
            }
            finally { timer.Stop(); }
        }
    }
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string PixelDigest(BitmapSource image)
    {
        BitmapSource bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = checked(image.PixelWidth * 4);
        var pixels = new byte[checked(stride * image.PixelHeight)];
        bgra.CopyPixels(pixels, stride, 0);
        return Digest(pixels);
    }
    private static BitmapSource Pattern(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var next in Descendants(child)) yield return next; }
    }
}
