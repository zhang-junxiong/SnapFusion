using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task InlineNumberingContinuesAfterUndoAndAnotherTool() => OnSta(async () =>
    {
        var session = new CaptureSession(BuildFrame(), new PixelRect(20, 30, 150, 85));
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Click(window, "编号");
            var p = ImagePoint(window, 10, 12);
            window.CommitRectangle(p, p);
            p = ImagePoint(window, 70, 32);
            window.CommitRectangle(p, p);
            Assert.Equal(new[] { 1, 2 }, session.Document.Items.Select(item => item.Number));
            window.Undo();
            Click(window, "荧光笔");
            window.CommitRectangle(ImagePoint(window, 20, 60), ImagePoint(window, 120, 60));
            var marker = session.Document.Items.Last();
            Assert.Equal(AnnotationKind.Highlighter, marker.Kind);
            Assert.Equal("#FACC15", marker.Color);
            Assert.Equal(16, marker.StrokeWidth);
            Click(window, "编号");
            window.CommitRectangle(ImagePoint(window, 147, 82), ImagePoint(window, 147, 82));
            Assert.Equal(2, session.Document.Items.Last().Number);
            Assert.True(session.Document.Items.Last().Bounds.Right <= session.Region.Width);
            Assert.Equal(3, AnnotationDocument.FromJson(session.Document.ToJson()).Items.Count);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task UnpinnedToolCanStillBeSelectedFromTheToolbarMenu() => OnSta(async () =>
    {
        string? saved = null;
        var window = new QuickEditWindow(new CaptureSession(BuildFrame(), new PixelRect(20, 30, 150, 80)), new QuickEditServices
        {
            InitialPinnedTools = "Rectangle", RememberPinnedTools = value => saved = value,
            CopyAsync = (_, _) => Task.CompletedTask, PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var marker = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "荧光笔");
            Assert.Equal(Visibility.Collapsed, marker.Visibility);
            Click(window, "更多标注工具");
            var pinned = Descendants<CheckBox>(window).Single(box => AutomationProperties.GetName(box) == "固定荧光笔");
            pinned.IsChecked = true;
            pinned.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(Visibility.Visible, marker.Visibility);
            Assert.Equal("Rectangle,Highlighter", saved);
            Click(window, "使用编号");
            Assert.Contains("连续编号", window.StatusText);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void ToolbarPropertyChoicesStayOnNegativeCoordinateDisplay(double scale)
    {
        var work = new PixelRect(-1920, -200, 1920, 1060);
        var target = new Size(64, 28);
        var popup = new Size(115, 150);
        var bottomRight = new Point(work.Right - target.Width * scale, work.Bottom - target.Height * scale);
        var offset = QuickEditWindow.PropertyPopupOffset(bottomRight, target, popup, work, scale, scale);
        Assert.Equal(-popup.Height, offset.Y);
        Assert.Equal(target.Width - popup.Width, offset.X);
        var topLeft = new Point(work.X, work.Y);
        Assert.Equal(new Point(0, target.Height),
            QuickEditWindow.PropertyPopupOffset(topLeft, target, popup, work, scale, scale));
    }
}
