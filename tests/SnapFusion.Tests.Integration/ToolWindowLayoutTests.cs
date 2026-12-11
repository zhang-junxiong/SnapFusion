using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Theory]
    [InlineData(900, 100)]
    [InlineData(100, 900)]
    public Task ComparisonDividerTracksTheActualLetterboxedImage(int imageWidth, int imageHeight) => WithToolWindow("compare", async window =>
    {
        ToolSizing(window).Apply(new(0, 0, 960, 516), 1); await SecondaryIdle();
        var comparison = (ComparisonWindow)window;
        var image = Fixture(imageWidth, imageHeight);
        await comparison.SetImageAsync(true, image); await comparison.SetImageAsync(false, image); await comparison.PendingOperation;
        var mode = Descendants<ComboBox>(window).Single(c => AutomationProperties.GetName(c) == "查看");
        var split = Descendants<Slider>(window).Single(c => AutomationProperties.GetName(c) == "A 占比");
        foreach (int modeIndex in new[] { 0, 2 })
        {
            mode.SelectedIndex = modeIndex; split.Value = 30; await comparison.PendingOperation; await SecondaryIdle();
            window.Height = modeIndex == 0 ? 650 : 516; await SecondaryIdle();
            var preview = Descendants<Image>(window).Single();
            var divider = Descendants<Border>(window).Single(b => AutomationProperties.GetName(b) == "对比图片分界线");
            var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(preview.Source);
            var root = (FrameworkElement)window.Content;
            Rect imageBounds = preview.TransformToAncestor(root).TransformBounds(new Rect(preview.RenderSize));
            Rect lineBounds = divider.TransformToAncestor(root).TransformBounds(new Rect(divider.RenderSize));
            double scale = Math.Min(imageBounds.Width / bitmap.PixelWidth, imageBounds.Height / bitmap.PixelHeight);
            double renderedWidth = bitmap.PixelWidth * scale, renderedHeight = bitmap.PixelHeight * scale;
            double top = imageBounds.Top + (imageBounds.Height - renderedHeight) / 2;
            double x = imageBounds.Left + (imageBounds.Width - renderedWidth) / 2 + renderedWidth * (modeIndex == 0 ? .5 : .3);
            Assert.InRange(Math.Abs(lineBounds.Top - top), 0, 1.5);
            Assert.InRange(Math.Abs(lineBounds.Bottom - (top + renderedHeight)), 0, 1.5);
            Assert.InRange(Math.Abs(lineBounds.Left + lineBounds.Width / 2 - x), 0, 1.5);
            AssertSecondaryVisible(divider, window);
        }
    });

    [Fact]
    public Task CompactGeneratedQrCanBeViewedWholeAndReturnedToEditor() => WithToolWindow("offline", async window =>
    {
        ToolSizing(window).Apply(new(0, 0, 683, 360), 1);
        var tabs = Descendants<TabControl>(window).Single(); tabs.SelectedIndex = 2; await SecondaryIdle();
        Descendants<TextBox>(window).Single(t => AutomationProperties.GetName(t) == "用于生成二维码的文本").Text = "SnapFusion compact QR";
        Descendants<Button>(window).Single(b => Equals(b.Content, "生成二维码")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ((AdvancedToolsWindow)window).PendingOperation; await SecondaryIdle();
        var preview = Descendants<Image>(window).Single(i => AutomationProperties.GetName(i) == "生成的二维码预览");
        Assert.NotNull(preview.Source); preview.BringIntoView(); await SecondaryIdle();
        Assert.InRange(preview.ActualHeight, 80, tabs.ActualHeight - 48); AssertSecondaryVisible(preview, window);
        var send = Descendants<Button>(window).Single(b => Equals(b.Content, "二维码回到编辑器")); Assert.True(send.IsEnabled);
        send.BringIntoView(); await SecondaryIdle(); AssertSecondaryVisible(send, window);
        send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await ((AdvancedToolsWindow)window).PendingOperation;
    });

    [Theory]
    [InlineData("offline", 920, 640)]
    [InlineData("compare", 760, 600)]
    [InlineData("attachment", 500, 550)]
    [InlineData("recording", 520, 560)]
    [InlineData("scroll", 560, 580)]
    public Task ToolWindowUsesWorkAreaAndRestoresMinimum(string kind, int minimumWidth, int minimumHeight) => WithToolWindow(kind, async window =>
    {
        var sizing = ToolSizing(window); window.Width = 2000; window.Height = 2000;
        sizing.Apply(new(0, 0, 1366, 720), 2); await SecondaryIdle();
        Assert.Equal(683, window.Width); Assert.Equal(360, window.Height);
        Assert.Equal(Math.Min(minimumWidth, 683), window.MinWidth); Assert.Equal(360, window.MinHeight);
        sizing.Apply(new(0, 0, 2560, 1400), 1); await SecondaryIdle();
        Assert.Equal(minimumWidth, window.MinWidth); Assert.Equal(minimumHeight, window.MinHeight);
    }, show: false);

    [Fact]
    public Task OfflineLongResultsAndFeedbackKeepEditingAndCancelReachable() => WithToolWindow("offline", async window =>
    {
        ToolSizing(window).Apply(new(0, 0, 683, 360), 1); await SecondaryIdle();
        var result = Descendants<TextBox>(window).Single(t => AutomationProperties.GetName(t) == "可编辑的 OCR 识别结果");
        string text = string.Join('\n', Enumerable.Repeat("保留全部识别结果，可编辑并主动复制。", 200)); result.Text = text;
        Descendants<TextBlock>(window).Single(t => AutomationProperties.GetName(t) == "离线处理状态").Text = text;
        await SecondaryIdle(); result.BringIntoView(); await SecondaryIdle();
        Assert.Equal(text, result.Text); Assert.InRange(result.ActualHeight, 100, 200); AssertSecondaryVisible(result, window);
        await ToolButtonsVisible(window, ["复制文字结果", "取消处理"]);
        var cancel = Descendants<Button>(window).Single(b => Equals(b.Content, "取消处理")); AssertSecondaryVisible(cancel, window);
    });

    private static WindowWorkArea ToolSizing(Window window) => window switch
    {
        AdvancedToolsWindow a => a.WorkAreaSizing, ComparisonWindow c => c.WorkAreaSizing,
        BugAttachmentWindow b => b.WorkAreaSizing, RecordingWindow r => r.WorkAreaSizing,
        ScrollCaptureWindow s => s.WorkAreaSizing, _ => throw new ArgumentException()
    };

    [Theory]
    [InlineData("offline", 960, 516)]
    [InlineData("offline", 683, 360)]
    [InlineData("compare", 960, 516)]
    [InlineData("compare", 683, 360)]
    [InlineData("attachment", 960, 516)]
    [InlineData("attachment", 683, 360)]
    [InlineData("recording", 960, 516)]
    [InlineData("recording", 683, 360)]
    [InlineData("scroll", 960, 516)]
    [InlineData("scroll", 683, 360)]
    public Task ToolWindowKeepsResultsAndCommandsReachable(string kind, int width, int height) => WithToolWindow(kind, async window =>
    {
        window.MinWidth = window.MinHeight = 0; window.Width = width; window.Height = height; await SecondaryIdle();
        if (kind == "offline")
        {
            var tabs = Descendants<TabControl>(window).Single(); Assert.InRange(tabs.ActualHeight, 80, height);
            for (int index = 0; index < 3; index++)
            {
                tabs.SelectedIndex = index; await SecondaryIdle();
                foreach (var box in Descendants<TextBox>(tabs).ToArray())
                { box.BringIntoView(); await SecondaryIdle(); AssertSecondaryVisible(box, window); }
                await ToolButtonsVisible(window, Descendants<Button>(tabs).Select(b => (string)b.Content).ToArray());
            }
        }
        if (kind is "compare" or "scroll")
        {
            string previewName = kind == "scroll" ? "已接受的长截图预览" : "实际图片对比预览";
            var preview = Descendants<Image>(window).Single(image => AutomationProperties.GetName(image) == previewName);
            DependencyObject? ancestor = VisualTreeHelper.GetParent(preview);
            while (ancestor is not null and not Border) ancestor = VisualTreeHelper.GetParent(ancestor);
            var border = Assert.IsType<Border>(ancestor);
            Assert.InRange(border.ActualHeight, 80, height); AssertSecondaryVisible(border, window);
            AssertSecondaryVisible(preview, window);
            if (kind == "scroll") Assert.InRange(preview.ActualHeight, 80, height);
        }
        await ToolButtonsVisible(window, kind switch
        {
            "offline" => ["取消处理"],
            "compare" => ["打开 A…", "打开 B…", "取消计算", "保存差异 PNG…", "应用偏移"],
            "attachment" => ["导出上述附件…", "取消导出"],
            "recording" => ["开始录制", "暂停", "停止录制", "取消编码", "另存为…", "刷新列表", "删除所选暂存"],
            _ => ["应用设置并开始", "重新取首帧并清空进度", "手动添加当前画面", "自动滚动", "跟随我的滚动", "撤回最后一段", "暂停", "保存已接部分…", "完成回编辑器", "取消并丢弃"]
        });
    });

    private static async Task ToolButtonsVisible(Window window, string[] labels)
    {
        foreach (string label in labels)
        {
            var button = Descendants<Button>(window).Single(b => Equals(b.Content, label));
            button.BringIntoView(); await SecondaryIdle(); AssertSecondaryVisible(button, window);
        }
    }

    private static Task WithToolWindow(string kind, Func<Window, Task> action, bool show = true) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var image = Fixture(320, 180);
        var frame = new CaptureFrame(new PixelPoint(0, 0), 320, 180, 1280, new byte[320 * 180 * 4]);
        Window window = kind switch
        {
            "offline" => new AdvancedToolsWindow(image, _ => false, _ => false),
            "compare" => new ComparisonWindow(),
            "attachment" => new BugAttachmentWindow(image),
            "recording" => new RecordingWindow(directory.Path),
            _ => new ScrollCaptureWindow(frame, _ => { }, new(
                (_, _, _, _, _) => throw new InvalidOperationException("Layout test must not capture."),
                _ => throw new InvalidOperationException("Layout test must not capture."),
                _ => throw new InvalidOperationException("Layout test must not scroll.")))
        };
        window.ShowActivated = false; window.Topmost = false;
        try
        {
            if (show)
            {
                window.Show(); await SecondaryIdle();
                if (window is RecordingWindow recording) await recording.PendingOperation;
            }
            await action(window);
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
    });
}
