using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class ComparisonTests
{
    private static async Task<ComparisonWindow> ReadyExportWindow(string directory)
    {
        var window = new ComparisonWindow { ShowActivated = false };
        try
        {
            window.Show(); byte[] first = Pixels(12, 8), second = (byte[])first.Clone(); second[0] = 255;
            string a = Path.Combine(directory, "a.png"), b = Path.Combine(directory, "b.png");
            ImageTransfer.Save(Bitmap(first, 12, 8), a); ImageTransfer.Save(Bitmap(second, 12, 8), b);
            await window.SetImageAsync(true, ImageTransfer.LoadFile(a), a);
            await window.SetImageAsync(false, ImageTransfer.LoadFile(b), b); await window.PendingOperation;
            Assert.NotNull(window.CurrentMetrics); return window;
        }
        catch { window.Close(); await window.CleanupTask; throw; }
    }
    private static string ExportStatus(ComparisonWindow window) => Named<TextBlock>(window, "对比状态").Text;
    private static Button ExportButton(ComparisonWindow window, string label) => Descendants(window).OfType<Button>().Single(button => Equals(button.Content, label));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DifferenceSavePickerCancelOrCloseNeverWrites(bool close) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var window = await ReadyExportWindow(directory.Path); int writes = 0;
        try
        {
            await window.SaveDifferenceToAsync(() => { if (close) window.Close(); return close ? "unused.png" : null; },
                (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(0, writes);
            if (close) await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            else
            {
                Assert.Contains("已取消导出", ExportStatus(window));
                Assert.NotNull(Named<Image>(window, "实际图片对比预览").Source);
                Assert.True(ExportButton(window, "保存差异 PNG…").IsEnabled);
            }
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DifferenceSaveCancelOrClosePreservesTargetAndReleasesSourceGuards(bool close) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var window = await ReadyExportWindow(directory.Path);
        string path = Path.Combine(directory.Path, "existing.png"), a = Path.Combine(directory.Path, "a.png"), b = Path.Combine(directory.Path, "b.png");
        byte[] original = File.ReadAllBytes(a), originalB = File.ReadAllBytes(b); File.WriteAllBytes(path, original);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observed = default; Task? pending = null;
        try
        {
            var preview = Named<Image>(window, "实际图片对比预览").Source;
            pending = window.SaveDifferenceToAsync(() => path, async (image, file, token) =>
            { observed = token; entered.SetResult(); await release.Task; await ImageTransfer.SaveAsync(image, file, token); });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(pending, window.PendingCommand);
            ExportButton(window, "重新计算").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(pending, window.PendingCommand);
            Assert.True(ExportButton(window, "取消导出").IsEnabled);
            Assert.Throws<IOException>(() => { using var handle = File.Open(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
            if (close)
            {
                window.Close(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(window.CleanupTask.IsCompleted);
            }
            else ExportButton(window, "取消导出").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(observed.IsCancellationRequested); Assert.False(pending.IsCompleted);
            release.SetResult(); await pending;
            Assert.Equal(original, File.ReadAllBytes(path)); Assert.Equal(original, File.ReadAllBytes(a)); Assert.Equal(originalB, File.ReadAllBytes(b));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            using (var writableA = File.Open(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var writableB = File.Open(b, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            if (close) await window.CleanupTask;
            else
            {
                Assert.Contains("已取消导出", ExportStatus(window)); Assert.Same(preview, Named<Image>(window, "实际图片对比预览").Source);
                await window.SaveDifferenceToAsync(() => path);
                Assert.Equal("差异 PNG 已保存，原图没有改写。", ExportStatus(window));
                Assert.Equal(12, ImageTransfer.LoadFile(path).PixelWidth); Assert.NotEqual(original, File.ReadAllBytes(path));
            }
        }
        finally { release.TrySetResult(); if (pending is not null) await pending; window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task DifferenceSaveLockedTargetRetainsComparisonAndRetries() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var window = await ReadyExportWindow(directory.Path);
        string path = Path.Combine(directory.Path, "existing.png"); byte[] original = File.ReadAllBytes(Path.Combine(directory.Path, "a.png")); File.WriteAllBytes(path, original);
        try
        {
            var preview = Named<Image>(window, "实际图片对比预览").Source;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.SaveDifferenceToAsync(() => path);
                Assert.Equal(original, File.ReadAllBytes(path)); Assert.Contains("文件占用", ExportStatus(window));
                Assert.Contains("可重试", ExportStatus(window)); Assert.DoesNotContain(path, ExportStatus(window));
                Assert.Same(preview, Named<Image>(window, "实际图片对比预览").Source);
                Assert.True(ExportButton(window, "保存差异 PNG…").IsEnabled); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            }
            await window.SaveDifferenceToAsync(() => path);
            Assert.Equal("差异 PNG 已保存，原图没有改写。", ExportStatus(window)); Assert.Equal(12, ImageTransfer.LoadFile(path).PixelWidth);
        }
        finally { window.Close(); await window.CleanupTask; }
    });
}
