using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task AdaptiveHdGifCompletesWithinExistingWorkerBudget() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, 1920, 1080, 10);
            byte[] pixels = new byte[1920 * 1080 * 4];
            for (int y = 0; y < 1080; y++) for (int x = 0; x < 1920; x++)
            { int p = (y * 1920 + x) * 4; pixels[p] = (byte)(x + y); pixels[p + 1] = (byte)(x / 4 + y / 3); pixels[p + 2] = (byte)(x / 7 + y); pixels[p + 3] = 255; }
            byte[] png = WicPngCodec.EncodeBgra(1920, 1080, pixels);
            for (int frame = 0; frame < 3; frame++) journal.AppendPng(png, frame * 1_000_000L);
            journal.Stop(3_000_000); return journal.Id;
        });
        await using var client = await RecordingWorkerClient.ConnectAsync(root);
        using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
        var elapsed = Stopwatch.StartNew();
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Gif))).Success);
        var completed = await Until(client, state => state.State == RecordingState.Completed);
        elapsed.Stop(); process.Refresh();
        Assert.Equal(3, completed.EncodedFrames);
        Assert.Equal(process.Id, client.ActiveProcessId);
        Assert.InRange(process.PeakWorkingSet64, 1, 768L * 1024 * 1024);
        Assert.InRange(process.PrivateMemorySize64, 1, 768L * 1024 * 1024);
        using var stream = File.OpenRead(Path.Combine(root, id.ToString("N"), completed.OutputFile!));
        var decoded = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(3, decoded.Frames.Count); Assert.Equal(1920, decoded.Frames[0].PixelWidth); Assert.Equal(1080, decoded.Frames[0].PixelHeight);
        Assert.Equal(3, RecordingJournal.Recover(root, id).Frames.Count);
        TestContext.Current.TestOutputHelper!.WriteLine($"adaptiveHdGif elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1};peakWorkingSet={process.PeakWorkingSet64};privateBytes={process.PrivateMemorySize64};frames=3");
    });
}
