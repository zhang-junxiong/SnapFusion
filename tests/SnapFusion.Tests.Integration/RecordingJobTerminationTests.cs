using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SnapFusion.App.Services;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task CoreCaptureTimeoutTerminatesOnlyItsOwnedJobAndPreservesConfirmedFrames() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        string root = Path.Combine(directory.Path, "timed-out");
        var fixture = Fixture(); fixture.Show();
        try
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            await using var client = await RecordingWorkerClient.ConnectAsync(root);
            await using var independent = await RecordingWorkerClient.ConnectAsync(Path.Combine(directory.Path, "independent"));
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            using var otherProcess = Process.GetProcessById(independent.ActiveProcessId!.Value);
            var job = PriorityField<WorkerClient.WorkerJob>(client, "job");
            Assert.True(RecordingIsProcessInJob(process.Handle, job, out bool ownsRecorder)); Assert.True(ownsRecorder);
            Assert.True(RecordingIsProcessInJob(otherProcess.Handle, job, out bool ownsOther)); Assert.False(ownsOther);

            Assert.True((await client.SendAsync(new(RecordingOperation.Start, Target(fixture), new(10, 1280, false)))).Success);
            var before = await Until(client, status => status.FrameCount >= 4);
            var exchange = PriorityField<SemaphoreSlim>(client, "exchange");
            await exchange.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                var elapsed = Stopwatch.StartNew();
                await client.PauseForCoreCaptureAsync(TimeSpan.FromMilliseconds(80));
                TestContext.Current.TestOutputHelper!.WriteLine($"Owned recording job pause-timeout completion: {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                Assert.True(client.IsInterrupted); Assert.Equal(RecordingState.Failed, client.Status.State);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                await Assert.ThrowsAsync<IOException>(() => client.SendAsync(new(RecordingOperation.Status), TestContext.Current.CancellationToken));
            }
            finally { exchange.Release(); }

            Assert.True(await WorkerClient.Gate.WaitAsync(0, TestContext.Current.CancellationToken)); WorkerClient.Gate.Release();
            await WaitForLeaseReleaseAsync(root, before.JobId!.Value);
            var recovered = RecordingJournal.Recover(root, before.JobId.Value);
            Assert.True(recovered.Frames.Count >= before.FrameCount); Assert.False(recovered.Stopped);
            Assert.False(otherProcess.HasExited);
            Assert.Equal(RecordingState.Ready, (await independent.SendAsync(new(RecordingOperation.Status))).State);
        }
        finally { fixture.Close(); }
    });

    [DllImport("kernel32.dll", EntryPoint = "IsProcessInJob", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RecordingIsProcessInJob(nint process, WorkerClient.WorkerJob job,
        [MarshalAs(UnmanagedType.Bool)] out bool result);
}
