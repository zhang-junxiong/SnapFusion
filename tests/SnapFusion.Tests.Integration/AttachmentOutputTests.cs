using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class BugAttachmentTests
{
    [Fact]
    public Task AttachmentPickerNestedMessagesCannotFinishCleanupBeforePickerReturns() => OnSta(async () =>
    {
        var window = new BugAttachmentWindow(Image()) { ShowActivated = false }; bool? premature = null; int writes = 0;
        try
        {
            window.Show();
            await window.SaveToAsync(() =>
            {
                window.Close(); NestedOutputPump.Drain(); premature = window.CleanupTask.IsCompleted;
                return "unused.zip";
            }, (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(false, premature); Assert.Equal(0, writes); await window.CleanupTask;
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task AttachmentPickerRejectsReentrantExportWithoutReplacingRegisteredTask() => OnSta(async () =>
    {
        var window = new BugAttachmentWindow(Image()) { ShowActivated = false }; bool? sameTask = null; int nested = 0;
        try
        {
            window.Show();
            await window.SaveToAsync(() =>
            {
                Task pending = window.PendingOperation;
                _ = window.SaveToAsync(() => { nested++; return null; });
                sameTask = ReferenceEquals(pending, window.PendingOperation) && !pending.IsCompleted;
                return null;
            });
            Assert.Equal(0, nested); Assert.Equal(true, sameTask);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    private static string Feedback(BugAttachmentWindow window) => ((TextBlock)typeof(BugAttachmentWindow)
        .GetField("status", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Text;
    private static Button AttachmentButton(BugAttachmentWindow window, string label) => Descendants(window).OfType<Button>().Single(button => Equals(button.Content, label));

    [Fact]
    public Task AttachmentPickerCancellationKeepsReviewedContents() => OnSta(async () =>
    {
        var window = new BugAttachmentWindow(Image()) { ShowActivated = false }; int writes = 0;
        try
        {
            window.Show(); Descendants(window).OfType<TextBox>().Single().Text = "reviewed note";
            await window.SaveToAsync(() => null, (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(0, writes); Assert.Contains("已取消导出", Feedback(window)); Assert.Equal("reviewed note", window.CurrentPlan.Notes);
            Assert.Null(window.CurrentPlan.Environment); Assert.True(AttachmentButton(window, "导出上述附件…").IsEnabled);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task AttachmentPickerFailureRestoresControlsAndAllowsRetry() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var window = new BugAttachmentWindow(Image()) { ShowActivated = false };
        try
        {
            window.Show();
            await window.SaveToAsync(() => throw new IOException("owned picker failure"));
            Assert.Contains("可重试", Feedback(window)); Assert.True(AttachmentButton(window, "导出上述附件…").IsEnabled);
            string path = Path.Combine(directory.Path, "retry.zip"); await window.SaveToAsync(() => path);
            using var zip = ZipFile.OpenRead(path); Assert.Equal(3, zip.Entries.Count);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task AttachmentLockedTargetKeepsOldArchiveAndReviewedDataThenRetries() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "private.zip"); byte[] before = [1, 2, 3];
        File.WriteAllBytes(path, before); var window = new BugAttachmentWindow(Image()) { ShowActivated = false };
        try
        {
            window.Show(); Descendants(window).OfType<TextBox>().Single().Text = "reviewed note";
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.SaveToAsync(() => path);
                Assert.Equal(before, File.ReadAllBytes(path)); Assert.Contains("文件占用", Feedback(window)); Assert.DoesNotContain(path, Feedback(window));
                Assert.Equal("reviewed note", window.CurrentPlan.Notes); Assert.Null(window.CurrentPlan.Environment); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            }
            await window.SaveToAsync(() => path); Assert.Equal("附件已保存到所选位置。", Feedback(window));
            using var zip = ZipFile.OpenRead(path); Assert.Equal(3, zip.Entries.Count); Assert.Null(zip.GetEntry("environment.json"));
            using var reader = new StreamReader(zip.GetEntry("notes.txt")!.Open()); Assert.Equal("reviewed note", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AttachmentCancelOrCloseDrainsWriterAndPreservesOldArchive(bool close) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "issue.zip"); byte[] before = [4, 5, 6]; File.WriteAllBytes(path, before);
        var window = new BugAttachmentWindow(Image()) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? output = null; CancellationToken observed = default;
        try
        {
            window.Show();
            output = window.SaveToAsync(() => path, async (plan, file, token) => { observed = token; await release.Task; await BugAttachmentExport.SaveAsync(plan, file, token); });
            Assert.False(Descendants(window).OfType<TextBox>().Single().IsEnabled); Assert.Same(output, window.PendingOperation);
            if (close) { window.Close(); NestedOutputPump.Drain(); Assert.False(window.CleanupTask.IsCompleted); }
            else AttachmentButton(window, "取消导出").RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Assert.True(observed.IsCancellationRequested); release.SetResult(); await output;
            Assert.Equal(before, File.ReadAllBytes(path)); Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
            if (close) await window.CleanupTask;
            else
            {
                Assert.Contains("已取消导出", Feedback(window)); Assert.True(Descendants(window).OfType<TextBox>().Single().IsEnabled);
                await window.SaveToAsync(() => path); using var zip = ZipFile.OpenRead(path); Assert.Equal(3, zip.Entries.Count);
            }
        }
        finally { release.TrySetResult(); if (output is not null) await output; window.Close(); await window.CleanupTask; }
    });
}

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task AttachmentNestedPickerKeepsMainWindowUntilPickerReturns() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false }; Task? exit = null;
        bool? retained = null; int writes = 0;
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            await (Task)typeof(WorkbenchWindow).GetMethod("OpenAttachmentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            var attachment = ExitField<BugAttachmentWindow>(window, "attachmentWindow");
            await attachment.SaveToAsync(() =>
            {
                exit = window.CloseSessionAsync(); NestedOutputPump.PumpFor(TimeSpan.FromMilliseconds(200));
                retained = !exit.IsCompleted && window.IsVisible; return Path.Combine(directory, "unused.zip");
            }, (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(true, retained); Assert.Equal(0, writes); Assert.NotNull(exit); await exit; Assert.False(window.IsVisible);
        }
        finally { if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task AttachmentExportCleanupCannotDelayRecordingCloseDuringExit() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? output = null, exit = null; CancellationToken observed = default;
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            await (Task)typeof(WorkbenchWindow).GetMethod("OpenAttachmentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            var attachment = ExitField<BugAttachmentWindow>(window, "attachmentWindow");
            output = attachment.SaveToAsync(() => Path.Combine(directory, "issue.zip"), async (plan, path, token) =>
            { observed = token; await release.Task; await BugAttachmentExport.SaveAsync(plan, path, token); });
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [null]);
            var recording = ExitField<RecordingWindow>(window, "recordingWindow");
            exit = window.CloseSessionAsync();
            await WaitForExitUiAsync(() => !recording.IsVisible);
            Assert.False(recording.IsVisible); Assert.True(recording.CleanupTask.IsCompletedSuccessfully);
            Assert.True(observed.IsCancellationRequested); Assert.False(exit.IsCompleted);
            release.SetResult(); await output; await exit;
            Assert.False(File.Exists(Path.Combine(directory, "issue.zip")));
        }
        finally { release.TrySetResult(); if (output is not null) await output; if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });
}
