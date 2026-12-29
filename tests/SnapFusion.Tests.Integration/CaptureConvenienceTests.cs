using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Core.Geometry;
using SnapFusion.Ocr;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public void ExactRangeKeepsPixelDimensionsOnNegativeAndRightEdges()
    {
        var desktop = new PixelRect(-1920, -80, 3840, 1080);
        Assert.Equal(new(-1920, -80, 1280, 720), QuickEditWindow.ExactRange(desktop, new(-1920,-80,4,3), "1280", "720"));
        Assert.Equal(new(640, 280, 1280, 720), QuickEditWindow.ExactRange(desktop, new(1777,901,3,3), "1280", "720"));
        foreach (string invalid in new[] { "-1", "", "3841", "2.5", "0", "9999999999999" })
            Assert.Null(QuickEditWindow.ExactRange(desktop, desktop, invalid, "15"));
        Assert.Null(QuickEditWindow.ExactRange(desktop, desktop, "22", "1081"));
    }

    [Fact]
    public Task ExactRangeDialogAppliesOnceAndUndoRestoresOriginal() => OnSta(async () =>
    {
        var session = InputSession(100, 60);
        var initial = session.OutputBounds;
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Ready(window);
            await NativeClick(window, "调整范围");
            var button = (Button)typeof(QuickEditWindow).GetField("sizeAction",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
            var interaction = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single(w => w.Title == "选区尺寸");
                try
                {
                    var body = (StackPanel)dialog.Content;
                    var boxes = ((WrapPanel)body.Children[0]).Children.OfType<TextBox>().ToArray();
                    var apply = ((StackPanel)body.Children[2]).Children.OfType<Button>().Single(b => b.IsDefault);
                    boxes[0].Text = "0";
                    Assert.False(apply.IsEnabled);
                    boxes[0].Text = "120"; boxes[1].Text = "55";
                    Assert.True(apply.IsEnabled);
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await interaction.Task;
            Assert.Equal(120, session.OutputBounds.Width);
            Assert.Equal(55, session.OutputBounds.Height);
            await NativeClick(window, "撤销");
            Assert.Equal(initial, session.OutputBounds);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task CapturedRangeIgnoresDelayedButtonFreeMoveButCommitsRealRelease() => OnSta(async () =>
    {
        var session = InputSession(110, 70);
        var original = session.OutputBounds;
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window); await NativeClick(window,"调整范围");
            Point start = ImagePoint(window, 1, 1);
            await NativeMouse(window, 0x0200, start, 0);
            await NativeMouse(window, 0x0201, start, 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, -14,-10), 1);
            var pending = typeof(QuickEditWindow).GetField("pendingCrop",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var moved = Assert.IsType<SnapFusion.Editor.ImageCrop>(pending.GetValue(window));
            Assert.Equal(-14, moved.X); Assert.Equal(-10, moved.Y);
            await NativeMouse(window, 0x0200, start, 0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(window.IsMouseCaptured);
            Assert.Equal(moved, Assert.IsType<SnapFusion.Editor.ImageCrop>(pending.GetValue(window)));
            Assert.Equal(original,session.OutputBounds);
            await NativeMouse(window, 0x0202, ImagePoint(window, -9, -4), 0);
            Assert.False(window.IsMouseCaptured);
            Assert.Equal(new PixelRect(original.X-9,original.Y-4,119,74),session.OutputBounds);
            Assert.Equal(1,session.Revision);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public void EmptyThinOcrRetriesOnceUsingOnlyFlatColorAndClampsBoxes()
    {
        var pixels = new byte[124 * 16 * 4];
        Array.Fill(pixels, (byte)33);
        pixels[8] = 244;
        var request = new OcrRequest(pixels, 124, 16, 496, RetryEmptyLine: true);
        int calls = 0;
        byte[]? temp = null;
        var result = PaddleOcrProvider.ReadLineWithFallback(request, pixels, (data,h) =>
        {
            if (++calls == 1) { Assert.Same(pixels, data); return new([], request.Language); }
            Assert.Equal(112, h);
            temp = data;
            Assert.Equal(33, data[8]);
            Assert.Equal(244, data[48 * request.Stride + 8]);
            return new([new("unrelated", new(0,1,6,6), null), new("001230", new(2,45,100,25), null)], request.Language);
        }, CancellationToken.None);
        Assert.Equal(2, calls);
        Assert.Equal(new OcrBox(2,0,100,16), Assert.Single(result.Lines).Box);
        Assert.All(temp!, b => Assert.Equal(0, b));
        Assert.Equal(244, pixels[8]);
    }

    [Fact]
    public void OcrNeverReplacesANonemptyFirstReadOrPadsBackgroundIndexing()
    {
        var pixels = new byte[100 * 12 * 4];
        foreach (bool recover in new[] { false, true })
        {
            var request = new OcrRequest(pixels,100,12,400,RetryEmptyLine:recover);
            int calls = 0;
            OcrResult first = new(recover ? [new("0x80070005", new(0,0,80,11),null)] : [], request.Language);
            Assert.Same(first, PaddleOcrProvider.ReadLineWithFallback(request, pixels, (_,_) => { calls++; return first; }, CancellationToken.None));
            Assert.Equal(1, calls);
        }
    }

    [Fact]
    public void DownloadTextKeepsActualSizeAndDoesNotRoundUpBeforeVerification()
    {
        string progress = UpdateView.DownloadStatus(42 * 1048576, 148 * 1048576);
        Assert.Contains("MiB", progress);
        Assert.Contains("28%", progress);
        Assert.Contains("99%", UpdateView.DownloadStatus(9999,10000));
        Assert.Contains("校验", UpdateView.DownloadStatus(20,20));
    }
}
