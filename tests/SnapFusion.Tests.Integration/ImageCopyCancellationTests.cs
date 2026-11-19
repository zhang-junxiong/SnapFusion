using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class ImageCopyCancellationTests
{
    [Fact]
    public Task AlreadyCancelledCopyNeverCallsTheClipboardWriter() => Sta(async () =>
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); int attempts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageTransfer.CopyAsync(Fixture(), (_, _) => attempts++, cancel.Token));
        Assert.Equal(0, attempts);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task CancellationDuringBusyRetryPreventsAnyLaterWrite(int failedAttempts) => Sta(async () =>
    {
        using var cancel = new CancellationTokenSource(); int attempts = 0, successes = 0;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task copy = ImageTransfer.CopyAsync(Fixture(), (_, _) =>
        {
            attempts++;
            if (attempts <= failedAttempts) { if (attempts == failedAttempts) reached.SetResult(); throw new COMException("Owned clipboard-busy fixture"); }
            successes++;
        }, cancel.Token);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.False(copy.IsCompleted); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
        Assert.Equal(failedAttempts, attempts); Assert.Equal(0, successes);
    });

    [Fact]
    public Task BusyThenSuccessfulCopyKeepsBothRealDataFormatsThroughRetries() => Sta(async () =>
    {
        var image = Fixture(); int attempts = 0;
        await ImageTransfer.CopyAsync(image, (value, persist) =>
        {
            Assert.True(persist); var data = Assert.IsType<DataObject>(value);
            Assert.True(data.GetDataPresent("PNG")); Assert.True(data.GetDataPresent(DataFormats.Bitmap));
            var png = Assert.IsType<MemoryStream>(data.GetData("PNG"));
            Assert.Equal(Pixels(image), Pixels(ImageTransfer.LoadPng(png.ToArray())));
            Assert.Equal(Pixels(image), Pixels(Assert.IsAssignableFrom<BitmapSource>(data.GetData(DataFormats.Bitmap))));
            if (++attempts < 3) throw new COMException("Owned clipboard-busy fixture");
        }, TestContext.Current.CancellationToken);
        Assert.Equal(3, attempts);
    });

    [Fact]
    public Task ExhaustedBusyRetriesPropagateFailure() => Sta(async () =>
    {
        int attempts = 0;
        await Assert.ThrowsAsync<COMException>(() => ImageTransfer.CopyAsync(Fixture(), (_, _) => { attempts++; throw new COMException("Owned busy fixture"); }, TestContext.Current.CancellationToken));
        Assert.Equal(6, attempts);
    });

    [Fact]
    public Task NonClipboardErrorsAreNotRetried() => Sta(async () =>
    {
        int attempts = 0;
        await Assert.ThrowsAsync<IOException>(() => ImageTransfer.CopyAsync(Fixture(), (_, _) => { attempts++; throw new IOException("Owned error fixture"); }, TestContext.Current.CancellationToken));
        Assert.Equal(1, attempts);
    });

    [Fact]
    public Task SuccessfulWriteIsNotReportedAsRolledBackWhenCancellationArrivesInsideWriter() => Sta(async () =>
    {
        using var cancel = new CancellationTokenSource(); int attempts = 0;
        await ImageTransfer.CopyAsync(Fixture(), (_, _) => { attempts++; cancel.Cancel(); }, cancel.Token);
        Assert.Equal(1, attempts); Assert.True(cancel.IsCancellationRequested);
    });

    private static BitmapSource Fixture()
    {
        byte[] pixels = [1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255, 13, 14, 15, 255, 16, 17, 18, 255];
        var image = BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 12); image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource image)
    { byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels; }
    private static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null; var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () => { try { await action(); } catch (Exception error) { failure = error; } finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } }));
            Dispatcher.Run(); if (failure is null) done.SetResult(); else done.SetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
