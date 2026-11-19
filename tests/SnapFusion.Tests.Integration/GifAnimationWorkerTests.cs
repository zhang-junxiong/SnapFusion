using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task LongerHdGifStreamsWithoutAccumulatingFramesAndDecodesInOrder() => OnSta(async () =>
    {
        const int width = 1280, height = 720, count = GifAnimationFixture.FrameCount;
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, width, height, 15);
            for (int frame = 0; frame < count; frame++)
                journal.AppendPng(WicPngCodec.EncodeBgra(width, height, GifAnimationFixture.Pixels(frame, width, height)), GifAnimationFixture.Time(frame));
            journal.Stop(GifAnimationFixture.Time(count)); return journal.Id;
        });
        string job = Path.Combine(root, id.ToString("N"));
        var original = Directory.GetFiles(job, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        await using var client = await RecordingWorkerClient.ConnectAsync(root);
        using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
        var elapsed = Stopwatch.StartNew();
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Gif))).Success);
        RecordingStatus state; long firstPrivate = 0, laterPrivate = 0; var samples = new List<object>();
        do
        {
            state = await client.SendAsync(new(RecordingOperation.Status));
            Assert.True(state.Success, state.ErrorCode); Assert.NotEqual(RecordingState.Failed, state.State);
            Assert.Equal(process.Id, client.ActiveProcessId); process.Refresh();
            long memory = process.PrivateMemorySize64;
            if (state.EncodedFrames >= 20 && firstPrivate == 0) firstPrivate = memory;
            if (state.EncodedFrames >= 100) laterPrivate = Math.Max(laterPrivate, memory);
            samples.Add(new { state.EncodedFrames, elapsedMs = elapsed.Elapsed.TotalMilliseconds, privateBytes = memory, workingSet = process.WorkingSet64 });
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(45), "120-frame default-size GIF exceeded the test's 45-second export budget.");
            if (state.State != RecordingState.Completed) await Task.Delay(40, TestContext.Current.CancellationToken);
        } while (state.State != RecordingState.Completed);
        elapsed.Stop(); process.Refresh();
        TestContext.Current.TestOutputHelper!.WriteLine($"longerHdGif frames={state.EncodedFrames};encodeMs={elapsed.Elapsed.TotalMilliseconds:F1};peakWorkingSet={process.PeakWorkingSet64};firstPrivate={firstPrivate};laterPrivate={laterPrivate};growth={laterPrivate - firstPrivate}");
        Assert.Equal(count, state.EncodedFrames); Assert.InRange(process.PeakWorkingSet64, 1, 768L * 1024 * 1024);
        Assert.InRange(laterPrivate, 1, 768L * 1024 * 1024); Assert.True(firstPrivate > 0);
        Assert.True(laterPrivate - firstPrivate < 128L * 1024 * 1024, "Private-memory growth must not retain the 120 full decoded frames.");
        string path = Path.Combine(job, state.OutputFile!);
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_ANIMATION_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(evidence))
        {
            Directory.CreateDirectory(evidence); File.Copy(path, Path.Combine(evidence, "hd-animation.gif"), false);
            File.WriteAllText(Path.Combine(evidence, "hd-animation-metrics.json"), JsonSerializer.Serialize(samples));
        }
        using var stream = File.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        Assert.Equal(count, decoder.Frames.Count); var composer = new GifFrameComposer(width, height); long delay = 0;
        using var playback = new GifSystemPlayback(path, width, height, count);
        for (int frame = 0; frame < count; frame++)
        {
            byte[] pixels = composer.Append(decoder.Frames[frame]);
            Assert.Equal(frame, GifAnimationFixture.Index(pixels, width, height));
            playback.AssertFrame(frame, pixels, width, height);
            delay += (ushort)((BitmapMetadata)decoder.Frames[frame].Metadata).GetQuery("/grctlext/Delay");
        }
        Assert.Equal(800, delay); Assert.Equal(count, RecordingJournal.Recover(root, id).Frames.Count);
        foreach (var (file, hash) in original) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
    });
}
