using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task BottomRightToolbarKeepsOutputButtonsInPlaceWhileOpeningMenusAndUnpinning() => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        var source = BuildFrame();
        var frame = new CaptureFrame(new(work.Right - source.Width, work.Bottom - source.Height),
            source.Width, source.Height, source.Stride, source.Bgra32);
        var selection = new PixelRect(work.Right - 23, work.Bottom - 19, 20, 16);
        var window = new QuickEditWindow(new CaptureSession(frame, selection), NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var outputs = new[] { "复制", "贴图", "保存…" }.Select(name =>
                Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == name)).ToArray();
            var initial = outputs.Select(button => button.PointToScreen(new())).ToArray();
            Assert.True(initial[0].X < initial[1].X && initial[1].X < initial[2].X);
            Assert.All(initial, point => Assert.Equal(initial[0].Y, point.Y));
            foreach (var name in new[] { "文字", "更多标注工具" })
            {
                Click(window, name);
                window.UpdateLayout();
                VerifyOutputPositions();
            }
            var pin = Descendants<CheckBox>(window).Single(box => AutomationProperties.GetName(box) == "固定荧光笔");
            Assert.True(pin.IsVisible);
            var pinCenter = pin.TranslatePoint(new Point(pin.ActualWidth / 2, pin.ActualHeight / 2), window);
            Assert.True(window.InputHitTest(pinCenter) is DependencyObject hitPin &&
                (ReferenceEquals(pin, hitPin) || pin.IsAncestorOf(hitPin)));
            pin.IsChecked = false;
            pin.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            VerifyOutputPositions();

            void VerifyOutputPositions()
            {
                Assert.True(work.Contains(window.ToolbarBounds));
                Assert.True(window.ToolbarBounds.Intersect(selection).IsEmpty);
                for (int i = 0; i < outputs.Length; i++)
                {
                    var button = outputs[i];
                    Assert.True(button.IsVisible && button.ActualWidth >= 32 && button.ActualHeight >= 32);
                    Assert.Equal(initial[i], button.PointToScreen(new()));
                    var target = button.TranslatePoint(new Point(2, 2), window);
                    Assert.True(window.InputHitTest(target) is DependencyObject hit &&
                        (ReferenceEquals(button, hit) || button.IsAncestorOf(hit)));
                }
            }
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false, true, "复制", InlineEditOutcomeKind.Copied)]
    [InlineData(true, true, "贴图", InlineEditOutcomeKind.Pinned)]
    [InlineData(false, false, "保存…", InlineEditOutcomeKind.Saved)]
    [InlineData(true, false, "复制", InlineEditOutcomeKind.Copied)]
    public Task CornerToolbarSwitchesMenusWithoutMovingOutputButtons(bool right, bool bottom,
        string output, InlineEditOutcomeKind expected) => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        var source = BuildFrame();
        var frame = new CaptureFrame(new(right ? work.Right - source.Width : work.X,
            bottom ? work.Bottom - source.Height : work.Y), source.Width, source.Height, source.Stride, source.Bgra32);
        var selection = new PixelRect(right ? work.Right - 6 : work.X, bottom ? work.Bottom - 6 : work.Y, 6, 6);
        var window = new QuickEditWindow(new CaptureSession(frame, selection), NoOutputServices());
        try
        {
            var result = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var button = Descendants<Button>(window).Single(b => AutomationProperties.GetName(b) == output);
            var position = button.PointToScreen(new());
            Click(window, "文字");
            window.UpdateLayout();
            Assert.Equal(position, button.PointToScreen(new()));
            var font = Descendants<ComboBox>(window).Single(b => AutomationProperties.GetName(b) == "字号");
            font.IsDropDownOpen = true;
            Click(window, "更多标注工具");
            window.UpdateLayout();
            Assert.False(font.IsDropDownOpen);
            Assert.False(font.IsVisible);
            Assert.Equal(position, button.PointToScreen(new()));
            Click(window, "使用文字");
            window.UpdateLayout();
            Assert.True(font.IsVisible);
            Assert.Equal(position, button.PointToScreen(new()));
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
            Assert.True(window.InputHitTest(center) is DependencyObject hit &&
                (ReferenceEquals(button, hit) || button.IsAncestorOf(hit)));
            Click(window, output);
            Assert.Equal(expected, (await result.WaitAsync(TimeSpan.FromSeconds(5))).Kind);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void BottomRightToolbarAndPropertyMenuFitTheWorkAreaAcrossDpi(double scale)
    {
        var work = new PixelRect(-1280, -120, 1280, 680);
        var image = new PixelRect(work.Right - 28, work.Bottom - 21, 24, 18);
        int gap = (int)(8 * scale);
        var strip = QuickEditWindow.CalculateToolbarBounds(image, work, (int)(732 * scale), (int)(44 * scale), gap, gap);
        var open = QuickEditWindow.CalculateToolbarBounds(image, work, strip.Width, (int)(160 * scale), gap, gap);
        Assert.True(work.Contains(open));
        Assert.Equal(image.Y - gap, strip.Bottom);
        Assert.Equal(strip.Bottom, open.Bottom);
        Assert.Equal(strip.Right, open.Right);

        var marginSelection = new PixelRect(work.X, work.Bottom - 6, 6, 6);
        var marginStrip = QuickEditWindow.CalculateToolbarBounds(marginSelection, work, strip.Width,
            (int)(44 * scale), gap, gap);
        var marginOpen = QuickEditWindow.CalculateToolbarBounds(marginSelection, work, strip.Width,
            (int)(160 * scale), gap, gap);
        Assert.Equal(marginSelection.Y - gap, marginStrip.Bottom);
        Assert.Equal(marginStrip.Bottom, marginOpen.Bottom);

        // The lower candidate fits within the work area but would cover the image.
        var selected = new PixelRect(work.Right - (int)(120 * scale), work.Bottom - (int)(160 * scale),
            (int)(100 * scale), (int)(50 * scale));
        var anchor = new Point(selected.X, selected.Y - 34 * scale);
        var popup = new Size(115 * scale, 75 * scale);
        var offset = QuickEditWindow.PropertyPopupOffset(anchor, new Size(64 * scale, 28 * scale), popup, work,
            selection: selected);
        Assert.Equal(-popup.Height, offset.Y);
        var menu = new Rect(anchor + (Vector)offset, popup);
        Assert.True(new Rect(work.X, work.Y, work.Width, work.Height).Contains(menu));

        var tall = new PixelRect(work.Right - 64, work.Y, 32, work.Height);
        var beside = QuickEditWindow.CalculateToolbarBounds(tall, work, (int)(400 * scale), (int)(90 * scale), gap, gap);
        Assert.True(work.Contains(beside) && beside.Right <= tall.X);
    }
}
