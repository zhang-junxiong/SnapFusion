using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Worker.Protocol;
using static SnapFusion.App.Diagnostics.SecondaryWindowProbe;

namespace SnapFusion.App.Diagnostics;

public static class ToolWindowProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("TOOL_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var theme = Environment.GetEnvironmentVariable("SNAPFUSION_PROBE_THEME") == "Dark" ? AppTheme.Dark : AppTheme.Light;
        UiTheme.Apply(theme);
        var checks = new Dictionary<string, bool>(); var samples = new List<object>(); string? failure = null;
        var image = Pattern(); byte[] pixels = new byte[320 * 180 * 4]; image.CopyPixels(pixels, 1280, 0);
        var frame = new CaptureFrame(new PixelPoint(0, 0), 320, 180, 1280, pixels);
        try
        {
            foreach (string kind in new[] { "offline", "compare", "attachment", "recording", "scroll" })
            {
                BitmapSource? delivered = null;
                Window window = kind switch
                {
                    "offline" => new AdvancedToolsWindow(image, _ => false, bitmap => { delivered = bitmap; return true; }),
                    "compare" => new ComparisonWindow(),
                    "attachment" => new BugAttachmentWindow(image),
                    "recording" => new RecordingWindow(Path.Combine(directory, "recording")),
                    _ => new ScrollCaptureWindow(frame, _ => { }, new(
                        (_, _, _, _, _) => throw new InvalidOperationException("LAYOUT_ONLY"),
                        _ => throw new InvalidOperationException("LAYOUT_ONLY"), _ => throw new InvalidOperationException("LAYOUT_ONLY")))
                };
                window.ShowActivated = false; window.Topmost = false;
                try
                {
                    window.Show(); await Idle();
                    if (window is AdvancedToolsWindow offline)
                    {
                        Children<TabControl>(window).Single().SelectedIndex = 2; await Idle();
                        Children<TextBox>(window).Single(t => AutomationProperties.GetName(t) == "用于生成二维码的文本").Text = "SnapFusion compact offline";
                        Click(window, "生成二维码"); await offline.PendingOperation; Click(window, "二维码回到编辑器"); await offline.PendingOperation;
                        checks["offline-generated-image-delivered"] = delivered is { IsFrozen: true, PixelWidth: > 0 };
                    }
                    if (window is ComparisonWindow comparison)
                    {
                        await comparison.SetImageAsync(true, image); await comparison.SetImageAsync(false, image); await comparison.PendingOperation;
                        checks["compare-real-worker-result"] = comparison.CurrentMetrics?.ChangedPixels == 0 && MainPreview(window).Source is not null;
                    }
                    if (window is BugAttachmentWindow attachment)
                        checks["attachment-local-plan-default"] = attachment.CurrentPlan.Environment is null && attachment.CurrentPlan.Image.PixelWidth == 320;
                    if (window is RecordingWindow recording)
                    {
                        await recording.PendingOperation;
                        checks["recording-isolated-list-ready"] = recording.CurrentStatus.Success && recording.CurrentStatus.State == RecordingState.Ready && Children<ListBox>(window).Single().Items.Count == 0;
                    }
                    if (window is ScrollCaptureWindow scroll)
                        checks["scroll-generated-first-frame"] = !scroll.IsProcessing && MainPreview(window).Source is BitmapSource;
                    foreach (var size in new[] { (960, 516), (683, 360) })
                    {
                        window.Width = 1120; window.Height = 820; Sizing(window).Apply(new(0, 0, size.Item1, size.Item2), 1); await Idle();
                        string key = $"{kind}-{size.Item1}x{size.Item2}";
                        foreach (var scrollViewer in Children<ScrollViewer>(window)) scrollViewer.ScrollToTop();
                        await Idle(); Snapshot(window, Path.Combine(directory, key + "-overview.png"));
                        checks[key + "-fits"] = window.ActualWidth <= size.Item1 + .5 && window.ActualHeight <= size.Item2 + .5;
                        double bodyHeight = ((FrameworkElement)window.Content).ActualHeight;
                        bool usable = true, reachable = true;
                        if (window is AdvancedToolsWindow)
                        {
                            var tabs = Children<TabControl>(window).Single(); bodyHeight = tabs.ActualHeight;
                            for (int tab = 0; tab < 3; tab++)
                            {
                                tabs.SelectedIndex = tab; await Idle();
                                foreach (var box in Children<TextBox>(tabs).Where(box => !InsideComboBox(box)).ToArray())
                                { box.BringIntoView(); await Idle(); usable &= Visible(box, window) && box.ActualHeight >= 80; }
                                reachable &= await Commands(window, Children<Button>(tabs).Select(b => (string)b.Content).ToArray());
                                foreach (var scrollViewer in Children<ScrollViewer>(tabs)) scrollViewer.ScrollToTop();
                                await Idle(); Snapshot(window, Path.Combine(directory, key + $"-tab-{tab}.png"));
                            }
                            var qrPreview = Children<Image>(window).Single(i => AutomationProperties.GetName(i) == "生成的二维码预览");
                            qrPreview.BringIntoView(); await Idle(); usable &= Visible(qrPreview, window) && qrPreview.ActualHeight >= 80;
                            Snapshot(window, Path.Combine(directory, key + "-qr.png"));
                        }
                        if (window is ComparisonWindow or ScrollCaptureWindow)
                        {
                            var preview = MainPreview(window);
                            var border = PreviewFrame(preview);
                            bodyHeight = border.ActualHeight; usable &= Visible(border, window) && preview.Source is not null;
                            if (window is ScrollCaptureWindow)
                                usable &= preview.IsVisible && preview.ActualHeight >= 80 && Visible(preview, window);
                            if (window is ComparisonWindow && preview.Source is BitmapSource bitmap)
                            {
                                var line = Children<Border>(window).Single(b => AutomationProperties.GetName(b) == "对比图片分界线");
                                Rect imageBounds = preview.TransformToAncestor(border).TransformBounds(new Rect(preview.RenderSize));
                                Rect lineBounds = line.TransformToAncestor(border).TransformBounds(new Rect(line.RenderSize));
                                double scale = Math.Min(imageBounds.Width / bitmap.PixelWidth, imageBounds.Height / bitmap.PixelHeight);
                                double imageHeight = bitmap.PixelHeight * scale, top = imageBounds.Top + (imageBounds.Height - imageHeight) / 2;
                                usable &= Math.Abs(lineBounds.Top - top) <= 1.5 && Math.Abs(lineBounds.Bottom - top - imageHeight) <= 1.5;
                            }
                        }
                        reachable &= await Commands(window, kind switch
                        {
                            "offline" => ["取消处理"],
                            "compare" => ["打开 A…", "打开 B…", "取消计算", "保存差异 PNG…", "应用偏移"],
                            "attachment" => ["导出上述附件…", "取消导出"],
                            "recording" => ["开始录制", "暂停", "停止录制", "取消编码", "另存为…", "刷新列表", "删除所选暂存"],
                            _ => ["应用设置并开始", "重新取首帧并清空进度", "手动添加当前画面", "自动滚动", "跟随我的滚动", "撤回最后一段",
                                "暂停", "保存已接部分…", "完成回编辑器", "取消并丢弃"]
                        });
                        checks[key + "-body-usable"] = usable && bodyHeight >= 80;
                        checks[key + "-commands-reachable"] = reachable;
                        samples.Add(new { kind, width = window.ActualWidth, height = window.ActualHeight, bodyHeight });
                        Snapshot(window, Path.Combine(directory, key + ".png"));
                    }
                }
                finally
                {
                    window.Close();
                    await (window switch
                    {
                        RecordingWindow r => r.CleanupTask, ComparisonWindow c => c.CleanupTask,
                        BugAttachmentWindow b => b.CleanupTask, ScrollCaptureWindow s => s.CleanupTask,
                        AdvancedToolsWindow a => a.PendingOperation, _ => Task.CompletedTask
                    });
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name; }
        bool passed = failure is null && checks.Count == 35 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, theme = theme.ToString(), checks, samples, scope = "Owned windows and generated images; real QR/comparison worker and isolated recording list. Scroll layout only, no capture/scroll invocation. No clipboard, physical input, settings change or user data export." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
    private static Image MainPreview(Window window) => Children<Image>(window).Single(image => AutomationProperties.GetName(image) ==
        (window is ScrollCaptureWindow ? "已接受的长截图预览" : "实际图片对比预览"));

    private static Border PreviewFrame(Image preview)
    {
        for (var parent = VisualTreeHelper.GetParent(preview); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Border border) return border;
        throw new InvalidOperationException("PREVIEW_FRAME_MISSING");
    }

    private static void Click(Window window, string label) => Children<Button>(window).Single(b => Equals(b.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task<bool> Commands(Window window, string[] labels)
    {
        bool result = true;
        foreach (string label in labels)
        { var button = Children<Button>(window).Single(b => Equals(b.Content, label)); button.BringIntoView(); await Idle(); result &= Visible(button, window); }
        return result;
    }
    private static bool InsideComboBox(DependencyObject element)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is ComboBox) return true;
        return false;
    }
    private static WindowWorkArea Sizing(Window window) => window switch
    {
        AdvancedToolsWindow a => a.WorkAreaSizing, ComparisonWindow c => c.WorkAreaSizing,
        BugAttachmentWindow b => b.WorkAreaSizing, RecordingWindow r => r.WorkAreaSizing,
        ScrollCaptureWindow s => s.WorkAreaSizing, _ => throw new ArgumentException()
    };
}
