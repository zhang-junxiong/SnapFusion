using System.IO;
using System.Windows.Controls;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HistoryExportPickerCancellationOrCloseNeverWrites(bool close) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        await service.ReadAsync(repository => repository.Save(ImageTransfer.EncodePng(Fixture(32, 24))));
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        try
        {
            await ReadyDeliveryHistory(window); int writes = 0;
            await window.ExportSelectedAsync(() => { if (close) window.Close(); return close ? "unused.png" : null; },
                (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(0, writes);
            if (close) await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            else Assert.Contains("已取消导出", Field<TextBlock>(window, "status").Text);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task HistoryExportCloseCancelsWriterAndWaitsForCleanupWithoutReplacingExistingFile() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        await service.ReadAsync(repository => repository.Save(ImageTransfer.EncodePng(Fixture(32, 24))));
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string path = Path.Combine(directory.Path, "existing.png"); byte[] previous = [1, 2, 3, 4]; File.WriteAllBytes(path, previous);
        Task? export = null; CancellationToken token = default;
        try
        {
            await ReadyDeliveryHistory(window);
            export = window.ExportSelectedAsync(() => path, async (image, target, cancellation) =>
            { token = cancellation; entered.SetResult(); await release.Task; await ImageTransfer.SaveAsync(image, target, cancellation); });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); window.Close();
            Assert.True(token.IsCancellationRequested); Assert.False(window.CleanupTask.IsCompleted);
            release.SetResult(); await export; await window.CleanupTask;
            Assert.Equal(previous, File.ReadAllBytes(path)); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            Assert.DoesNotContain("已导出", Field<TextBlock>(window, "status").Text);
        }
        finally { release.TrySetResult(); if (export is not null) await export; window.Close(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    public Task HistoryExportLockedDestinationPreservesOldFileAndCanRetry(string extension) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        byte[] source = ImageTransfer.EncodePng(Fixture(32, 24)); var entry = await service.ReadAsync(repository => repository.Save(source));
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        string path = Path.Combine(directory.Path, "existing." + extension); byte[] previous = [1, 2, 3]; File.WriteAllBytes(path, previous);
        try
        {
            await ReadyDeliveryHistory(window); var selected = Field<ListBox>(window, "list").SelectedItem;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.ExportSelectedAsync(() => path);
                Assert.Equal(previous, File.ReadAllBytes(path)); Assert.Contains("文件是否被占用", Field<TextBlock>(window, "status").Text);
                Assert.DoesNotContain("重建索引", Field<TextBlock>(window, "status").Text);
            }
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp")); Assert.Same(selected, Field<ListBox>(window, "list").SelectedItem);
            await window.ExportSelectedAsync(() => path);
            Assert.Equal(32, ImageTransfer.LoadFile(path).PixelWidth); Assert.Contains("已导出", Field<TextBlock>(window, "status").Text);
            Assert.Equal(source, await service.ReadAsync(repository => repository.ReadPng(entry.Id)));
            string diagnostics = File.ReadAllText(Path.Combine(directory.Path, "logs", "diagnostics.jsonl"));
            Assert.Contains("ExportFailed", diagnostics); Assert.DoesNotContain("HistoryReadFailed", diagnostics);
            Assert.DoesNotContain(path, diagnostics); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
        }
        finally { window.Close(); await window.CleanupTask; }
    });
}
