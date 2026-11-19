using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData(840, 600)]
    [InlineData(1120, 820)]
    [InlineData(683, 360)]
    public Task CaptureOptionsHaveOneScrollAndKeepPrimaryCommandsStationary(int width, int height) => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360));
        window.MinWidth = window.MinHeight = 0; window.Width = width; window.Height = height;
        await LayoutIdle();
        var more = LayoutChildren<Expander>(window).Single(expander => expander.Header is string text && text.StartsWith("截图与录制选项"));
        var capture = Buttons(window).Single(button => Equals(button.Content, "区域 / 窗口截图"));
        double top = capture.TranslatePoint(new Point(), window).Y;
        more.IsExpanded = true; await LayoutIdle();
        var drawer = Assert.IsType<ScrollViewer>(more.Content);
        Assert.True(drawer.ActualHeight > 0);
        for (DependencyObject? parent = VisualTreeHelper.GetParent(drawer); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            Assert.False(parent is ScrollViewer scroll && scroll.VerticalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible);
        drawer.ScrollToEnd(); await LayoutIdle();
        var recovery = Buttons(window).Single(button => Equals(button.Content, "录制恢复…"));
        AssertVisibleWithin(recovery, drawer);
        Assert.Equal(top, capture.TranslatePoint(new Point(), window).Y);
        AssertVisibleWithin(capture, (FrameworkElement)window.Content);
        Assert.InRange(LayoutViewport(window).ActualHeight, height < 400 ? 64 : 120, height);
    });
}
