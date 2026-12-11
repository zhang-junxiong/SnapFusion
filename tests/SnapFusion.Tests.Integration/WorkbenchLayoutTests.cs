using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData(840, 600)]
    [InlineData(1120, 820)]
    [InlineData(1280, 720)]
    public Task WorkbenchKeepsCanvasAndCoreActionsVisibleAtSupportedSizes(int width, int height) => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); window.Width = width; window.Height = height; await LayoutIdle();
        Assert.InRange(LayoutViewport(window).ActualHeight, 120, height);
        double canvasRatio = LayoutViewport(window).ActualHeight / ((FrameworkElement)window.Content).ActualHeight;
        Assert.True(canvasRatio >= (height >= 800 ? .70 : .60), $"Canvas height ratio {canvasRatio:P1} at {width}x{height}.");
        AssertFits(window);
        foreach (string label in new[] { "区域 / 窗口截图", "打开图片…", "复制  Ctrl+C", "保存…  Ctrl+S", "贴出当前图", "取消当前操作  Esc" })
            AssertVisibleWithin(Buttons(window).Single(b => Equals(b.Content, label)), (FrameworkElement)window.Content);
        foreach (string label in new[] { "选择 / 移动", "马赛克", "取消当前操作  Esc" })
        {
            var button = Buttons(window.Editor!).Single(b => Equals(b.Content, label));
            button.BringIntoView(); await LayoutIdle();
            AssertVisibleWithin(button, (FrameworkElement)window.Content);
        }
        Assert.False(LayoutChildren<Expander>(window).Single(e => e.Header is string header && header.StartsWith("截图选项")).IsExpanded);
    });

    [Theory]
    [InlineData(64, 32768)]
    [InlineData(32768, 64)]
    [InlineData(1, 32768)]
    [InlineData(32768, 1)]
    [InlineData(640, 360)]
    public Task FitViewTracksActualViewportAndSupportsVeryLongImages(int width, int height) => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(width, height)); await LayoutIdle();
        window.Width = 840; window.Height = 600; await LayoutIdle(); AssertFits(window);
        if (height == 32768) Assert.InRange(window.Editor!.Zoom, 1d / 32768, .019999);
        window.Width = 1280; window.Height = 900; await LayoutIdle(); AssertFits(window);
    });

    [Fact]
    public Task ManualZoomIsNotOverriddenByWindowResizeAndCanReturnToFit() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); await LayoutIdle();
        var zoom = LayoutChildren<ComboBox>(window.Editor!).Single(c => c.Items.Contains("适应"));
        zoom.SelectedItem = "200%"; window.Width = 840; window.Height = 600; await LayoutIdle();
        Assert.Equal(2, window.Editor!.Zoom); Assert.True(LayoutViewport(window).ScrollableHeight > 0);
        zoom.SelectedItem = "适应"; await LayoutIdle(); AssertFits(window);
    });

    [Fact]
    public Task ExpandedAuxiliaryPanelsKeepCanvasAndBringCommandsIntoView() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); window.Width = 840; window.Height = 600; await LayoutIdle();
        var more = LayoutChildren<Expander>(window).Single(e => e.Header is string header && header.StartsWith("截图选项"));
        more.IsExpanded = true;
        Buttons(window.Editor!).Single(button => Equals(button.Content, "图像调整")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await LayoutIdle();
        var auxiliary = LayoutChildren<Expander>(window.Editor!).Single(); Assert.True(auxiliary.IsExpanded);
        Assert.InRange(LayoutViewport(window).ActualHeight, 120, 600); AssertFits(window);
        foreach (string label in new[] { "当前屏幕", "全部屏幕", "长截图…", "录制区域…", "录制恢复…" })
        {
            bool recording = label.StartsWith("录制");
            if (recording) { window.NavigateTo(SnapFusion.App.WorkbenchPage.Recording); await LayoutIdle(); }
            var button = Buttons(window).Single(b => Equals(b.Content, label)); button.BringIntoView(); await LayoutIdle();
            AssertVisibleWithin(button, recording ? window.ActivePageContent : (FrameworkElement)more.Content);
            window.NavigateTo(SnapFusion.App.WorkbenchPage.Home); await LayoutIdle();
        }
        var background = Buttons(window.Editor!).Single(b => Equals(b.Content, "背景 / 边框…"));
        background.BringIntoView(); await LayoutIdle();
        var toolScroll = LayoutChildren<ScrollViewer>(window.Editor!).Single(v => v.Content is StackPanel);
        AssertVisibleWithin(background, toolScroll); AssertFits(window);
        more.IsExpanded = false; auxiliary.IsExpanded = false; await LayoutIdle(); AssertFits(window);
    });

    [Fact]
    public Task LongStatusFeedbackCannotDisplaceCanvasOrCoreActions() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); window.Width = 840; window.Height = 600;
        var status = LayoutChildren<ScrollViewer>(window).Single(v => v.Content is TextBlock);
        ((TextBlock)status.Content).Text = string.Join('\n', Enumerable.Repeat("错误原因与恢复步骤，当前图片仍保留。", 30)); await LayoutIdle();
        Assert.InRange(status.ActualHeight, 1, 44); Assert.True(status.ScrollableHeight > 0);
        Assert.InRange(LayoutViewport(window).ActualHeight, 120, 600); AssertFits(window);
        AssertVisibleWithin(Buttons(window).Single(b => Equals(b.Content, "保存…  Ctrl+S")), (FrameworkElement)window.Content);
    });

    [Fact]
    public Task PendingOutputCancelActionIsVisibleWithoutOpeningMoreTools() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); window.Width = 840; window.Height = 600; await LayoutIdle();
        var cancel = Buttons(window).Single(b => Equals(b.Content, "取消输出")); Assert.False(cancel.IsVisible);
        var entered = new TaskCompletionSource(); var release = new TaskCompletionSource();
        Task output = window.CopyCurrentAsync(async _ => { entered.SetResult(); await release.Task; });
        try
        {
            await entered.Task; await LayoutIdle(); Assert.True(cancel.IsVisible); Assert.True(cancel.IsEnabled);
            AssertVisibleWithin(cancel, (FrameworkElement)window.Content); AssertFits(window);
        }
        finally { release.TrySetResult(); await output; }
        await LayoutIdle(); Assert.False(cancel.IsVisible);
    });

    private static ScrollViewer LayoutViewport(WorkbenchWindow window) => LayoutChildren<ScrollViewer>(window.Editor!)
        .Single(v => v.Content?.GetType().Name == "EditorSurface");
    private static void AssertFits(WorkbenchWindow window)
    {
        var view = LayoutViewport(window); var surface = (FrameworkElement)view.Content;
        Assert.True(surface.ActualWidth <= view.ViewportWidth + .5, $"{surface.ActualWidth} > viewport {view.ViewportWidth}");
        Assert.True(surface.ActualHeight <= view.ViewportHeight + .5, $"{surface.ActualHeight} > viewport {view.ViewportHeight}");
    }
    private static void AssertVisibleWithin(FrameworkElement control, FrameworkElement root)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(control); parent is not null && parent != root; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollContentPresenter presenter)
            {
                Rect clipped = control.TransformToAncestor(presenter).TransformBounds(new Rect(control.RenderSize));
                Assert.True(clipped.Left >= -.5 && clipped.Top >= -.5 && clipped.Right <= presenter.ActualWidth + .5 && clipped.Bottom <= presenter.ActualHeight + .5,
                    $"{control.GetType().Name} {clipped} outside scroll viewport {presenter.ActualWidth}x{presenter.ActualHeight}");
            }
        Assert.True(control.IsVisible); Rect rect = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
        Assert.True(rect.Left >= -.5 && rect.Top >= -.5 && rect.Right <= root.ActualWidth + .5 && rect.Bottom <= root.ActualHeight + .5,
            $"{control.GetType().Name} {rect} outside {root.ActualWidth}x{root.ActualHeight}");
    }
    private static async Task LayoutIdle()
    { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(30, TestContext.Current.CancellationToken); }
    private static IEnumerable<T> LayoutChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T item) yield return item; foreach (var next in LayoutChildren<T>(child)) yield return next; }
    }
    private static BitmapSource LayoutImage(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4]; for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
}
