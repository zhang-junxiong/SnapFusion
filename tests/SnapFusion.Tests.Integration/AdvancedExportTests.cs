using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class AdvancedToolsWindowTests
{
    private static async Task<AdvancedToolsWindow> GeneratedQrWindow()
    {
        var window = new AdvancedToolsWindow(null, _ => false, _ => false) { ShowActivated = false };
        try
        {
            window.Show(); await SelectTab(window, 2);
            Named<TextBox>(window, "用于生成二维码的文本").Text = "owned export cancellation fixture";
            await Click(window, "生成二维码");
            Assert.NotNull(Named<Image>(window, "生成的二维码预览").Source);
            return window;
        }
        catch { window.Close(); await window.CleanupTask; throw; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QrSavePickerCancelOrCloseDoesNotWrite(bool close) => OnSta(async () =>
    {
        var window = await GeneratedQrWindow(); int writes = 0;
        try
        {
            await window.SaveGeneratedToAsync(() => { if (close) window.Close(); return close ? "unused.png" : null; },
                (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(0, writes);
            if (close) await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            else
            {
                Assert.Contains("已取消保存", Status(window));
                Assert.NotNull(Named<Image>(window, "生成的二维码预览").Source);
                Assert.True(Button(window, "保存二维码…").IsEnabled);
            }
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QrSaveCancelOrCloseRetainsOldFileAndBusyCommandsCannotReplacePendingTask(bool close) => OnSta(async () =>
    {
        using var directory = new QrExportDirectory(); string path = Path.Combine(directory.Path, "existing.png");
        byte[] original = ImageTransfer.EncodePng(Fixture(24, 16)); await File.WriteAllBytesAsync(path, original);
        var window = await GeneratedQrWindow();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observed = default; Task? pending = null;
        try
        {
            pending = window.SaveGeneratedToAsync(() => path, async (image, file, token) =>
            { observed = token; await release.Task; await ImageTransfer.SaveAsync(image, file, token); });
            Assert.True(window.IsProcessing); Assert.Same(pending, window.PendingOperation);
            // Even a queued click on a now-disabled command must not replace the running save.
            Button(window, "生成二维码").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Same(pending, window.PendingOperation);
            if (close)
            {
                window.Close(); await Idle(); Assert.False(window.CleanupTask.IsCompleted);
            }
            else Button(window, "取消处理").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.True(observed.IsCancellationRequested); Assert.False(pending.IsCompleted);
            release.SetResult(); await pending;
            Assert.Equal(original, await File.ReadAllBytesAsync(path)); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            if (close) await window.CleanupTask;
            else
            {
                Assert.Contains("已取消保存", Status(window));
                Assert.NotNull(Named<Image>(window, "生成的二维码预览").Source);
                await window.SaveGeneratedToAsync(() => path);
                Assert.Equal("二维码图片已保存。", Status(window)); Assert.Equal(512, ImageTransfer.LoadFile(path).PixelWidth);
            }
        }
        finally { release.TrySetResult(); if (pending is not null) await pending; window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task QrSaveLockedTargetRetainsPreviewAndAllowsSuccessfulRetry() => OnSta(async () =>
    {
        using var directory = new QrExportDirectory(); string path = Path.Combine(directory.Path, "private-target.png");
        byte[] original = ImageTransfer.EncodePng(Fixture(24, 16)); await File.WriteAllBytesAsync(path, original);
        var window = await GeneratedQrWindow();
        try
        {
            var preview = Named<Image>(window, "生成的二维码预览").Source;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.SaveGeneratedToAsync(() => path);
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
                Assert.Contains("文件是否被占用", Status(window)); Assert.Contains("可重新保存", Status(window));
                Assert.DoesNotContain(path, Status(window)); Assert.Same(preview, Named<Image>(window, "生成的二维码预览").Source);
                Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp")); Assert.True(Button(window, "保存二维码…").IsEnabled);
            }
            await window.SaveGeneratedToAsync(() => path);
            Assert.Equal("二维码图片已保存。", Status(window)); Assert.Equal(512, ImageTransfer.LoadFile(path).PixelWidth);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private sealed class QrExportDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapFusionQrExportTests", Guid.NewGuid().ToString("N"));
        public QrExportDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
