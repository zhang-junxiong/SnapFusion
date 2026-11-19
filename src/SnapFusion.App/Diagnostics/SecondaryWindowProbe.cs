using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static class SecondaryWindowProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("SECONDARY_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var theme = Environment.GetEnvironmentVariable("SNAPFUSION_PROBE_THEME") == "Dark" ? AppTheme.Dark : AppTheme.Light;
        UiTheme.Apply(theme);
        var log = new SafeDiagnosticsLog(Path.Combine(directory, "logs"));
        await using var history = new HistoryService(Path.Combine(directory, "history"), log, _ => { });
        var bitmap = Pattern();
        await history.ReadAsync(r => { r.Save(ImageTransfer.EncodePng(bitmap), new HistoryMetadata()); return true; }, CancellationToken.None);
        using var pins = new PinManager(); pins.Create(bitmap).Topmost = false;
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); string? failure = null;
        try
        {
            foreach (string kind in new[] { "history", "settings", "pins" })
            {
                string errorText = string.Join('\n', Enumerable.Repeat("保存未完成，请检查本地存储后重试。", 30));
                Window window = kind switch
                {
                    "history" => new HistoryWindow(history, (_, _) => { }, _ => { }, log),
                    "pins" => new PinManagementWindow(pins, new PinLayoutStore(Path.Combine(directory, "layouts.json"))),
                    _ => new SettingsWindow(new AppSettings(), _ => Task.FromResult<string?>(errorText))
                };
                window.ShowActivated = false;
                try
                {
                    window.Show(); await Idle();
                    if (kind == "history")
                    {
                        var ready = DateTime.UtcNow.AddSeconds(10);
                        while (!Children<Button>(window).Single(b => Equals(b.Content, "打开编辑")).IsEnabled)
                        { if (DateTime.UtcNow > ready) throw new TimeoutException(); await Idle(); }
                    }
                    var sizing = window switch { HistoryWindow h => h.WorkAreaSizing, PinManagementWindow p => p.WorkAreaSizing, SettingsWindow s => s.WorkAreaSizing, _ => throw new InvalidOperationException() };
                    foreach (var size in new[] { (960, 516), (683, 360) })
                    {
                        window.Width = 1120; window.Height = 800; sizing.Apply(new(0, 0, size.Item1, size.Item2), 1); await Idle();
                        string key = $"{kind}-{size.Item1}x{size.Item2}";
                        FrameworkElement body = kind switch { "history" => Children<ListBox>(window).Single(), "pins" => Children<DataGrid>(window).Single(), _ => Children<TabControl>(window).Single() };
                        checks[key + "-fits"] = window.ActualWidth <= size.Item1 + .5 && window.ActualHeight <= size.Item2 + .5;
                        checks[key + "-body-usable"] = body.ActualHeight >= 80 && (body is not ListBox list || list.Items.Count == 1) && (body is not DataGrid table || table.Items.Count == 1);
                        if (kind == "history")
                        {
                            var preview = Children<Image>(window).Single(image => image.Source is not null && double.IsNaN(image.Width));
                            var frame = (Border)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(preview));
                            checks[key + "-body-usable"] &= frame.ActualHeight >= 80 && Visible(frame, window);
                        }
                        string[] labels = kind switch
                        {
                            "history" => ["搜索", "刷新", "打开编辑", "保存标签", "永久删除内部副本"],
                            "pins" => ["设置分组", "锁定", "保存所选布局…", "应用布局", "删除布局…"],
                            _ => ["保存设置", "取消"]
                        };
                        bool reachable = true;
                        foreach (string label in labels)
                        {
                            var button = Children<Button>(window).Single(b => Equals(b.Content, label));
                            button.BringIntoView(); await Idle(); reachable &= Visible(button, window);
                        }
                        checks[key + "-commands-reachable"] = reachable;
                        samples.Add(new { kind, width = window.ActualWidth, height = window.ActualHeight, bodyHeight = body.ActualHeight });
                        Snapshot(window, Path.Combine(directory, key + ".png"));
                    }
                    if (kind == "settings")
                    {
                        var tabs = Children<TabControl>(window).Single(); tabs.SelectedIndex = 2; await Idle();
                        checks["settings-discloses-optional-original"] = Children<TextBlock>(window).Any(t =>
                            t.Text.Contains("默认只保存合成图", StringComparison.Ordinal) &&
                            t.Text.Contains("下次输出保留可编辑原图", StringComparison.Ordinal) &&
                            t.Text.Contains("原图和标注", StringComparison.Ordinal) &&
                            t.Text.Contains("裁剪、遮挡前内容可恢复", StringComparison.Ordinal));
                        var save = Children<Button>(window).Single(b => Equals(b.Content, "保存设置"));
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Idle();
                        checks["settings-long-error-keeps-retry-and-inputs"] = Children<TextBlock>(window).Any(t => t.Text == errorText) && save.IsEnabled && Visible(save, window) && tabs.ActualHeight >= 80;
                        Snapshot(window, Path.Combine(directory, "settings-long-error.png"));
                    }
                }
                finally { window.Close(); }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name; }
        bool passed = failure is null && checks.Count == 20 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, theme = theme.ToString(), checks, samples, scope = "Generated images, isolated local data and owned windows; no physical input, clipboard, display configuration change or actual settings apply." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
    internal static async Task Idle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(40); }
    internal static bool Visible(FrameworkElement item, Window window)
    {
        bool Within(FrameworkElement root)
        {
            Rect r = item.TransformToAncestor(root).TransformBounds(new Rect(item.RenderSize));
            return r.Left >= -.5 && r.Top >= -.5 && r.Right <= root.ActualWidth + .5 && r.Bottom <= root.ActualHeight + .5;
        }
        if (!item.IsVisible || !Within((FrameworkElement)window.Content)) return false;
        for (DependencyObject? p = VisualTreeHelper.GetParent(item); p is not null && p != window; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollContentPresenter presenter && !Within(presenter)) return false;
        return true;
    }
    internal static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T item) yield return item; foreach (var next in Children<T>(child)) yield return next; }
    }
    internal static void Snapshot(Window window, string path)
    {
        var shot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        shot.Render(window); shot.Freeze(); File.WriteAllBytes(path, ImageTransfer.EncodePng(shot));
    }
    internal static BitmapSource Pattern()
    {
        const int width = 320, height = 180; byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)x; pixels[i + 1] = (byte)y; pixels[i + 2] = 120; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
}
