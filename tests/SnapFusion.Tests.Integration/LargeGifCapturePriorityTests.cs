using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Controls;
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
    public Task CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding() => OnSta(async () =>
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "recordings");
        new AppSettingsStore(Path.Combine(directory.Path, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false
        });
        Guid id = await Task.Run(() => CreateLargeGifJob(root, 4096, 4096, token), token);
        string job = Path.Combine(root, id.ToString("N"));
        var originals = Directory.GetFiles(job, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        var fixture = Fixture(); fixture.Topmost = true; fixture.Show();
        var workbench = new WorkbenchWindow(false, directory.Path) { Left = 700, Top = 100, ShowActivated = false };
        try
        {
            workbench.Show(); await workbench.PersistenceReady;
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workbench, [null]);
            var controls = PriorityField<RecordingWindow>(workbench, "recordingWindow"); controls.Left = 700; controls.Top = 100;
            await controls.PendingOperation; PriorityField<DispatcherTimer>(controls, "timer").Stop();
            PriorityField<ListBox>(controls, "jobs").SelectedIndex = 0;
            await Click(controls, "导出 GIF");
            var client = PriorityField<RecordingWorkerClient>(controls, "client");
            var before = await Until(client, s => s.EncodedFrames >= 1);
            Assert.Equal(RecordingState.Encoding, before.State);
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            var elapsed = Stopwatch.StartNew();
            await workbench.CaptureAsync(false, new PixelRect(60, 60, 320, 200)).WaitAsync(TimeSpan.FromSeconds(3), token);
            elapsed.Stop();
            TestContext.Current.TestOutputHelper!.WriteLine($"maximumGifCapture elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1};beforeFrame={before.EncodedFrames};state={controls.CurrentStatus.State};error={controls.CurrentStatus.ErrorCode};pid={process.Id}");
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2)); Assert.NotNull(workbench.Editor);
            Assert.True(workbench.IsVisible); Assert.True(controls.IsVisible); Assert.Equal(id, controls.CurrentStatus.JobId);
            if (controls.CurrentStatus.State == RecordingState.Failed)
            {
                Assert.Equal("WORKER_INTERRUPTED", controls.CurrentStatus.ErrorCode);
                await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(3), token);
                await Click(controls, "刷新列表");
                var replacement = PriorityField<RecordingWorkerClient>(controls, "client");
                Assert.NotSame(client, replacement); Assert.False(replacement.IsInterrupted);
                Assert.Contains(controls.CurrentStatus.Jobs!, x => x.Id == id && !x.Active && x.FrameCount == 3);
            }
            else
            {
                Assert.Equal(RecordingState.EncodingPaused, controls.CurrentStatus.State);
                await Click(controls, "取消编码");
                Assert.Equal(RecordingState.Recorded, controls.CurrentStatus.State);
            }
            await RecordingWorkerTests.WaitForLeaseReleaseAsync(root, id);
            Assert.Equal(3, RecordingJournal.Recover(root, id, cancellationToken: token).Frames.Count);
            foreach (var (file, hash) in originals) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(file)));
            Assert.True(await WorkerClient.Gate.WaitAsync(0, token)); WorkerClient.Gate.Release();
            var leftovers = Directory.GetFiles(job, "*.encoding.tmp");
            TestContext.Current.TestOutputHelper!.WriteLine($"maximumGifCapture confirmedFrames=3;remainingTemporaryFiles={leftovers.Length};remainingTemporaryBytes={leftovers.Sum(path => new FileInfo(path).Length)}");
            Assert.Empty(leftovers);
        }
        catch (Exception error) { RecordingLeaseDiagnostics.Log(directory.Path, "large-capture-primary", error); throw; }
        finally { await workbench.CloseSessionAsync(); fixture.Close(); }
    });
}
