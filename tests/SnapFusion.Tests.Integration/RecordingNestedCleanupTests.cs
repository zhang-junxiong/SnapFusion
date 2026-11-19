using System.IO;
using System.Reflection;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task RecordingSavePickerKeepsCleanupPendingUntilItReturns() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        string root = Path.Combine(directory.Path, "jobs"), destination = Path.Combine(directory.Path, "saved.gif");
        Guid id = Guid.NewGuid();
        string job = Path.Combine(root, id.ToString("N")); Directory.CreateDirectory(job);
        string source = Path.Combine(job, "recording.gif"); File.WriteAllBytes(source, [1, 2, 3]);
        var window = new RecordingWindow(root);
        SetNestedRecordingStatus(window, new(true, RecordingState.Completed, JobId: id, OutputFile: "recording.gif"));
        bool? cleanupInsidePicker = null;
        try
        {
            await window.SaveExportToAsync(() =>
            {
                window.Close(); NestedOutputPump.Drain();
                cleanupInsidePicker = window.CleanupTask.IsCompleted;
                return destination;
            });
            Assert.Equal(false, cleanupInsidePicker);
            await window.CleanupTask;
            Assert.False(File.Exists(destination));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(source));
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task RecordingDeleteConfirmationAfterExitPreservesJobAndDoesNotReconnectWorker() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id; string job;
        using (var writer = RecordingJournal.Start(root, 2, 2)) { id = writer.Id; job = writer.JobDirectory; }
        byte[] manifest = File.ReadAllBytes(Path.Combine(job, "manifest.json"));
        var window = new RecordingWindow(root);
        SetNestedRecordingStatus(window, new(true, RecordingState.Recorded, JobId: id));
        bool? cleanupInsideConfirmation = null;
        try
        {
            await window.DiscardSelectedAsync(() =>
            {
                window.Close(); NestedOutputPump.Drain();
                cleanupInsideConfirmation = window.CleanupTask.IsCompleted;
                return true;
            });
            Assert.Equal(false, cleanupInsideConfirmation);
            await window.CleanupTask;
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(job, "manifest.json")));
            Assert.Null(typeof(RecordingWindow).GetField("client", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
            Assert.Equal(RecordingState.Recorded, window.CurrentStatus.State);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task RecordingExplicitDeleteStillWorksAfterCanceledConfirmation() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id; string job;
        using (var writer = RecordingJournal.Start(root, 2, 2)) { id = writer.Id; job = writer.JobDirectory; }
        var window = new RecordingWindow(root);
        SetNestedRecordingStatus(window, new(true, RecordingState.Recorded, JobId: id));
        try
        {
            await window.DiscardSelectedAsync(() => false);
            Assert.True(Directory.Exists(job));
            await window.DiscardSelectedAsync(() => true);
            Assert.True(window.CurrentStatus.Success, window.CurrentStatus.ErrorCode);
            Assert.False(Directory.Exists(job));
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private static void SetNestedRecordingStatus(RecordingWindow window, RecordingStatus status) =>
        typeof(RecordingWindow).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, status);
}
