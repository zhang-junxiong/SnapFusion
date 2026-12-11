using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class WorkbenchLayoutProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("LAYOUT_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory); string data = Path.Combine(directory, "local-data");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
        { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false,
          Theme = Environment.GetEnvironmentVariable("SNAPFUSION_PROBE_THEME") ?? "Light" });
        var window = new WorkbenchWindow(false, data) { ShowActivated = false };
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); var propertySamples = new List<object>(); string? failure = null;
        try
        {
            window.Show(); await window.PersistenceReady;
            var bitmap = Pattern(); window.SetImage(bitmap);
            await Task.Delay(150);
            checks["editable-property-fields-show-their-value"] = await CheckEditablePropertiesAsync(window, propertySamples);
            var themeBackground = Application.Current?.TryFindResource("BackgroundBrush") as SolidColorBrush;
            var windowBackground = window.Background as SolidColorBrush;
            checks["derived-window-background-follows-theme"] = themeBackground is not null && windowBackground is not null
                && windowBackground.Color == themeBackground.Color;
            foreach (var size in new[] { (840, 600), (1120, 820), (1280, 720) })
            {
                window.Width = size.Item1; window.Height = size.Item2;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
                var viewport = Descendants<ScrollViewer>(window.Editor!).Single(v => v.Content?.GetType().Name == "EditorSurface");
                string key = $"{size.Item1}x{size.Item2}";
                checks[key + "-canvas-height"] = viewport.ActualHeight >= 120;
                double client = ((FrameworkElement)window.Content).ActualHeight;
                double share = client > 0 ? viewport.ActualHeight / client : 0;
                // Canvas-first gate: the image area must dominate the client area.
                double required = size.Item2 >= 800 ? 0.70 : 0.60;
                checks[key + "-canvas-share"] = share >= required;
                var surface = (FrameworkElement)viewport.Content;
                checks[key + "-fit-shows-entire-image"] = surface.ActualWidth <= viewport.ViewportWidth + .5 && surface.ActualHeight <= viewport.ViewportHeight + .5;
                bool editorActionsReachable = true;
                foreach (string label in new[] { "选择 / 移动", "马赛克", "取消当前操作  Esc" })
                {
                    var button = Descendants<Button>(window.Editor!).Single(b => Equals(b.Content, label));
                    button.BringIntoView(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    editorActionsReachable &= InBounds(button, window);
                }
                checks[key + "-editor-actions-reachable"] = editorActionsReachable;
                foreach (var scroll in Descendants<ScrollViewer>(window.Editor!)) scroll.ScrollToTop();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                checks[key + "-output-actions-visible"] = new[] { "复制  Ctrl+C", "保存…  Ctrl+S", "贴出当前图" }
                    .All(label => InBounds(Descendants<Button>(window).Single(b => Equals(b.Content, label)), window));
                samples.Add(new { width = size.Item1, height = size.Item2, viewportWidth = viewport.ActualWidth, viewportHeight = viewport.ActualHeight, canvasShare = share });
                var screenshot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                screenshot.Render(window); screenshot.Freeze(); File.WriteAllBytes(Path.Combine(directory, key + ".png"), ImageTransfer.EncodePng(screenshot));
            }
            window.Width = 840; window.Height = 600;
            var more = Descendants<Expander>(window).Single(e => e.Header is string text && text.StartsWith("截图选项"));
            Descendants<Button>(window.Editor!).Single(button => Equals(button.Content, "图像调整"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var auxiliary = Descendants<Expander>(window.Editor!).Single();
            more.IsExpanded = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
            var expandedViewport = Descendants<ScrollViewer>(window.Editor!).Single(v => v.Content?.GetType().Name == "EditorSurface");
            var expandedSurface = (FrameworkElement)expandedViewport.Content;
            checks["expanded-tools-preserve-canvas"] = expandedViewport.ActualHeight >= 120;
            checks["expanded-fit-shows-entire-image"] = expandedSurface.ActualWidth <= expandedViewport.ViewportWidth + .5 && expandedSurface.ActualHeight <= expandedViewport.ViewportHeight + .5;
            bool reachable = true;
            foreach (string label in new[] { "当前屏幕", "全部屏幕", "长截图…", "录制区域…", "录制恢复…" })
            {
                bool recording = label.StartsWith("录制");
                if (recording) { window.NavigateTo(WorkbenchPage.Recording); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
                var button = Descendants<Button>(window).Single(b => Equals(b.Content, label));
                button.BringIntoView(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                reachable &= Within(button, recording ? window.ActivePageContent : (FrameworkElement)more.Content);
                window.NavigateTo(WorkbenchPage.Home); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            var background = Descendants<Button>(window.Editor!).Single(b => Equals(b.Content, "背景 / 边框…"));
            background.BringIntoView(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            reachable &= InBounds(background, window);
            checks["expanded-scroll-reaches-commands"] = reachable;
            var expandedShot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            expandedShot.Render(window); expandedShot.Freeze(); File.WriteAllBytes(Path.Combine(directory, "expanded-tools.png"), ImageTransfer.EncodePng(expandedShot));
            more.IsExpanded = false; auxiliary.IsExpanded = false; window.SetImage(Pattern(32, 32768));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
            var longViewport = Descendants<ScrollViewer>(window.Editor!).Single(v => v.Content?.GetType().Name == "EditorSurface");
            var longSurface = (FrameworkElement)longViewport.Content;
            checks["long-image-fits-below-two-percent"] = longSurface.ActualHeight < 32768 * .02 && longSurface.ActualHeight <= longViewport.ViewportHeight + .5;
            var feedback = Descendants<ScrollViewer>(window).Single(v => v.Content is TextBlock);
            ((TextBlock)feedback.Content).Text = string.Join('\n', Enumerable.Repeat("操作未完成；当前图片保留，请检查目标后重试。", 30));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
            checks["long-feedback-preserves-canvas"] = feedback.ActualHeight <= 44 && feedback.ScrollableHeight > 0 && longViewport.ActualHeight >= 120;
            ((TextBlock)feedback.Content).Text = "工作区适应测试：仅自有生成图片。";
            foreach (var size in new[] { (960, 516), (768, 550), (683, 360) })
            {
                more.IsExpanded = false; window.SetImage(Pattern());
                window.Width = 1120; window.Height = 820;
                window.ApplyWorkAreaSize(new(0, 0, size.Item1, size.Item2), 1);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
                string key = $"compact-{size.Item1}x{size.Item2}";
                var viewport = Descendants<ScrollViewer>(window.Editor!).Single(v => v.Content?.GetType().Name == "EditorSurface");
                var surface = (FrameworkElement)viewport.Content;
                checks[key + "-window-fits"] = window.ActualWidth <= size.Item1 + .5 && window.ActualHeight <= size.Item2 + .5;
                checks[key + "-canvas-height"] = viewport.ActualHeight >= (size.Item2 < 400 ? 64 : 120);
                checks[key + "-image-fits"] = surface.ActualWidth <= viewport.ViewportWidth + .5 && surface.ActualHeight <= viewport.ViewportHeight + .5;
                var consent = Descendants<CheckBox>(window).Single(check => check.Content is string text && text.StartsWith("下次输出"));
                bool commandsReachable = true;
                more.IsExpanded = true; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                foreach (string label in new[] { "区域 / 窗口截图", "保存…  Ctrl+S", "长截图…", "录制区域…", "录制恢复…", "取消当前操作  Esc" })
                {
                    if (label.StartsWith("录制")) { window.NavigateTo(WorkbenchPage.Recording); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
                    var button = Descendants<Button>(window).Single(b => Equals(b.Content, label));
                    button.BringIntoView(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    commandsReachable &= InBounds(button, window);
                    window.NavigateTo(WorkbenchPage.Home); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                checks[key + "-commands-reachable"] = commandsReachable;
                checks[key + "-expanded-keeps-consent-and-canvas"] = InBounds(consent, window) && viewport.ActualHeight >= (size.Item2 < 400 ? 64 : 120);
                var layout = (DockPanel)window.Content;
                var header = (StackPanel)System.Windows.Media.VisualTreeHelper.GetParent(more);
                var canvasFrame = ((DockPanel)window.ActivePageContent).Children.OfType<Border>().Single();
                var drawer = (ScrollViewer)more.Content;
                samples.Add(new
                {
                    width = size.Item1, height = size.Item2, viewportWidth = viewport.ActualWidth, viewportHeight = viewport.ActualHeight,
                    layout = LayoutMetrics(layout), header = LayoutMetrics(header),
                    headerChildren = header.Children.OfType<FrameworkElement>().Select(LayoutMetrics).ToArray(),
                    drawer = LayoutMetrics(drawer), drawerToggleHeight = Descendants<ToggleButton>(more).FirstOrDefault()?.ActualHeight,
                    expander = LayoutMetrics(more), feedback = LayoutMetrics(layout.Children.OfType<DockPanel>().Single()),
                    canvasFrame = LayoutMetrics(canvasFrame), canvasFramePadding = canvasFrame.Padding.ToString(),
                    editor = LayoutMetrics(window.Editor!), editorChromeHeight = window.Editor!.ActualHeight - viewport.ActualHeight,
                    consent = LayoutMetrics(consent), consentInBounds = InBounds(consent, window)
                });
                var screenshot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                screenshot.Render(window); screenshot.Freeze(); File.WriteAllBytes(Path.Combine(directory, key + ".png"), ImageTransfer.EncodePng(screenshot));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ": " + error.Message; }
        finally { await window.CloseSessionAsync(); }
        bool passed = failure is null && checks.Count == 37 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, checks, samples, propertySamples, scope = "Owned WPF windows at specified DIP sizes and generated pixels; no physical input, desktop capture or DPI change." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }

    private static async Task<bool> CheckEditablePropertiesAsync(WorkbenchWindow window, List<object> samples)
    {
        var allFields = new HashSet<ComboBox>();
        var observedFields = new HashSet<ComboBox>();
        bool valid = true;
        var cases = new (string Tool, string[] Fields)[]
        {
            ("选择 / 移动", []),
            ("箭头", ["线宽"]), ("直线", ["线宽"]), ("矩形", ["线宽"]),
            ("椭圆", ["线宽"]), ("画笔", ["线宽"]),
            ("文字", ["字体", "字号"]), ("编号", ["字体", "字号"]),
            ("马赛克", ["遮挡强度"]), ("模糊", ["遮挡强度"]),
            ("涂抹", ["涂抹粗细"]), ("局部放大 2×", [])
        };
        try
        {
            foreach (var (tool, expected) in cases)
            {
                Descendants<Button>(window.Editor!).Single(button => Equals(button.Content, tool))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                // Collapsed contextual content may not have entered the visual tree yet.
                // Accumulate each realized field as its tools materialize the property panel.
                allFields.UnionWith(Descendants<ComboBox>(window.Editor!).Where(box => box.IsEditable));
                var visible = Descendants<ComboBox>(window.Editor!).Where(box => box.IsEditable && box.IsVisible).ToArray();
                string[] names = visible.Select(AutomationProperties.GetName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                bool fieldsMatch = names.SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
                valid &= fieldsMatch;
                var details = new List<object>();
                foreach (var box in visible)
                {
                    observedFields.Add(box);
                    box.ApplyTemplate();
                    var editor = box.Template.FindName("PART_EditableTextBox", box) as TextBox;
                    bool shown = InBounds(box, window) && editor is not null && InBounds(editor, window)
                        && !string.IsNullOrWhiteSpace(editor.Text) && editor.Text == box.Text;
                    valid &= shown;
                    details.Add(new { name = AutomationProperties.GetName(box), value = box.Text,
                        displayedValue = editor?.Text, shown });
                }
                samples.Add(new { tool, expectedFields = expected, actualFields = names, fieldsMatch, details });
            }
        }
        finally
        {
            // The later canvas-share gates start with no contextual property panel open.
            Descendants<Button>(window.Editor!).Single(button => Equals(button.Content, "选择 / 移动"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        samples.Add(new { totalEditableFields = allFields.Count, displayedEditableFields = observedFields.Count,
            allFieldsDisplayed = observedFields.SetEquals(allFields) });
        return valid && allFields.Count >= 3 && observedFields.SetEquals(allFields);
    }

    private static object LayoutMetrics(FrameworkElement element) => new
    {
        type = element.GetType().Name, element.Name, element.ActualWidth, element.ActualHeight,
        desiredWidth = element.DesiredSize.Width, desiredHeight = element.DesiredSize.Height,
        element.MinHeight, maxHeight = double.IsFinite(element.MaxHeight) ? (double?)element.MaxHeight : null,
        margin = element.Margin.ToString(), visibility = element.Visibility.ToString(),
        element.IsMeasureValid, element.IsArrangeValid
    };

    private static bool InBounds(FrameworkElement control, Window window)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(control); parent is not null && parent != window; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollContentPresenter presenter && !Within(control, presenter)) return false;
        return Within(control, (FrameworkElement)window.Content);
    }
    private static bool Within(FrameworkElement control, FrameworkElement root)
    {
        if (!control.IsVisible || control.ActualWidth < 1 || control.ActualHeight < 1) return false;
        Rect rectangle = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
        return rectangle.Left >= -.5 && rectangle.Top >= -.5 && rectangle.Right <= root.ActualWidth + .5 && rectangle.Bottom <= root.ActualHeight + .5;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T item) yield return item; foreach (var next in Descendants<T>(child)) yield return next; }
    }
    private static BitmapSource Pattern(int width = 640, int height = 360)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x % 256); pixels[i + 1] = (byte)(y % 256); pixels[i + 2] = (byte)((x / 12 + y / 12) % 2 * 180); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
}
