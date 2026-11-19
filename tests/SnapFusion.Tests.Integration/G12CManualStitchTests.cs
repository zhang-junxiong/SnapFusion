using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>G12C: manual stitching of captured frames. Raw frames stay unmodified; seam offsets are explicit,
/// reversible (undo/redo/reset) and only Finish produces an image. Decision recorded in tasks/Handoff-G12-P2.md.</summary>
[Collection("desktop-fixtures")]
public sealed class G12CManualStitchTests
{
    private const int Width = 40, Height = 30;

    [Fact]
    public Task DefaultOffsetsConcatenateFramesVertically() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        await session.AppendAsync(Fixture(3), CancellationToken.None);
        var image = await session.FinishAsync(CancellationToken.None);
        byte[] pixels = new byte[Width * Height * 3 * 4];
        image.CopyPixels(pixels, Width * 4, 0);
        Assert.Equal(3 * Height, image.PixelHeight);
        Assert.Equal((byte)(1 * 40 + 1), pixels[0]);
        Assert.Equal((byte)(2 * 40 + 1), pixels[Height * Width * 4]);
        Assert.Equal((byte)(3 * 40 + 1), pixels[2 * Height * Width * 4]);
    });

    [Fact]
    public Task SeamOffsetsTrimOverlapRows() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        await session.AppendAsync(Fixture(3), CancellationToken.None);
        await session.SetSeamAsync(0, 10, CancellationToken.None);
        await session.SetSeamAsync(1, 20, CancellationToken.None);
        var image = await session.FinishAsync(CancellationToken.None);
        Assert.Equal(Height + (Height - 10) + (Height - 20), image.PixelHeight);
        byte[] pixels = new byte[Width * image.PixelHeight * 4];
        image.CopyPixels(pixels, Width * 4, 0);
        Assert.Equal((byte)(2 * 40 + 10 + 1), pixels[Height * Width * 4]);                      // frame2 row10 lands right after frame1
        Assert.Equal((byte)(3 * 40 + 20 + 1), pixels[(Height + (Height - 10)) * Width * 4]);     // frame3 row20 lands after frame2's trimmed rows
        Assert.Equal(pixels, Pixels(session.Progress.Preview));
    });

    [Fact]
    public Task UndoRedoAndResetRestoreOffsets() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        await session.AppendAsync(Fixture(3), CancellationToken.None);
        int HeightOf(Task<BitmapSource> finished) => finished.GetAwaiter().GetResult().PixelHeight;
        Assert.Equal(3 * Height, HeightOf(session.FinishAsync(CancellationToken.None)));
        await session.SetSeamAsync(0, 10, CancellationToken.None);
        await session.SetSeamAsync(1, 20, CancellationToken.None);
        Assert.Equal(Height + 20 + 10, HeightOf(session.FinishAsync(CancellationToken.None)));
        await session.UndoSeamAsync(CancellationToken.None);
        Assert.Equal(Height + 20 + Height, HeightOf(session.FinishAsync(CancellationToken.None)));
        await session.UndoSeamAsync(CancellationToken.None);
        Assert.Equal(3 * Height, HeightOf(session.FinishAsync(CancellationToken.None)));
        await session.RedoSeamAsync(CancellationToken.None);
        Assert.Equal(Height + 20 + Height, HeightOf(session.FinishAsync(CancellationToken.None)));
        await session.ResetSeamsAsync(CancellationToken.None);
        Assert.Equal(3 * Height, HeightOf(session.FinishAsync(CancellationToken.None)));
    });

    [Fact]
    public Task SourceFramesAreNeverMutated() => OnSta(async () =>
    {
        byte[] first = RowPixels(1), second = RowPixels(2);
        await using var session = await ManualStitchSession.CreateAsync(new CaptureFrame(new PixelPoint(0, 0), Width, Height, Width * 4, first));
        var appended = new CaptureFrame(new PixelPoint(0, 0), Width, Height, Width * 4, second);
        await session.AppendAsync(appended, CancellationToken.None);
        // Mutate the caller's buffers after the session took its copies.
        Array.Fill(first, (byte)0xEE); Array.Fill(second, (byte)0xEE);
        var image = await session.FinishAsync(CancellationToken.None);
        byte[] pixels = new byte[Width * Height * 2 * 4];
        image.CopyPixels(pixels, Width * 4, 0);
        Assert.Equal((byte)(1 * 40 + 1), pixels[0]);
        Assert.Equal((byte)(2 * 40 + 1), pixels[Height * Width * 4]);
    });

    [Fact]
    public Task InvalidSeamsAndSizesAreRejected() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetSeamAsync(0, Height, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetSeamAsync(0, -1, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetSeamAsync(2, 0, CancellationToken.None));
        var wide = new CaptureFrame(new PixelPoint(0, 0), Width + 1, Height, (Width + 1) * 4, new byte[(Width + 1) * Height * 4]);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.AppendAsync(wide, CancellationToken.None));
        Assert.Equal(2, session.Progress.FrameCount);
    });

    [Fact]
    public Task AppendRespectsFrameLimitAndReportsProgress() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        Assert.Equal(1, session.Progress.FrameCount);
        Assert.True(session.Progress.CanContinue);
        var progress = await session.AppendAsync(Fixture(2), CancellationToken.None);
        Assert.True(progress.Accepted); Assert.Equal(2, progress.FrameCount); Assert.Equal(Height, progress.AddedRows);
        Assert.Equal(2 * Height, progress.Height);
        for (int i = 2; i < ManualStitchSession.MaximumFrames; i++)
            await session.AppendAsync(Fixture(2), CancellationToken.None);
        Assert.False(session.Progress.CanContinue);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.AppendAsync(Fixture(3), CancellationToken.None));
        Assert.Equal(ManualStitchSession.MaximumFrames, session.Progress.FrameCount);
        Assert.Equal(Height * ManualStitchSession.MaximumFrames, (await session.FinishAsync(CancellationToken.None)).PixelHeight);
    });

    [Fact]
    public Task RawFrameBudgetAppliesEvenWhenAlmostAllRowsOverlap() => OnSta(async () =>
    {
        long frameBytes = Width * Height * 4;
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1), maximumRawFrameBytes: frameBytes * 2);
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        await session.SetSeamAsync(0, Height - 1);
        var before = session.Progress;
        Assert.Equal(Height + 1, before.Height);
        Assert.Equal(frameBytes * 2, session.RawFrameBytes);
        Assert.False(before.CanContinue);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.AppendAsync(Fixture(3), CancellationToken.None));
        Assert.Same(before, session.Progress);
        Assert.Equal(frameBytes * 2, session.RawFrameBytes);
        Assert.Equal(Height + 1, (await session.FinishAsync(CancellationToken.None)).PixelHeight);
    });

    [Fact]
    public Task OversizedSeamAndResetLeavePixelsOffsetsAndHistoryUnchanged() => OnSta(async () =>
    {
        var frame = SizedFrame(1, 6000);
        await using var session = await ManualStitchSession.CreateAsync(frame);
        await session.AppendAsync(frame, CancellationToken.None);
        await session.SetSeamAsync(0, 5999);
        await session.AppendAsync(frame, CancellationToken.None);
        await session.SetSeamAsync(1, 1);
        var before = session.Progress;
        byte[] expected = Pixels(await session.FinishAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => session.SetSeamAsync(0, 0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => session.ResetSeamsAsync(TestContext.Current.CancellationToken));
        Assert.Same(before, session.Progress);
        Assert.Equal(new[] { 5999, 1 }, session.Offsets);
        Assert.Equal(expected, Pixels(await session.FinishAsync(CancellationToken.None)));
        await session.UndoSeamAsync();
        Assert.Equal(new[] { 5999, 0 }, session.Offsets); // Failed changes add no undo entries.
    });

    [Fact]
    public Task UndoLimitRetainsTheMostRecentHundredChanges() => OnSta(async () =>
    {
        var frame = SizedFrame(1, 200);
        await using var session = await ManualStitchSession.CreateAsync(frame);
        await session.AppendAsync(frame, CancellationToken.None);
        for (int value = 1; value <= 105; value++) await session.SetSeamAsync(0, value);
        await session.UndoSeamAsync(); Assert.Equal(104, session.Offsets[0]);
        for (int i = 1; i < 100; i++) await session.UndoSeamAsync();
        Assert.Equal(5, session.Offsets[0]);
        await session.UndoSeamAsync(); Assert.Equal(5, session.Offsets[0]);
        for (int i = 0; i < 100; i++) await session.RedoSeamAsync();
        Assert.Equal(105, session.Offsets[0]);
    });

    [Fact]
    public Task CancelledQueuedChangeLeavesTheSessionUsableAndDispatcherResponsive() => OnSta(async () =>
    {
        await using var session = await ManualStitchSession.CreateAsync(Fixture(1));
        await session.AppendAsync(Fixture(2), CancellationToken.None);
        var gate = (SemaphoreSlim)typeof(ManualStitchSession).GetField("operation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        await gate.WaitAsync();
        var before = session.Progress;
        using var cancellation = new CancellationTokenSource();
        try
        {
            Task<ScrollProgress> pending = session.SetSeamAsync(0, 10, cancellation.Token);
            bool dispatched = false;
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => dispatched = true, DispatcherPriority.Input);
            Assert.True(dispatched); Assert.False(pending.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Same(before, session.Progress); Assert.Equal(0, session.Offsets[0]);
        }
        finally { gate.Release(); }
        await session.SetSeamAsync(0, 10);
        Assert.Equal(2 * Height - 10, (await session.FinishAsync(CancellationToken.None)).PixelHeight);
    });

    [Fact]
    public Task PaddedSourceRowsAreCopiedWithoutPaddingPixels() => OnSta(async () =>
    {
        byte[] source = [1, 2, 3, 255, 222, 222, 222, 222, 4, 5, 6, 255, 222, 222, 222, 222];
        var frame = new CaptureFrame(new PixelPoint(0, 0), 1, 2, 8, source);
        await using var session = await ManualStitchSession.CreateAsync(frame);
        await session.AppendAsync(frame, CancellationToken.None);
        Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 1, 2, 3, 255, 4, 5, 6, 255 },
            Pixels(await session.FinishAsync(CancellationToken.None)));
    });

    [Fact]
    public Task ManualSessionWindowFlowFromStartToFinish() => OnSta(async () =>
    {
        // Fake operations: capture returns the current physical frame twice (stability check); start/step are unused in manual mode.
        CaptureFrame current = Fixture(1);
        var operations = new ScrollWindowOperations(
            Start: (frame, detect, top, bottom, token) => throw new InvalidOperationException("Manual mode must not start a worker session."),
            Capture: token => Task.FromResult(current),
            Step: token => throw new InvalidOperationException("Manual mode must not scroll."));
        BitmapSource? delivered = null; int deliveredCount = 0;
        var window = new ScrollCaptureWindow(Fixture(1), image => { delivered = image; deliveredCount++; }, operations);
        window.Show();
        Check(window, "手工拼接：逐帧记录，接缝行数自行调整").IsChecked = true;
        Button start = FindButton(window, "应用设置并开始");
        Button appendButton = FindButton(window, "手动添加当前画面");
        await ClickAsync(start, window);
        Assert.Equal(1, (window.GetType().GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) as ManualStitchSession)!.Progress.FrameCount);
        current = Fixture(2); await ClickAsync(appendButton, window);
        var sliders = Descendants<Slider>(window).Where(slider => slider.Maximum > 0).ToArray();
        Assert.Single(sliders);
        sliders[0].Value = 10;
        await window.PendingOperation;
        await ClickAsync(FindButton(window, "撤销接缝调整"), window);
        Assert.Equal(0, sliders[0].Value);
        await ClickAsync(FindButton(window, "重做接缝调整"), window);
        Assert.Equal(10, sliders[0].Value);
        await ClickAsync(FindButton(window, "重置全部接缝"), window);
        Assert.Equal(0, sliders[0].Value);
        sliders[0].Value = 10; await window.PendingOperation;
        // Two frames, seam overlap 10: height = Height + (Height - 10).
        await ClickAsync(FindButton(window, "完成回编辑器"), window);
        await window.PendingOperation;
        Assert.Equal(1, deliveredCount);
        Assert.NotNull(delivered);
        Assert.Equal(Height + Height - 10, delivered!.PixelHeight);
        window.Close(); await window.CleanupTask;
    });

    [Fact]
    public Task WindowRejectsOversizedEditsAndAppendButStillDeliversTheLastValidImage() => OnSta(async () =>
    {
        var frame = SizedFrame(1, 6000);
        var operations = new ScrollWindowOperations(
            (_, _, _, _, _) => throw new InvalidOperationException(),
            _ => Task.FromResult(frame), _ => throw new InvalidOperationException());
        BitmapSource? delivered = null;
        var window = new ScrollCaptureWindow(frame, image => delivered = image, operations);
        try
        {
            window.Show(); Check(window, "手工拼接：逐帧记录，接缝行数自行调整").IsChecked = true;
            await ClickAsync(FindButton(window, "应用设置并开始"), window);
            await ClickAsync(FindButton(window, "手动添加当前画面"), window);
            Descendants<Slider>(window).Single().Value = 5999; await window.PendingOperation;
            await ClickAsync(FindButton(window, "手动添加当前画面"), window);
            var slider = Descendants<Slider>(window).First();
            slider.Value = 0; await window.PendingOperation;
            Assert.Equal(5999, slider.Value);
            await ClickAsync(FindButton(window, "重置全部接缝"), window);
            Assert.Equal(5999, slider.Value);
            await ClickAsync(FindButton(window, "手动添加当前画面"), window);
            Assert.True(FindButton(window, "完成回编辑器").IsEnabled);
            await ClickAsync(FindButton(window, "完成回编辑器"), window);
            await window.CleanupTask;
            Assert.NotNull(delivered); Assert.Equal(12001, delivered.PixelHeight);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private static async Task ClickAsync(Button button, ScrollCaptureWindow window)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.PendingOperation;
        await Task.Yield();
    }

    private static CheckBox Check(DependencyObject root, string content) =>
        Descendants<CheckBox>(root).Single(check => Equals(check.Content, content));

    private static Button FindButton(DependencyObject root, string content) =>
        Descendants<Button>(root).Single(button => Equals(button.Content, content));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T value) yield return value;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static CaptureFrame Fixture(byte marker) => new(new PixelPoint(0, 0), Width, Height, Width * 4, RowPixels(marker));

    private static CaptureFrame SizedFrame(int width, int height) => new(new PixelPoint(0, 0), width, height, width * 4, new byte[width * height * 4]);

    private static byte[] Pixels(BitmapSource image)
    {
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }

    private static byte[] RowPixels(byte marker)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            byte value = (byte)(marker * 40 + y + 1);
            for (int x = 0; x < Width; x++)
            {
                int index = (y * Width + x) * 4;
                pixels[index] = value; pixels[index + 3] = 255;
            }
        }
        return pixels;
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion isolated manual stitch test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
