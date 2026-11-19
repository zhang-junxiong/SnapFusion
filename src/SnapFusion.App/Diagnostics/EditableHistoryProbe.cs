using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class EditableHistoryProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("EDITABLE_HISTORY_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory); string store = Path.Combine(directory, "local-data");
        new AppSettingsStore(Path.Combine(store, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, StartupEnabled = false, RestorePins = false, HistoryEnabled = true
        });
        var checks = new Dictionary<string, bool>(); string? failure = null;
        var window = new WorkbenchWindow(false, store) { ShowActivated = false };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        var original = Pattern(); Guid id = Guid.Empty; HistoryWindow? historyWindow = null;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
            window.SetImage(original); var choice = Descendants<CheckBox>(window).Single(c => c.Content is string text && text.StartsWith("下次输出保留"));
            checks["editable-history-is-opt-in"] = choice.IsChecked != true && choice.IsEnabled;
            var document = window.Editor!.Document;
            document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(24, 24, 240, 160), StrokeWidth = 16 });
            document.Add(new() { Kind = AnnotationKind.Arrow, Bounds = new(80, 80, 320, 180) }); document.RotateClockwise();
            string json = document.ToJson(); choice.IsChecked = true;
            BitmapSource? composed = null; string exportPath = Path.Combine(directory, "owned-composed.png");
            await window.SaveCurrentAsync(async (bitmap, token) => { composed = bitmap; await ImageTransfer.SaveAsync(bitmap, exportPath, cancellationToken: token); return true; });
            await window.History.DrainAsync(); var entry = await window.History.ReadAsync(repository => repository.List().Single()); id = entry.Id;
            checks["successful-output-consumes-one-time-choice"] = choice.IsChecked != true && entry.HasEditableData;
            var saved = await window.History.ReadAsync(repository => repository.ReadEditable(id)) ?? throw new InvalidDataException();
            checks["source-and-annotations-round-trip"] = saved.AnnotationsJson == json && Pixels(original).SequenceEqual(Pixels(ImageTransfer.LoadPng(saved.OriginalPng)));
            byte[] historyPng = await window.History.ReadAsync(repository => repository.ReadPng(id));
            checks["export-and-preview-are-composed-only"] = File.ReadAllBytes(exportPath).SequenceEqual(historyPng) &&
                Pixels(composed!).SequenceEqual(Pixels(ImageTransfer.LoadPng(historyPng))) && composed!.PixelWidth == 360;
            bool restored = false;
            historyWindow = new HistoryWindow(window.History, (_, _) => { }, _ => { }, new SafeDiagnosticsLog(Path.Combine(store, "logs")),
                (selected, source, annotations) => { window.SetImage(source, sessionId: selected.Id, document: annotations); restored = true; })
            { Owner = window, ShowActivated = false };
            historyWindow.Show();
            await Until(() => Descendants<ListBox>(historyWindow).SingleOrDefault()?.Items.Count == 1);
            Descendants<ListBox>(historyWindow).Single().SelectedIndex = 0;
            await Until(() => Descendants<Button>(historyWindow).Single(b => Equals(b.Content, "恢复原图和标注")).IsEnabled);
            checks["history-discloses-recoverable-original"] = Descendants<TextBlock>(historyWindow).Any(t => t.Text.Contains("遮挡前内容仍可恢复"));
            Descendants<Button>(historyWindow).Single(b => Equals(b.Content, "恢复原图和标注")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => restored);
            var restoredBitmap = await window.Editor!.ExportAsync();
            checks["restore-command-preserves-document-and-pixels"] = window.Editor.Document.ToJson() == json &&
                Pixels(composed!).SequenceEqual(Pixels(restoredBitmap));
            var first = window.Editor.Document.Items[0]; window.Editor.Document.Delete(first.Id); window.Editor.Document.Undo();
            checks["restored-objects-remain-editable"] = window.Editor.Document.ToJson() == json;
            historyWindow.Close(); historyWindow = null;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(150);
            var screenshot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            screenshot.Render(window); screenshot.Freeze(); File.WriteAllBytes(Path.Combine(directory, "owned-restored-editor.png"), ImageTransfer.EncodePng(screenshot));
            await window.SaveCurrentAsync(async (bitmap, token) => { await ImageTransfer.SaveAsync(bitmap, exportPath, cancellationToken: token); return true; });
            await window.History.DrainAsync();
            checks["next-default-output-reclaims-original"] = !(await window.History.ReadAsync(repository => repository.Get(id)))!.HasEditableData &&
                await window.History.ReadAsync(repository => repository.ReadEditable(id)) is null && !Directory.EnumerateFiles(Path.Combine(store, "history", "editables")).Any();
            choice.IsChecked = true; string? policyError = await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = true });
            checks["sensitive-mode-disables-and-clears-choice"] = policyError is null && !choice.IsEnabled && choice.IsChecked != true;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name; }
        finally { historyWindow?.Close(); window.SetImage(original); await window.CloseSessionAsync(); }
        if (failure is null)
        {
            using var reopened = new HistoryRepository(Path.Combine(store, "history"));
            checks["reopen-does-not-revive-editable-data"] = reopened.Get(id) is { HasEditableData: false } && reopened.ReadEditable(id) is null;
        }
        bool passed = failure is null && checks.Count == 10 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { timestamp = DateTimeOffset.Now, passed, checks, failure,
            scope = "Own generated pixels and WPF command handlers; no real clipboard, physical input or screen capture." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 2;
    }

    private static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate()) { if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException(); await Task.Delay(20); }
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T item) yield return item; foreach (var next in Descendants<T>(child)) yield return next; }
    }
    private static byte[] Pixels(BitmapSource image)
    { byte[] result = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(result, image.PixelWidth * 4, 0); return result; }
    private static BitmapSource Pattern()
    {
        byte[] pixels = new byte[640 * 360 * 4];
        for (int y = 0; y < 360; y++) for (int x = 0; x < 640; x++)
        { int i = (y * 640 + x) * 4; pixels[i] = (byte)(x % 256); pixels[i + 1] = (byte)(y % 256); pixels[i + 2] = (byte)((x / 12 + y / 12) % 2 * 180); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(640, 360, 96, 96, PixelFormats.Bgra32, null, pixels, 640 * 4); image.Freeze(); return image;
    }
}
