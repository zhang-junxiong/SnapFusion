using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class ScrollCaptureWindowTests
{
    [Fact]
    public Task NormalWorkbenchExitWaitsForIdleScrollSessionCleanup() => OnSta(async () =>
    {
        var disposeStarted = Signal(); var allowDispose = Signal();
        var fake = new ControlledSession(Frame())
        {
            OnDispose = async () => { disposeStarted.TrySetResult(); await Await(allowDispose.Task); }
        };
        var scroll = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake));
        var workbench = new WorkbenchWindow(false) { ShowActivated = false };
        Task? exit = null;
        try
        {
            workbench.Show(); scroll.Show(); await Click(scroll, "应用设置并开始");
            typeof(WorkbenchWindow).GetField("scrollWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(workbench, scroll);
            exit = workbench.CloseSessionAsync();
            await Await(disposeStarted.Task);
            Assert.False(exit.IsCompleted); Assert.True(workbench.IsVisible); Assert.False(workbench.IsEnabled);
            Assert.False(scroll.IsVisible); Assert.False(fake.Disposed);
            allowDispose.TrySetResult(); await Await(exit);
            Assert.True(fake.Disposed); Assert.False(workbench.IsVisible);
        }
        finally
        {
            allowDispose.TrySetResult();
            if (exit is not null) await Await(exit);
            await workbench.CloseSessionAsync(); await Close(scroll);
        }
    });

    [Fact]
    public Task ClosingDuringReplacementConfirmationDoesNotDeliverOutput() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int deliveries = 0;
        ScrollCaptureWindow? window = null;
        window = new ScrollCaptureWindow(Frame(), _ => deliveries++, Operations(fake), () =>
        {
            window!.Close(); return true;
        });
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "完成回编辑器");
            await Await(window.CleanupTask);
            Assert.Equal(0, deliveries); Assert.Equal(1, fake.FinishCalls);
            Assert.False(window.IsVisible); Assert.True(fake.Disposed);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task CoreCaptureDuringReplacementConfirmationRetainsOutputUntilResumed() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int deliveries = 0, confirmations = 0;
        ScrollCaptureWindow? window = null;
        window = new ScrollCaptureWindow(Frame(), _ => deliveries++, Operations(fake), () =>
        {
            if (++confirmations == 1) window!.SuspendForCoreCapture();
            return true;
        });
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "完成回编辑器");
            Assert.Equal(0, deliveries); Assert.Equal(1, fake.FinishCalls); Assert.False(window.IsVisible);
            window.ResumeAfterCoreCapture();
            await Await(window.PendingOperation); await Await(window.CleanupTask);
            Assert.Equal(1, deliveries); Assert.Equal(1, fake.FinishCalls); Assert.Equal(2, confirmations);
            Assert.True(fake.Disposed);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task DecliningEditorReplacementRetainsFullOutputForRetry() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); bool replace = false; int deliveries = 0;
        var window = new ScrollCaptureWindow(Frame(), _ => deliveries++, Operations(fake), () => replace);
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "完成回编辑器");
            Assert.True(window.IsVisible); Assert.Equal(0, deliveries); Assert.Equal(1, fake.FinishCalls);
            Assert.Contains("完整长图仍保留", Status(window));
            replace = true; await Click(window, "完成回编辑器"); await window.CleanupTask;
            Assert.Equal(1, deliveries); Assert.Equal(1, fake.FinishCalls);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task FixedBandInputRejectsInvalidRowsAndLocksOnlyAfterStarting() => OnSta(async () =>
    {
        var fixture = Frame(); var fake = new ControlledSession(fixture);
        int starts = 0; (bool Detect, int Top, int Bottom) options = default;
        var window = new ScrollCaptureWindow(fixture, _ => { }, new(
            (_, detect, top, bottom, _) => { starts++; options = (detect, top, bottom); return Task.FromResult<IScrollWindowSession>(fake); },
            _ => Task.FromResult(Frame(40)), _ => Task.FromResult(new ScrollStepResult(true))));
        try
        {
            window.Show(); await Idle();
            Descendants<CheckBox>(window).Single(check => Equals(check.Content, "保守检测固定顶部和底部")).IsChecked = false;
            Named<TextBox>(window, "固定顶部像素行数").Text = "90";
            Named<TextBox>(window, "固定底部像素行数").Text = "20";
            await Click(window, "应用设置并开始");
            Assert.Equal(0, starts); Assert.Contains("25 行", Status(window));
            Named<TextBox>(window, "固定顶部像素行数").Text = "10";
            Named<TextBox>(window, "固定底部像素行数").Text = "5";
            await Click(window, "应用设置并开始");
            Assert.Equal((false, 10, 5), options); Assert.Equal(1, starts);
            Assert.False(Named<TextBox>(window, "固定顶部像素行数").IsEnabled);
            await Click(window, "重新取首帧并清空进度");
            Assert.True(fake.Disposed); Assert.True(Named<TextBox>(window, "固定顶部像素行数").IsEnabled);
            Assert.True(Button(window, "应用设置并开始").IsEnabled);
            Assert.Contains("新首帧", Status(window));
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task ChangingPixelsPauseWithoutAppendingAndKeepAcceptedOutputAvailable() => OnSta(async () =>
    {
        var fixture = Frame(); var fake = new ControlledSession(fixture); int captures = 0;
        BitmapSource? result = null;
        ScrollCaptureWindow? window = null;
        window = new(fixture, image => result = image, Operations(fake, _ =>
        {
            Assert.False(window!.IsVisible);
            return Task.FromResult(Frame(++captures));
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始");
            await Click(window, "手动添加当前画面");
            Assert.Equal(8, captures); Assert.Equal(0, fake.AppendCalls);
            Assert.Contains("画面仍在变化", Status(window)); Assert.True(window.IsVisible);
            Assert.True(Button(window, "完成回编辑器").IsEnabled); Assert.Null(result);
            await Click(window, "完成回编辑器"); await window.CleanupTask;
            Assert.Same(fake.Output, result); Assert.True(fake.Disposed);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task AsynchronousRepaintCanSettleBeforeAnAppendIsAccepted() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int captures = 0;
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake,
            _ => Task.FromResult(Frame(++captures == 1 ? 20 : 40))));
        try
        {
            window.Show(); await Click(window, "应用设置并开始");
            await Click(window, "手动添加当前画面");
            Assert.Equal(3, captures); Assert.Equal(1, fake.AppendCalls);
            Assert.Equal(2, fake.Progress.FrameCount);
            Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task CoreCaptureDuringStabilitySamplingDoesNotAppendOrReshowTheWindow() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int captures = 0;
        ScrollCaptureWindow? window = null;
        window = new(Frame(), _ => { }, Operations(fake, _ =>
        {
            if (++captures == 2) window!.SuspendForCoreCapture();
            return Task.FromResult(Frame(captures * 20));
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始");
            await Click(window, "手动添加当前画面");
            Assert.Equal(2, captures); Assert.Equal(0, fake.AppendCalls);
            Assert.False(window.IsVisible); Assert.False(fake.Disposed);
            window.ResumeAfterCoreCapture();
            Assert.True(window.IsVisible); Assert.True(Button(window, "完成回编辑器").IsEnabled);
            Assert.False(window.IsAutomatic);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task StalledStabilityCaptureTimesOutWithoutBreakingTheAcceptedSession() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); CancellationToken samplingToken = default;
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake, async token =>
        {
            samplingToken = token;
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Frame();
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始");
            await Click(window, "手动添加当前画面");
            Assert.True(samplingToken.IsCancellationRequested);
            Assert.Equal(0, fake.AppendCalls); Assert.False(fake.Disposed);
            Assert.Contains("超时", Status(window));
            Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task CancelStopsStabilitySamplingWithoutDeliveringAnyOutput() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); var entered = Signal(); int outputs = 0;
        CancellationToken samplingToken = default;
        var window = new ScrollCaptureWindow(Frame(), _ => outputs++, Operations(fake, async token =>
        {
            samplingToken = token; entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Frame();
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始");
            Raise(window, "手动添加当前画面"); await Await(entered.Task);
            Raise(window, "取消并丢弃"); await Await(window.PendingOperation); await Await(window.CleanupTask);
            Assert.True(samplingToken.IsCancellationRequested);
            Assert.Equal(0, fake.AppendCalls); Assert.Equal(0, outputs); Assert.True(fake.Disposed);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task PauseAndFinishDrainInFlightAppendWithoutCancellingIt() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame());
        var entered = Signal(); var release = Signal(); CancellationToken appendToken = default;
        fake.OnAppend = async token => { appendToken = token; entered.TrySetResult(); await release.Task.WaitAsync(token); };
        int outputs = 0, steps = 0;
        ScrollCaptureWindow? window = null;
        window = new(Frame(), _ => outputs++, Operations(fake, _ =>
        {
            Assert.False(window!.IsVisible); return Task.FromResult(Frame(40));
        }, _ => { steps++; Assert.False(window!.IsVisible); return Task.FromResult(new ScrollStepResult(true)); }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "自动滚动");
            await Await(entered.Task); Assert.True(window.IsProcessing); Assert.True(window.IsVisible);
            Raise(window, "暂停"); Assert.False(window.IsAutomatic); Assert.False(appendToken.IsCancellationRequested);
            Raise(window, "完成回编辑器"); Assert.Equal(0, fake.FinishCalls); Assert.Equal(0, outputs);
            Assert.False(Button(window, "手动添加当前画面").IsEnabled);
            release.TrySetResult(); await Await(window.PendingOperation); await window.CleanupTask;
            Assert.False(fake.AppendWasCancelled); Assert.Equal(1, fake.FinishCalls); Assert.Equal(1, outputs); Assert.Equal(1, steps);
        }
        finally { release.TrySetResult(); await Close(window); }
    });

    [Fact]
    public Task CancelTerminatesPendingWorkAndNeverCallsEditor() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); var entered = Signal(); var release = Signal(); int outputs = 0;
        fake.OnAppend = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var window = new ScrollCaptureWindow(Frame(), _ => outputs++, Operations(fake));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "手动添加当前画面"); await Await(entered.Task);
            Raise(window, "取消并丢弃"); await Await(window.PendingOperation); await Await(window.CleanupTask);
            Assert.True(fake.AppendWasCancelled); Assert.True(fake.Disposed); Assert.Equal(0, outputs); Assert.False(window.IsVisible);
        }
        finally { release.TrySetResult(); await Close(window); }
    });

    [Fact]
    public Task CoreCaptureSuspensionPreventsInFlightCaptureFromReshowingWindow() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); var entered = Signal(); var release = Signal(); int captures = 0;
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake, async token =>
        {
            captures++; entered.TrySetResult(); await release.Task.WaitAsync(token); return Frame(40);
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "自动滚动"); await Await(entered.Task);
            window.SuspendForCoreCapture(); Assert.False(window.IsVisible);
            release.TrySetResult(); await Await(window.PendingOperation); await Idle();
            Assert.False(window.IsVisible); Assert.False(window.IsAutomatic); Assert.Equal(1, captures); Assert.Equal(0, fake.AppendCalls);
            Assert.False(fake.Disposed);
            window.ResumeAfterCoreCapture(); Assert.True(window.IsVisible); Assert.False(window.IsAutomatic);
        }
        finally { release.TrySetResult(); await Close(window); }
    });

    [Fact]
    public Task CoreCaptureSuspensionLetsCurrentAppendFinishButDoesNotResumeAutomaticMode() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); var entered = Signal(); var release = Signal();
        fake.OnAppend = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "自动滚动"); await Await(entered.Task);
            window.SuspendForCoreCapture(); release.TrySetResult(); await Await(window.PendingOperation);
            Assert.False(window.IsVisible); Assert.False(fake.AppendWasCancelled); Assert.Equal(2, fake.Progress.FrameCount);
            window.ResumeAfterCoreCapture(); Assert.True(window.IsVisible); Assert.False(window.IsAutomatic);
            Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { release.TrySetResult(); await Close(window); }
    });

    [Fact]
    public Task RapidCoreCaptureResumeDoesNotShowControlsInsideAnUnfinishedCapture() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); var entered = Signal(); var release = Signal();
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake, async token =>
        {
            entered.TrySetResult(); await release.Task.WaitAsync(token); return Frame(40);
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "手动添加当前画面"); await Await(entered.Task);
            window.SuspendForCoreCapture(); window.ResumeAfterCoreCapture();
            Assert.False(window.IsVisible);
            release.TrySetResult(); await Await(window.PendingOperation);
            Assert.True(window.IsVisible); Assert.Equal(0, fake.AppendCalls); Assert.False(window.IsAutomatic);
        }
        finally { release.TrySetResult(); await Close(window); }
    });

    [Fact]
    public Task RejectedOverlapStopsAutomaticModeWithoutReplacingAcceptedPreview() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()) { RejectAppend = true }; int steps = 0;
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake, step: _ =>
        {
            steps++; return Task.FromResult(new ScrollStepResult(true));
        }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "自动滚动");
            Assert.Equal(1, steps); Assert.Equal(1, fake.AppendCalls); Assert.False(window.IsAutomatic);
            Assert.Equal(1, fake.Progress.FrameCount); Assert.Contains("未强制拼接", Status(window));
            Assert.Contains("可能到底或未响应", Status(window));
            Assert.Same(fake.Output, Named<Image>(window, "已接受的长截图预览").Source);
            Assert.True(Button(window, "手动添加当前画面").IsEnabled); Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task FailedTargetResetPreservesTheExistingSessionAndTypedFeedback() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame());
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake,
            _ => throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetCovered)));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "重新取首帧并清空进度");
            Assert.False(fake.Disposed); Assert.Contains("遮挡", Status(window));
            Assert.False(Button(window, "应用设置并开始").IsEnabled); Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task AutomaticMessageFailureOffersManualFallbackWithoutTakingFrames() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int captures = 0;
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake,
            _ => { captures++; return Task.FromResult(Frame()); },
            _ => Task.FromResult(new ScrollStepResult(false, ScrollCaptureErrorCode.AutomaticUnavailable, "无法发送滚轮消息。"))));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "自动滚动");
            Assert.Equal(0, captures); Assert.Equal(0, fake.AppendCalls); Assert.False(window.IsAutomatic);
            Assert.Contains("手动滚动", Status(window)); Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task FailedEditorCallbackCanRetryTheFinishedImageWithoutFinishingWorkerTwice() => OnSta(async () =>
    {
        var fake = new ControlledSession(Frame()); int callbacks = 0;
        var window = new ScrollCaptureWindow(Frame(), _ =>
        {
            if (++callbacks == 1) throw new InvalidOperationException();
        }, Operations(fake));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); await Click(window, "完成回编辑器");
            Assert.True(window.IsVisible); Assert.Equal(1, fake.FinishCalls);
            Assert.False(Button(window, "手动添加当前画面").IsEnabled);
            await Click(window, "完成回编辑器"); await window.CleanupTask;
            Assert.Equal(2, callbacks); Assert.Equal(1, fake.FinishCalls); Assert.True(fake.Disposed);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task RealWorkerButtonsAppendAndFinishExactSyntheticPixels() => OnSta(async () =>
    {
        var first = Frame(); BitmapSource? output = null;
        var window = new ScrollCaptureWindow(first, image => output = image, new(
            async (frame, detect, top, bottom, token) => new RealSession(await ScrollWorkerSession.StartAsync(frame, detect, top, bottom, token)),
            _ => Task.FromResult(Frame(40)), _ => Task.FromResult(new ScrollStepResult(true))));
        try
        {
            window.Show(); await Idle(); Descendants<CheckBox>(window).Single(check => Equals(check.Content, "保守检测固定顶部和底部")).IsChecked = false;
            await Click(window, "应用设置并开始"); await Click(window, "手动添加当前画面");
            Assert.Contains("64 × 140", Named<TextBlock>(window, "拼接尺寸与进度").Text);
            await Click(window, "完成回编辑器"); await Await(window.CleanupTask);
            Assert.NotNull(output); Assert.Equal(64, output.PixelWidth); Assert.Equal(140, output.PixelHeight);
            byte[] actual = new byte[64 * 140 * 4]; output.CopyPixels(actual, 64 * 4, 0);
            Assert.Equal(Frame(0, 140).Bgra32, actual); Assert.True(output.IsFrozen);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task HorizontalFrozenColumnsUndoAndRecaptureProduceExactWideImage() => OnSta(async () =>
    {
        static CaptureFrame Viewport(int start, int width = 100)
        {
            const int height = 57, left = 7, right = 5;
            var bytes = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int column = x < left ? x - left : x >= width - right ? 500 + x - (width - right) : start + x - left;
                uint color = unchecked((uint)(column * 1103515245L + y * 2654435761L));
                int i = (y * width + x) * 4;
                bytes[i] = (byte)color; bytes[i + 1] = (byte)(color >> 8); bytes[i + 2] = (byte)(color >> 16); bytes[i + 3] = 255;
            }
            return new(new(0, 0), width, height, width * 4, bytes);
        }

        int offset = 40; BitmapSource? output = null;
        var window = new ScrollCaptureWindow(Viewport(0), image => output = image, new(
            async (frame, detect, top, bottom, token) => new RealSession(await ScrollWorkerSession.StartAsync(frame, detect, top, bottom, token)),
            _ => Task.FromResult(Viewport(offset)), _ => throw new InvalidOperationException("No scroll should be sent.")));
        try
        {
            window.Show(); await Idle();
            Descendants<CheckBox>(window).Single(c => Equals(c.Content, "横向长截图（向右滚动，支持冻结列）")).IsChecked = true;
            Descendants<CheckBox>(window).Single(c => Equals(c.Content, "保守检测固定左列和右列")).IsChecked = false;
            Named<TextBox>(window, "固定左侧像素列数").Text = "7";
            Named<TextBox>(window, "固定右侧像素列数").Text = "5";
            await Click(window, "应用设置并开始"); await Click(window, "手动添加当前画面");
            await Click(window, "撤回最后一段");
            Assert.Contains("67–95 列", Named<TextBlock>(window, "恢复拼接指引").Text);
            var strip = Assert.IsAssignableFrom<BitmapSource>(Named<Image>(window, "上次成功位置的图像对照").Source);
            byte[] expectedStrip = new byte[29 * strip.PixelHeight * 4], actualStrip = new byte[expectedStrip.Length];
            var initial = Viewport(0);
            for (int row = 0; row < initial.Height; row++)
                Buffer.BlockCopy(initial.Bgra32, row * initial.Stride + 66 * 4, expectedStrip, row * 29 * 4, 29 * 4);
            strip.CopyPixels(actualStrip, 29 * 4, 0); Assert.Equal(expectedStrip, actualStrip);
            offset = 24;
            await Click(window, "手动添加当前画面"); await Click(window, "完成回编辑器");
            Assert.NotNull(output); Assert.Equal((124, 57), (output.PixelWidth, output.PixelHeight));
            var expected = Viewport(0, 124);
            var actual = new byte[expected.Bgra32.Length];
            output.CopyPixels(actual, expected.Stride, 0);
            Assert.Equal(expected.Bgra32, actual);
        }
        finally { await Close(window); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RejectedSeamShowsAcceptedPixelsAndSavesBeforeRetryOnBothAxes(bool horizontal) => OnSta(async () =>
    {
        CaptureFrame Viewport(int offset)
        {
            var frame = Frame(offset);
            if (!horizontal) return frame;
            var pixels = new byte[frame.Bgra32.Length];
            for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
                Buffer.BlockCopy(frame.Bgra32, y * frame.Stride + x * 4, pixels, (x * frame.Height + y) * 4, 4);
            return new(new(0, 0), frame.Height, frame.Width, frame.Height * 4, pixels);
        }

        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"SnapFusion-scroll-{Guid.NewGuid():N}.png");
        int offset = 40;
        BitmapSource? finished = null;
        var window = new ScrollCaptureWindow(Viewport(0), image => finished = image, new(
            async (frame, detect, top, bottom, token) => new RealSession(await ScrollWorkerSession.StartAsync(frame, detect, top, bottom, token)),
            _ => Task.FromResult(Viewport(offset)), _ => Task.FromResult(new ScrollStepResult(true)))
        { ChooseSavePath = _ => path });
        try
        {
            window.Show(); await Idle();
            if (horizontal) Descendants<CheckBox>(window).Single(c => c.Content.ToString()!.StartsWith("横向长截图")).IsChecked = true;
            Descendants<CheckBox>(window).Single(c => c.Content.ToString()!.StartsWith("保守检测")).IsChecked = false;
            await Click(window, "应用设置并开始");
            await Click(window, "手动添加当前画面");
            offset = 220;
            await Click(window, "手动添加当前画面");
            string unit = horizontal ? "列" : "行";
            var hint = Named<TextBlock>(window, "恢复拼接指引");
            Assert.Contains("第 2 帧", hint.Text);
            Assert.Contains($"108–140 {unit}", hint.Text);
            Assert.Contains(horizontal ? "左半部" : "上半部", hint.Text);
            var actualStrip = Assert.IsAssignableFrom<BitmapSource>(Named<Image>(window, "上次成功位置的图像对照").Source);
            Assert.Equal(horizontal ? (33, 64) : (64, 33), (actualStrip.PixelWidth, actualStrip.PixelHeight));
            var sample = Frame(107, 33);
            byte[] stripPixels = new byte[sample.Bgra32.Length];
            actualStrip.CopyPixels(stripPixels, actualStrip.PixelWidth * 4, 0);
            for (int row = 0; row < sample.Height; row++)
            for (int column = 0; column < sample.Width; column++)
            {
                int source = (row * sample.Width + column) * 4;
                int dest = horizontal ? (column * sample.Height + row) * 4 : source;
                Assert.True(sample.Bgra32.AsSpan(source, 4).SequenceEqual(stripPixels.AsSpan(dest, 4)));
            }
            await Click(window, "保存已接部分…");
            using (var saved = System.IO.File.OpenRead(path))
            {
                var image = new PngBitmapDecoder(saved, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var screen = ScrollAxis.ToScreen(image, horizontal);
                var bgra = new FormatConvertedBitmap(screen, PixelFormats.Bgra32, null, 0);
                byte[] pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
                bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
                Assert.Equal(Frame(0, 140).Bgra32, pixels);
            }
            Assert.Null(finished);
            offset = 60;
            await Click(window, "手动添加当前画面");
            Assert.Contains("重叠已恢复", Status(window)); Assert.Contains($"匹配 80 {unit}", Status(window));
            Assert.Contains($"新增 20 {unit}", Status(window));
            Assert.False(hint.IsVisible);
            await Click(window, "完成回编辑器");
            Assert.NotNull(finished); Assert.Equal(horizontal ? (160, 64) : (64, 160), (finished.PixelWidth, finished.PixelHeight));
        }
        finally
        {
            await Close(window);
            System.IO.File.Delete(path);
        }
    });

    [Fact]
    public Task FollowingUserScrollNeverSendsWheelAndSkipsStableDuplicates() => OnSta(async () =>
    {
        int captures = 0, steps = 0;
        var enoughSamples = Signal(); var fake = new ControlledSession(Frame());
        var window = new ScrollCaptureWindow(Frame(), _ => { }, Operations(fake, _ =>
        {
            captures++;
            if (captures >= 8) enoughSamples.TrySetResult();
            return Task.FromResult(captures <= 2 ? Frame() : Frame(40));
        }, _ => { steps++; return Task.FromResult(new ScrollStepResult(true)); }));
        try
        {
            window.Show(); await Click(window, "应用设置并开始"); Raise(window, "跟随我的滚动");
            await Task.WhenAny(enoughSamples.Task, window.PendingOperation, Task.Delay(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken));
            Assert.True(enoughSamples.Task.IsCompleted, $"captures={captures}; appends={fake.AppendCalls}; {Status(window)}");
            Raise(window, "暂停"); await Await(window.PendingOperation);
            Assert.Equal(0, steps); Assert.Equal(1, fake.AppendCalls);
            Assert.True(Button(window, "完成回编辑器").IsEnabled);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task ManualVerticalButtonsTrackBothDirectionsAndHighlightCurrentViewport() => OnSta(async () =>
    {
        int start = 40;
        BitmapSource? result = null;
        var window = new ScrollCaptureWindow(Frame(start), image => result = image, new(
            async (frame, detect, top, bottom, token) => new RealSession(await ScrollWorkerSession.StartAsync(frame, detect, top, bottom, token)),
            _ => Task.FromResult(Frame(start)), _ => throw new InvalidOperationException("Manual capture must not inject a wheel event.")));
        try
        {
            window.Show(); await Idle();
            await Click(window, "应用设置并开始");
            start = 0;
            await Click(window, "手动添加当前画面");
            var label = Named<TextBlock>(window,"拼接尺寸与进度");
            Assert.Contains("向上新增 40 行",label.Text);
            var mark = Named<Border>(window,"长图当前取景范围");
            Assert.Equal(Visibility.Visible,mark.Visibility);
            double old = Canvas.GetTop(mark);
            start = 30;
            await Click(window,"手动添加当前画面");
            Assert.Contains("已截区域",label.Text);
            Assert.True(Canvas.GetTop(mark) > old);
            start = 80;
            await Click(window,"手动添加当前画面");
            Assert.Contains("64 × 180",label.Text);
            await Click(window,"撤回最后一段");
            Assert.Contains("64 × 140",label.Text);
            start = 75;
            await Click(window,"手动添加当前画面");
            await Click(window,"完成回编辑器"); await Await(window.CleanupTask);
            Assert.NotNull(result); Assert.Equal(175,result.PixelHeight);
            byte[] actual = new byte[64 * 175 * 4]; result.CopyPixels(actual, 64 * 4, 0);
            Assert.Equal(Frame(0,175).Bgra32, actual);
        }
        finally { await Close(window); }
    });

    private sealed class RealSession(ScrollWorkerSession inner) : IScrollWindowSession
    {
        public ScrollProgress Progress => inner.Progress;
        public Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken) => inner.AppendAsync(frame, cancellationToken);
        public Task<ScrollProgress> TrackViewportAsync(CaptureFrame frame, CancellationToken token) =>
            inner.AppendViewportAsync(frame,true,token);
        public Task<BitmapSource> FinishAsync(CancellationToken cancellationToken) => inner.FinishAsync(cancellationToken);
        public Task<ScrollProgress> UndoLastAppendAsync(CancellationToken token) => inner.UndoLastAppendAsync(token);
        public Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken) => inner.SnapshotAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class ControlledSession : IScrollWindowSession
    {
        public ControlledSession(CaptureFrame frame)
        {
            Output = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra32, frame.Stride);
            Output.Freeze(); Progress = new(true, true, frame.Width, frame.Height, 1, 0, 0, 0, "首帧", Output);
        }
        public ScrollProgress Progress { get; private set; }
        public BitmapSource Output { get; }
        public Func<CancellationToken, Task>? OnAppend { get; set; }
        public Func<Task>? OnDispose { get; set; }
        public int AppendCalls { get; private set; }
        public int FinishCalls { get; private set; }
        public bool AppendWasCancelled { get; private set; }
        public bool RejectAppend { get; set; }
        public bool Disposed { get; private set; }
        public async Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken)
        {
            AppendCalls++;
            try { if (OnAppend is not null) await OnAppend(cancellationToken); }
            catch (OperationCanceledException) { AppendWasCancelled = true; throw; }
            return Progress = RejectAppend
                ? Progress with { Accepted = false, AddedRows = 0, Message = "可能到底或未响应。" }
                : Progress with { Accepted = true, FrameCount = Progress.FrameCount + 1, Height = Progress.Height + 40, AddedRows = 40, Message = "已追加。" };
        }
        public Task<BitmapSource> FinishAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); FinishCalls++; return Task.FromResult(Output);
        }
        public Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(Output);
        }
        public async ValueTask DisposeAsync()
        {
            if (OnDispose is not null) await OnDispose();
            Disposed = true;
        }
    }

    private static ScrollWindowOperations Operations(ControlledSession session,
        Func<CancellationToken, Task<CaptureFrame>>? capture = null,
        Func<CancellationToken, Task<ScrollStepResult>>? step = null) => new(
        (_, _, _, _, _) => Task.FromResult<IScrollWindowSession>(session),
        capture ?? (_ => Task.FromResult(Frame(40))), step ?? (_ => Task.FromResult(new ScrollStepResult(true))));

    private static CaptureFrame Frame(int startRow = 0, int height = 100)
    {
        const int width = 64; byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4; uint value = (uint)((y + startRow) * 1103515245L + x * 2654435761L);
            pixels[i] = (byte)value; pixels[i + 1] = (byte)(value >> 8); pixels[i + 2] = (byte)(value >> 16); pixels[i + 3] = 255;
        }
        return new CaptureFrame(new PixelPoint(0, 0), width, height, width * 4, pixels);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Await(Task task) => task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    private static string Status(ScrollCaptureWindow window) => Named<TextBlock>(window, "长截图状态").Text;
    private static Button Button(Window window, string label) => Descendants<Button>(window).Single(button => Equals(button.Content, label));
    private static T Named<T>(Window window, string name) where T : DependencyObject => Descendants<T>(window).Single(item => AutomationProperties.GetName(item) == name);
    private static void Raise(ScrollCaptureWindow window, string label)
    {
        var button = Button(window, label); Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }
    private static async Task Click(ScrollCaptureWindow window, string label) { Raise(window, label); await Await(window.PendingOperation); }
    private static async Task Close(ScrollCaptureWindow window) { window.Close(); await Await(window.CleanupTask); }
    private static async Task Idle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static async Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint old = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception error) { completion.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(old);
        }) { IsBackground = true, Name = "SnapFusion scroll capture UI test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
