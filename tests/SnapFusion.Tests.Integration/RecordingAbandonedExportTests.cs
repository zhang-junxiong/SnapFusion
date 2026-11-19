using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using SnapFusion.App.Services;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [InlineData(RecordingFormat.Gif)]
    [InlineData(RecordingFormat.Mp4)]
    public async Task KilledEncoderReconnectRemovesOnlyUncommittedExport(RecordingFormat format)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, 128, 72, 10);
            byte[] pixels = new byte[128 * 72 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            { pixels[i] = (byte)(i / 4); pixels[i + 1] = (byte)(i / 512); pixels[i + 2] = 180; pixels[i + 3] = 255; }
            byte[] png = WicPngCodec.EncodeBgra(128, 72, pixels);
            for (int i = 0; i < 40; i++) journal.AppendPng(png, i * 1_000_000L);
            journal.Stop(40_000_000); return journal.Id;
        }, token);
        string job = Path.Combine(root, id.ToString("N"));
        await using var client = await RecordingWorkerClient.ConnectAsync(root, token);
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: format), token)).Success);
        var completed = await Until(client, x => x.State == RecordingState.Completed);
        Assert.Equal(40, completed.EncodedFrames); Assert.True(new FileInfo(Path.Combine(job, completed.OutputFile!)).Length > 0);
        var originals = Directory.GetFiles(job, "*", SearchOption.AllDirectories)
            .ToDictionary(file => file, file => SHA256.HashData(File.ReadAllBytes(file)));
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: format), token)).Success);
        await Until(client, x => x.EncodedFrames >= 2);
        var paused = await client.SendAsync(new(RecordingOperation.Pause), token);
        Assert.Equal(RecordingState.EncodingPaused, paused.State);
        string temporary = Assert.Single(Directory.GetFiles(job, "*.encoding.tmp"));
        Assert.True(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: token)).Active);
        Assert.True(File.Exists(temporary));
        using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
        process.Kill(entireProcessTree: true); await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(3), token);
        Assert.True(File.Exists(temporary)); long abandonedBytes = new FileInfo(temporary).Length;
        await client.DisposeAsync();
        await using var replacement = await RecordingWorkerClient.ConnectAsync(root, token);
        var refreshed = await replacement.SendAsync(new(RecordingOperation.List), token);
        Assert.True(refreshed.Success); Assert.False(Assert.Single(refreshed.Jobs!, x => x.Id == id).Active);
        Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
        await RecordingWorkerTests.WaitForLeaseReleaseAsync(root, id);
        Assert.Equal(40, RecordingJournal.Recover(root, id, cancellationToken: token).Frames.Count);
        foreach (var (file, hash) in originals) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(file)));
        Assert.True(await WorkerClient.Gate.WaitAsync(0, token)); WorkerClient.Gate.Release();
        TestContext.Current.TestOutputHelper!.WriteLine($"abandonedExport format={format};killedPid={process.Id};oldExportPreserved=True;confirmedFrames=40;removedBytes={abandonedBytes};remainingTemporaryFiles=0");
    }
}
