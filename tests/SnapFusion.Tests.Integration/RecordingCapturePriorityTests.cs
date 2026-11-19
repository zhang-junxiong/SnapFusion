using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(10, 1280, false)));
            var before = await Until(client, x => x.FrameCount >= 2);
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            var gate = PriorityField<SemaphoreSlim>(client, "exchange");
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                var queued = client.SendAsync(new(RecordingOperation.Status));
                var elapsed = Stopwatch.StartNew(); await client.PauseForCoreCaptureAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1), "Core capture must not inherit the 15-second command timeout.");
                Assert.Equal(RecordingState.Failed, client.Status.State);
                Assert.False(client.Status.Success); Assert.Equal("WORKER_INTERRUPTED", client.Status.ErrorCode);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
                Assert.Equal(before.JobId, client.Status.JobId); Assert.True(client.Status.FrameCount >= before.FrameCount);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            }
            finally
            {
                gate.Release();
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            }
            await WaitForLeaseReleaseAsync(root, before.JobId!.Value);
            var recovered = RecordingJournal.Recover(root, before.JobId!.Value);
            Assert.True(recovered.Frames.Count >= before.FrameCount);
            Assert.True(await WorkerClient.Gate.WaitAsync(0, TestContext.Current.CancellationToken)); WorkerClient.Gate.Release();
        }
        catch (Exception error) { RecordingLeaseDiagnostics.Log(directory.Path, "primary-failure", error); throw; }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task KilledWorkerReleasesItsJournalLeaseBeforeRecovery() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(10, 1280, false)));
            var before = await Until(client, x => x.FrameCount >= 1);
            Guid job = before.JobId!.Value;
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            process.Kill();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5));
            string lease = Path.Combine(root, job.ToString("N"), ".lease");
            var clock = Stopwatch.StartNew(); int attempts = 0; string? last = null; bool opened = false;
            while (clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                try
                {
                    using var stream = new FileStream(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    opened = true; break;
                }
                catch (IOException error) { last = error.Message; attempts++; await Task.Delay(10, TestContext.Current.CancellationToken); }
            }
            TestContext.Current.TestOutputHelper!.WriteLine(
                $"leaseOpened={opened};attempts={attempts};waitMs={clock.Elapsed.TotalMilliseconds:0.###};last={last}");
            Assert.True(opened, $"The killed worker's exclusive lease was still held after {clock.Elapsed.TotalMilliseconds:0.###}ms; attempts={attempts}; {last}");
            var recovered = RecordingJournal.Recover(root, job);
            Assert.True(recovered.Frames.Count >= before.FrameCount);
        }
        finally { fixture.Close(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task WorkbenchCaptureCompletesWhileActiveRecordingPausesOrItsQueueTimesOut(bool blocked, bool killed) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        new AppSettingsStore(Path.Combine(directory.Path, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false
        });
        var fixture = Fixture(); fixture.Topmost = true; fixture.Show();
        var workbench = new WorkbenchWindow(false, directory.Path) { Left = 700, Top = 100, ShowActivated = false };
        SemaphoreSlim? gate = null; bool held = false;
        try
        {
            workbench.Show(); await workbench.PersistenceReady;
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workbench, [Target(fixture)]);
            var controls = PriorityField<RecordingWindow>(workbench, "recordingWindow"); controls.Left = 700; controls.Top = 100;
            await controls.PendingOperation; PriorityField<DispatcherTimer>(controls, "timer").Stop();
            await Click(controls, "开始录制");
            var client = PriorityField<RecordingWorkerClient>(controls, "client");
            var before = await Until(client, x => x.FrameCount >= 2);
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            if (killed) { process.Kill(); await process.WaitForExitAsync(TestContext.Current.CancellationToken); }
            // Hold the real client's exchange queue; the worker continues capturing only our own HWND.
            if (blocked) { gate = PriorityField<SemaphoreSlim>(client, "exchange"); await gate.WaitAsync(TestContext.Current.CancellationToken); held = true; }
            var elapsed = Stopwatch.StartNew();
            await workbench.CaptureAsync(false, new PixelRect(60, 60, 320, 200)).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2));
            Assert.NotNull(workbench.Editor); Assert.True(workbench.IsVisible); Assert.True(controls.IsVisible);
            Assert.Equal(blocked || killed ? RecordingState.Failed : RecordingState.Paused, controls.CurrentStatus.State);
            Assert.Equal(before.JobId, controls.CurrentStatus.JobId);
            Assert.True(controls.CorePauseRequestedQpc >= workbench.CapturePreparationStartedQpc);
            Assert.True(controls.CoreControlsHiddenQpc >= controls.CorePauseRequestedQpc);
            Assert.True(workbench.CaptureWindowsHiddenQpc >= controls.CoreControlsHiddenQpc);
            Assert.True(workbench.CaptureDesktopReadyQpc >= workbench.CaptureWindowsHiddenQpc);
            Assert.True(workbench.CaptureBarriersCompletedQpc >= controls.CorePauseCompletedQpc);
            Assert.True(workbench.CaptureBarriersCompletedQpc >= workbench.CaptureDesktopReadyQpc);
            if (held) { gate!.Release(); held = false; }
            if (blocked || killed)
            {
                // A new client must recover actual committed frames after the interrupted process exits.
                await Click(controls, "刷新列表");
                Assert.True(process.HasExited);
                await WaitForLeaseReleaseAsync(Path.Combine(directory.Path, "recordings"), before.JobId!.Value);
                var recovered = RecordingJournal.Recover(Path.Combine(directory.Path, "recordings"), before.JobId!.Value);
                Assert.True(recovered.Frames.Count >= before.FrameCount);
                var replacement = PriorityField<RecordingWorkerClient>(controls, "client");
                Assert.NotSame(client, replacement); Assert.False(replacement.IsInterrupted);
                Assert.Contains(controls.CurrentStatus.Jobs!, x => x.Id == before.JobId && !x.Active);
                await Click(controls, "开始录制");
                var restarted = await Until(replacement, x => x.FrameCount >= 2);
                Assert.NotEqual(before.JobId, restarted.JobId);
                await Click(controls, "停止录制"); Assert.Equal(RecordingState.Recorded, controls.CurrentStatus.State);
            }
            else
            {
                int count = controls.CurrentStatus.FrameCount;
                await Task.Delay(200, TestContext.Current.CancellationToken);
                Assert.Equal(count, (await client.SendAsync(new(RecordingOperation.Status))).FrameCount);
            }
        }
        finally
        {
            if (held) gate!.Release();
            await workbench.CloseSessionAsync(); fixture.Close();
        }
    });

    private static T PriorityField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    /// <summary>
    /// WaitForExit can return before Windows releases the worker's exclusive .lease handle.
    /// Recovery is valid only after the process handle is actually gone; a still-active recording never passes.
    /// </summary>
    internal static async Task WaitForLeaseReleaseAsync(string root, Guid id)
    {
        string lease = Path.Combine(root, id.ToString("N"), ".lease");
        var clock = Stopwatch.StartNew(); string? last = null;
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            try
            {
                using var stream = new FileStream(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException error) { last = error.Message; await Task.Delay(10, TestContext.Current.CancellationToken); }
        }
        throw new IOException($"The worker lease remained exclusively held for {clock.Elapsed.TotalMilliseconds:0.###}ms after process exit: {last}");
    }
}
