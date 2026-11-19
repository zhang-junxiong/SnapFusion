using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Editor;

namespace SnapFusion.App.Diagnostics;

/// <summary>Own synthetic content, isolated application data and WPF commands; never accesses the real clipboard.</summary>
public static class M3Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        string data = Path.Combine(directory, "isolated-data-" + Guid.NewGuid().ToString("N"));
        var window = new WorkbenchWindow(exitOnClose: false, dataDirectory: data);
        var checks = new Dictionary<string, bool>();
        string stage = "startup";
        var timer = Stopwatch.StartNew();
        try
        {
            window.Show(); await Idle(); await window.PersistenceReady;
            checks["defaultHistoryEnabledPinRestoreDisabled"] = window.CurrentSettings.HistoryEnabled && !window.CurrentSettings.RestorePins && !window.CurrentSettings.SensitiveMode;
            var source = Fixture(); window.SetImage(source); await Idle();
            checks["captureInMemoryDoesNotWriteImageHistory"] = !Directory.Exists(Path.Combine(data, "history"));
            stage = "first-pin-output";
            Click(window, "贴出当前图"); await window.PendingCommand; await Idle(); await window.History.DrainAsync();
            var originalEntry = (await window.History.ReadAsync(repository => repository.List())).Single();
            checks["realPinOutputCreatesSingleHistoryEntry"] = window.Pins.Count == 1 && originalEntry.Width == 480 && originalEntry.Height == 270;
            stage = "masked-output-update";
            window.Editor!.Document.Add(new AnnotationObject { Kind = AnnotationKind.Mosaic, Bounds = new AnnotationRect(30, 30, 180, 90), StrokeWidth = 16 });
            BitmapSource masked = window.Editor.Export();
            Click(window, "贴出当前图"); await window.PendingCommand; await Idle(); await window.History.DrainAsync();
            var updated = await window.History.ReadAsync(repository => repository.List());
            byte[] storedPng = await window.History.ReadAsync(repository => repository.ReadPng(originalEntry.Id));
            var stored = ImageTransfer.LoadPng(storedPng);
            checks["sameSessionUpdatesStableIdWithoutOldVersion"] = updated.Count == 1 && updated[0].Id == originalEntry.Id && updated[0].Sha256 != originalEntry.Sha256;
            checks["historyPixelsExactlyMatchMaskedOutput"] = Pixels(stored).SequenceEqual(Pixels(masked)) && !Pixels(stored).SequenceEqual(Pixels(source));
            stage = "history-window";
            var historyWindow = new HistoryWindow(window.History, (_, _) => { }, _ => { }, new Infrastructure.SafeDiagnosticsLog(Path.Combine(data, "logs"))) { Owner = window };
            try
            {
                historyWindow.Show(); await Until(() => Descendants<ListBox>(historyWindow).Any(list => list.Items.Count == 1));
                await Until(() => Descendants<Image>(historyWindow).Any(image => image.Source is not null));
                checks["historyWindowListsAndPreviewsActualStoredImage"] = true;
                await Render(historyWindow, Path.Combine(directory, "history-window.png"));
            }
            finally { historyWindow.Close(); }
            await Render(window, Path.Combine(directory, "workbench-m3.png"));
            stage = "sensitive-policy";
            window.NavigateTo(WorkbenchPage.History);
            window.UpdateLayout();
            Click(window, "敏感模式：关");
            await Until(() => window.CurrentSettings.SensitiveMode && Descendants<Button>(window).Any(button => Equals(button.Content, "敏感模式：开") && button.IsEnabled));
            window.SetImage(Fixture()); Click(window, "贴出当前图"); await window.PendingCommand; await Idle(); await window.History.DrainAsync();
            checks["sensitiveModeKeepsCorePinsWorkingWithoutNewHistory"] = window.Pins.Count == 3 && (await window.History.ReadAsync(repository => repository.List())).Count == 1;
            checks["sensitiveModeDoesNotWritePinSnapshots"] = !Directory.Exists(Path.Combine(data, "pins"));
            stage = "diagnostics-export";
            string diagnosticZip = Path.Combine(directory, "synthetic-diagnostics.zip");
            await DiagnosticExport.SaveAsync(Path.Combine(data, "logs"), diagnosticZip);
            using (var archive = ZipFile.OpenRead(diagnosticZip))
                checks["diagnosticArchiveContainsNoImagesOrDatabase"] = archive.Entries.All(entry => entry.Name == "environment.json" || entry.Name.StartsWith("diagnostics", StringComparison.Ordinal) && entry.Name.EndsWith(".jsonl", StringComparison.Ordinal));
            stage = "shutdown";
            await window.CloseSessionAsync();
            checks["normalShutdownClosesPinsAndRemovesUncleanMarker"] = window.Pins.Count == 0 && !File.Exists(Path.Combine(data, "session.running"));
            await WriteResult();
            return checks.Values.All(value => value) ? 0 : 1;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            checks["completedWithoutException"] = false;
            await WriteResult(error.GetType().Name); return 2;
        }
        finally { if (window.IsVisible) await window.CloseSessionAsync(); }

        Task WriteResult(string? errorType = null) => File.WriteAllTextAsync(Path.Combine(directory, "m3-probe.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, checks, stage, errorType, elapsedMilliseconds = timer.Elapsed.TotalMilliseconds,
            evidence = "Actual Windows WPF application commands, SQLite and synthetic pixels in an isolated data directory. No real clipboard, startup registry, user images, physical mouse gestures, power failure or mixed-DPI hardware were used."
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static void Click(Window window, string label) => Descendants<Button>(window).Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Until(Func<bool> condition)
    {
        var limit = Stopwatch.StartNew();
        while (!condition()) { if (limit.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException(); await Task.Delay(30); await Idle(); }
    }
    private static async Task Idle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static async Task Render(Window window, string destination)
    {
        await Idle(); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window); bitmap.Freeze(); ImageTransfer.Save(bitmap, destination);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index); if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static BitmapSource Fixture()
    {
        const int width = 480, height = 270; byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            pixels[offset] = (byte)(x * 7); pixels[offset + 1] = (byte)(y * 13); pixels[offset + 2] = (byte)(x + y); pixels[offset + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource source)
    {
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }
}
