using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

/// <summary>Packaged app acceptance of local presets, capture settings, file naming and batch pins.</summary>
public static class RemediationFeaturesProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("REMEDIATION_FEATURES_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        string data = Path.Combine(directory, "local-data"), config = Path.Combine(data, "config.json");
        new AppSettingsStore(config).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, StartupEnabled = false, RestorePins = false, HistoryEnabled = false
        });
        var checks = new Dictionary<string, bool>(); var observed = new Dictionary<string, object?>();
        string stage = "startup"; string? failure = null;
        var original = Pattern(64, 48, 0); var second = Pattern(32, 24, 73);
        var window = new WorkbenchWindow(false, data) { ShowActivated = false };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        SettingsView? settingsPage = null; DataExtensionsWindow? extensions = null;
        try
        {
            window.Show(); await Idle(); await window.PersistenceReady;
            window.SetImage(original); await Idle();
            string unnumbered = window.ComposeDefaultSaveFileName(); observed["defaultFileName"] = unnumbered;
            checks["defaults-keep-square-ratio-and-numbering-off"] = window.CurrentSettings.CaptureAspectWidth == 1 &&
                window.CurrentSettings.CaptureAspectHeight == 1 && !window.CurrentSettings.AutoNumberFiles &&
                Regex.IsMatch(unnumbered, @"^SnapFusion-\d{8}-\d{6}\.png$");
            window.NavigateTo(WorkbenchPage.Pins); await Idle();
            bool batchEnabled = Button(window, "批量贴图…") is { IsEnabled: true, IsVisible: true };
            window.NavigateTo(WorkbenchPage.Settings); await Idle();
            settingsPage = Descendants<SettingsView>(window).Single();
            await ShowMaintenanceAsync(settingsPage);
            checks["settings-extension-and-batch-entries-are-enabled"] = batchEnabled && settingsPage.IsVisible &&
                Button(window, "本地扩展…") is { IsEnabled: true, IsVisible: true } && window.OwnedWindows.Count == 0;

            stage = "settings-and-file-numbering";
            settingsPage.SelectCategory(0); await Idle();
            var ratio = Named<ComboBox>(settingsPage, "Shift 拖动固定比例");
            checks["ratio-presets-and-custom-entry-are-present"] = new[] { "1:1 · 正方形", "4:3", "16:9", "自定义" }
                .All(label => ratio.Items.Cast<object>().Any(item => item.ToString() == label));
            ratio.SelectedItem = ratio.Items.Cast<object>().Single(item => item.ToString() == "16:9");
            Descendants<CheckBox>(settingsPage).Single(item => item.Content is string text && text.StartsWith("保存截图时默认文件名自动编号", StringComparison.Ordinal)).IsChecked = true;
            Click(settingsPage, "保存设置"); await Until(() => !settingsPage.IsVisible);
            await window.PendingCommand; settingsPage = null;
            var reloaded = new AppSettingsStore(config).Load();
            checks["settings-ui-persists-ratio-and-numbering"] = reloaded.WarningCode is null &&
                reloaded.Settings.CaptureAspectWidth == 16 && reloaded.Settings.CaptureAspectHeight == 9 && reloaded.Settings.AutoNumberFiles &&
                window.CurrentSettings.CaptureAspectWidth == 16 && window.CurrentSettings.CaptureAspectHeight == 9 && window.CurrentSettings.AutoNumberFiles;
            var selection = new SelectionModel(new PixelRect(0, 0, 1000, 1000),
                window.CurrentSettings.CaptureAspectWidth, window.CurrentSettings.CaptureAspectHeight);
            selection.BeginDrag(new(10, 10)); selection.UpdateDrag(new(170, 60), constrainAspectRatio: true); selection.EndDrag();
            checks["saved-ratio-produces-physical-160-by-90-selection"] = selection.Selection == new PixelRect(10, 10, 160, 90);
            string firstName = window.ComposeDefaultSaveFileName(), secondName = window.ComposeDefaultSaveFileName();
            observed["numberedFileNames"] = new[] { firstName, secondName };
            checks["enabled-numbering-reserves-distinct-sequential-names"] =
                Regex.IsMatch(firstName, @"^SnapFusion-\d{8}-\d{6}-0001\.png$") &&
                Regex.IsMatch(secondName, @"^SnapFusion-\d{8}-\d{6}-0002\.png$") && firstName != secondName;

            stage = "local-data-extension";
            var document = window.Editor!.Document;
            document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(12, 12, 20, 14), Color = "#FF0000", StrokeWidth = 2 });
            string beforeDocument = document.ToJson();
            BitmapSource before = await window.Editor.ExportAsync(); byte[] beforePixels = Pixels(before);
            ImageTransfer.Save(before, Path.Combine(directory, "before-preset.png"));
            const string manifest = """
                {"schemaVersion":1,"id":"probe.owned-frame","name":"包内验收自有边框","license":"CC0-1.0","source":"owned generated diagnostic data",
                 "outputStyle":{"padding":8,"backgroundColor":"#112233","borderWidth":2,"borderColor":"#A1B2C3"}}
                """;
            string source = Path.Combine(directory, "owned-preset.json"); await File.WriteAllTextAsync(source, manifest);
            string catalog = Path.Combine(data, "extensions", "catalog.json");
            window.NavigateTo(WorkbenchPage.Settings); await Idle();
            await ShowMaintenanceAsync(Descendants<SettingsView>(window).Single());
            Click(window, "本地扩展…"); await window.PendingCommand;
            extensions = window.OwnedWindows.OfType<DataExtensionsWindow>().Single(); await extensions.PendingOperation; await Idle();
            checks["extension-entry-opens-an-empty-local-catalog"] = extensions.IsVisible &&
                new LocalDataExtensionStore(catalog).Load().Count == 0 && !Button(extensions, "应用到当前图").IsEnabled;
            await extensions.ImportFromAsync(() => source); await Idle();
            var imported = new LocalDataExtensionStore(catalog).Load().Single();
            checks["import-is-disabled-and-cannot-change-the-image"] = !imported.Enabled &&
                !Button(extensions, "应用到当前图").IsEnabled && !extensions.ApplySelected() && document.ToJson() == beforeDocument;
            Named<CheckBox>(extensions, "启用所选扩展").IsChecked = true; await extensions.PendingOperation;
            checks["enablement-is-explicit-and-does-not-apply"] = new LocalDataExtensionStore(catalog).Load().Single().Enabled &&
                Button(extensions, "应用到当前图").IsEnabled && document.ToJson() == beforeDocument;
            Click(extensions, "应用到当前图"); await Idle();
            checks["apply-keeps-the-editable-document-and-annotations"] = ReferenceEquals(document, window.Editor.Document) &&
                document.Items.Count == 1 && document.Presentation.Padding == 8 && document.Presentation.BorderWidth == 2 &&
                document.Presentation.BackgroundColor == "#112233" && document.Presentation.BorderColor == "#A1B2C3";
            BitmapSource applied = await window.Editor.ExportAsync(); byte[] appliedPixels = Pixels(applied);
            ImageTransfer.Save(applied, Path.Combine(directory, "applied-preset.png"));
            checks["preset-output-has-exact-dimensions-and-border-background-pixels"] = applied.PixelWidth == 84 && applied.PixelHeight == 68 &&
                PixelEquals(appliedPixels, applied.PixelWidth, 0, 0, 0xC3, 0xB2, 0xA1) &&
                PixelEquals(appliedPixels, applied.PixelWidth, 4, 4, 0x33, 0x22, 0x11);
            bool centerMatches = applied.PixelWidth == 84 && applied.PixelHeight == 68;
            for (int y = 0; centerMatches && y < 48; y++)
                centerMatches &= appliedPixels.AsSpan(((y + 10) * 84 + 10) * 4, 64 * 4).SequenceEqual(beforePixels.AsSpan(y * 64 * 4, 64 * 4));
            checks["preset-preserves-every-annotated-source-pixel"] = centerMatches;
            document.Undo(); BitmapSource undone = await window.Editor.ExportAsync();
            ImageTransfer.Save(undone, Path.Combine(directory, "undone-preset.png"));
            checks["one-undo-restores-document-and-all-output-pixels"] = document.ToJson() == beforeDocument &&
                undone.PixelWidth == before.PixelWidth && undone.PixelHeight == before.PixelHeight && Pixels(undone).AsSpan().SequenceEqual(beforePixels);
            checks["import-leaves-owned-manifest-unchanged"] = await File.ReadAllTextAsync(source) == manifest;
            extensions.Close(); await extensions.CleanupTask; extensions = null;

            stage = "batch-pins";
            string firstPath = Path.Combine(directory, "owned-first.png"), secondPath = Path.Combine(directory, "owned-second.png"), broken = Path.Combine(directory, "owned-broken.png");
            ImageTransfer.Save(original, firstPath); ImageTransfer.Save(second, secondPath); await File.WriteAllTextAsync(broken, "owned invalid image fixture");
            string[] paths = [firstPath, broken, secondPath];
            var hashes = paths.Select(Hash).ToArray();
            await window.PinFilesAsync(() => paths);
            checks["batch-pins-two-valid-files-despite-one-invalid-file"] = window.Pins.Count == 2 &&
                window.Pins.Windows.All(pin => pin.WindowHandle != 0 && pin.IsVisible);
            var pinImages = window.Pins.Windows.Select(pin => pin.GetImage()).ToArray();
            checks["batch-pins-contain-the-exact-decoded-images"] = pinImages.Length == 2 &&
                pinImages.Any(image => SamePixels(image, original)) && pinImages.Any(image => SamePixels(image, second));
            checks["batch-import-preserves-all-source-file-hashes"] = paths.Select(Hash).SequenceEqual(hashes);
            await window.PinFilesAsync(() => null);
            checks["canceling-batch-selection-keeps-existing-pins"] = window.Pins.Count == 2;
            checks["batch-completion-clears-pending-state"] = !window.IsImportPending;
            window.Pins.CloseAll(); await Idle();
            checks["owned-pin-windows-and-surfaces-are-released"] = window.Pins.Count == 0 && window.Pins.SurfacePixels == 0;
            observed["selection"] = selection.Selection;
            observed["sourceFileHashes"] = hashes;
            observed["extensionCatalog"] = Path.GetRelativePath(directory, catalog);
            stage = "completed";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ": " + error.Message; }
        finally
        {
            try
            {
                settingsPage?.Cancel();
                if (extensions is not null) { extensions.Close(); await extensions.CleanupTask; }
                window.Pins.CloseAll(); window.SetImage(original); await window.CloseSessionAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { failure ??= "Cleanup: " + error.GetType().Name + ": " + error.Message; }
        }
        bool passed = failure is null && checks.Count == 20 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.UtcNow, passed, stage, checks, observed, failure,
            scope = "Packaged WPF entries and command handlers, settings persistence and selection geometry, data-only extension import/enable/apply/undo, and actual native batch pins. Generated files in a new data directory; file chooser seams only; no physical input, clipboard or desktop capture."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 2;
    }

    private static async Task Idle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate()) { if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("PROBE_UI_TIMEOUT"); await Task.Delay(20); }
    }
    private static async Task ShowMaintenanceAsync(SettingsView view)
    {
        view.SelectCategory(4); await Idle();
        var transfer=Descendants<Expander>(view).Single(item=>AutomationProperties.GetAutomationId(item)=="Settings.Transfer");
        transfer.IsExpanded=true;
        await Idle();
        if (!new[]{"导入设置…","导出设置…","恢复上次备份","恢复默认"}.All(label=>Button(transfer,label) is { IsEnabled:true,IsVisible:true }))
            throw new InvalidOperationException("SETTINGS_TRANSFER_ENTRY_MISSING");
        transfer.IsExpanded=false;
        var maintenance=Descendants<Expander>(view).Single(item=>AutomationProperties.GetAutomationId(item)=="Settings.Maintenance");
        maintenance.IsExpanded=true;
        await Idle();
        Button(maintenance,"本地扩展…").BringIntoView();
        await Idle();
    }
    private static Button Button(DependencyObject root, string content) => Descendants<Button>(root).Single(button => Equals(button.Content, content));
    private static void Click(DependencyObject root, string content) => Button(root, content).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    private static T Named<T>(DependencyObject root, string name) where T : DependencyObject => Descendants<T>(root).Single(item => AutomationProperties.GetName(item) == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        { var child = VisualTreeHelper.GetChild(root, index); if (child is T item) yield return item; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static byte[] Pixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[checked(image.PixelWidth * image.PixelHeight * 4)]; converted.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }
    private static bool SamePixels(BitmapSource left, BitmapSource right) => left.PixelWidth == right.PixelWidth &&
        left.PixelHeight == right.PixelHeight && Pixels(left).AsSpan().SequenceEqual(Pixels(right));
    private static bool PixelEquals(byte[] pixels, int width, int x, int y, byte b, byte g, byte r)
    { int index = (y * width + x) * 4; return pixels[index] == b && pixels[index + 1] == g && pixels[index + 2] == r && pixels[index + 3] == 255; }
    private static BitmapSource Pattern(int width, int height, int phase)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 3 + phase); pixels[i + 1] = (byte)(y * 5 + phase); pixels[i + 2] = (byte)(x + y * 2 + phase); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
}
