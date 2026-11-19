using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapFusion.App.Diagnostics;

public static class LanguageProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("LANGUAGE_PROBE_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>(); string? failure = null; string stage = "initial";
        try
        {
            Check("native-engine-absent-before", NativeAbsent());
            foreach (var (language, expected) in new[] { ("en", "Offline English language switch"), ("de", "Größe und fünf Bücher"), ("zh-Hans+en", "SnapFusion OCR 2026") })
            {
                stage = language;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 180));
                    dc.DrawText(new FormattedText(expected, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 40, Brushes.Black, 1), new Point(30, 40));
                }
                var bitmap = new RenderTargetBitmap(1000, 180, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); bitmap.Freeze();
                var window = new AdvancedToolsWindow(bitmap, _ => false, _ => false) { ShowActivated = false };
                TextBox? result = null;
                try
                {
                    window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var selector = Descendants<ComboBox>(window).Single(x => AutomationProperties.GetName(x) == "OCR语言包");
                    selector.SelectedItem = selector.Items.Cast<ComboBoxItem>().Single(x => Equals(x.Tag, language));
                    Check(language + "-selected", Equals(((ComboBoxItem)selector.SelectedItem).Tag, language));
                    Descendants<Button>(window).Single(x => Equals(x.Content, "开始文字识别")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(language + "-selector-disabled-while-running", !selector.IsEnabled && window.IsProcessing);
                    await window.PendingOperation.WaitAsync(TimeSpan.FromSeconds(40));
                    result = Descendants<TextBox>(window).Single(x => AutomationProperties.GetName(x) == "可编辑的 OCR 识别结果");
                    string normalized = string.Concat(result.Text.Where(x => !char.IsWhiteSpace(x)));
                    Check(language + "-real-text", normalized == string.Concat(expected.Where(x => !char.IsWhiteSpace(x))));
                    Check(language + "-editable-result", !result.IsReadOnly && selector.IsEnabled && Descendants<Button>(window).Single(x => Equals(x.Content, "复制文字结果")).IsEnabled);
                    if (language == "de")
                    {
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        // Render the window root: rendering its margin-offset Content clips the header/footer.
                        int width = (int)Math.Ceiling(window.ActualWidth), height = (int)Math.Ceiling(window.ActualHeight);
                        var screenshot = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        var background = new DrawingVisual();
                        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                        screenshot.Render(background);
                        screenshot.Render(window);
                        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(screenshot));
                        using var output = File.Create(Path.Combine(directory, "owned-language-ui.png")); png.Save(output);
                    }
                }
                finally { window.Close(); }
                Check(language + "-text-cleared-on-close", result is not null && result.Text.Length == 0);
            }
            Check("native-engine-absent-after", NativeAbsent());
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new { checks, stage, failure,
            scope = "Owned generated text and actual application UI/worker. No screen or clipboard capture, physical input or external application coverage." }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
        void Check(string name, bool value) { checks[name] = value; if (!value) throw new InvalidOperationException(name); }
    }
    private static bool NativeAbsent()
    {
        using var process = Process.GetCurrentProcess();
        return !process.Modules.Cast<ProcessModule>().Any(x => x.ModuleName.Equals("tesseract50.dll", StringComparison.OrdinalIgnoreCase) || x.ModuleName.Equals("leptonica-1.82.0.dll", StringComparison.OrdinalIgnoreCase));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
}
