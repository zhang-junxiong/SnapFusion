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
    [Theory]
    [InlineData(3840, 2160, 3)]
    [InlineData(4096, 4096, 6)]
    public async Task LargeHighEntropyGifCompletesWithinWorkerLimit(int width, int height, int frameCount)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() => CreateLargeGifJob(root, width, height, token, frameCount), token);
        string job = Path.Combine(root, id.ToString("N"));
        var originals = Directory.GetFiles(job, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        await using var client = await RecordingWorkerClient.ConnectAsync(root, token);
        using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
        using var sampling = new CancellationTokenSource(); var samples = new List<LargeGifMemory>();
        var elapsed = Stopwatch.StartNew(); Task trace = SampleLargeGifMemory(process, samples, elapsed, sampling.Token);
        RecordingStatus? completed = null;
        try
        {
            Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Gif), token)).Success);
            do
            {
                completed = await client.SendAsync(new(RecordingOperation.Status), token);
                Assert.True(completed.Success, completed.ErrorCode); Assert.NotEqual(RecordingState.Failed, completed.State);
                Assert.Equal(process.Id, client.ActiveProcessId);
                Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(60), "Large GIF export exceeded the fixed 60-second export budget.");
                if (completed.State != RecordingState.Completed) await Task.Delay(40, token);
            } while (completed.State != RecordingState.Completed);
        }
        finally
        {
            sampling.Cancel(); await trace; elapsed.Stop();
            bool exited = process.HasExited;
            long peak = samples.Count == 0 ? 0 : samples.Max(x => x.WorkingSet);
            if (!exited) { process.Refresh(); peak = process.PeakWorkingSet64; }
            long maximum = samples.Count == 0 ? 0 : samples.Max(x => x.PrivateBytes);
            TestContext.Current.TestOutputHelper!.WriteLine($"largeGif width={width};height={height};encodeMs={elapsed.Elapsed.TotalMilliseconds:F1};frames={completed?.EncodedFrames};state={completed?.State};peakWorkingSet={peak};sampledPeakPrivate={maximum};exited={exited}");
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_LARGE_GIF_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(evidence);
                File.WriteAllText(Path.Combine(evidence, $"memory-{width}x{height}.json"), JsonSerializer.Serialize(samples));
            }
        }
        Assert.Equal(frameCount, completed!.EncodedFrames); Assert.NotEmpty(samples);
        Assert.InRange(samples.Max(x => x.PrivateBytes), 1, 768L * 1024 * 1024);
        Assert.InRange(process.PeakWorkingSet64, 1, 768L * 1024 * 1024);
        string output = Path.Combine(job, completed.OutputFile!);
        await OnSta(() =>
        {
            using var stream = File.OpenRead(output);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
            Assert.Equal(frameCount, decoder.Frames.Count); var composer = new GifFrameComposer(width, height);
            using var playback = new GifSystemPlayback(output, width, height, frameCount); byte[]? first = null;
            for (int frame = 0; frame < frameCount; frame++)
            {
                byte[] pixels = composer.Append(decoder.Frames[frame]); playback.AssertFrame(frame, pixels, width, height);
                byte[] hash = SHA256.HashData(pixels);
                if (first is null)
                {
                    first = hash; uint random = 1; long error = 0;
                    for (int p = 0; p < pixels.Length; p += 4)
                    {
                        random = NextLargeGifNoise(random);
                        error += Math.Abs(pixels[p] - (byte)random) + Math.Abs(pixels[p + 1] - (byte)(random >> 8)) + Math.Abs(pixels[p + 2] - (byte)(random >> 16));
                    }
                    double mean = error / (width * (double)height * 3);
                    TestContext.Current.TestOutputHelper!.WriteLine($"largeGif width={width};height={height};meanRgbError={mean:F4};outputBytes={new FileInfo(output).Length}");
                    Assert.InRange(mean, 0, 16);
                }
                else Assert.Equal(first, hash);
            }
            return Task.CompletedTask;
        });
        Assert.Equal(frameCount, RecordingJournal.Recover(root, id, cancellationToken: token).Frames.Count);
        foreach (var (file, hash) in originals) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
    }

    private static Guid CreateLargeGifJob(string root, int width, int height, CancellationToken token, int frameCount = 3)
    {
        byte[] pixels = new byte[width * height * 4]; uint random = 1;
        for (int p = 0; p < pixels.Length; p += 4)
        {
            if ((p & 65535) == 0) token.ThrowIfCancellationRequested();
            random = NextLargeGifNoise(random); pixels[p] = (byte)random; pixels[p + 1] = (byte)(random >> 8); pixels[p + 2] = (byte)(random >> 16); pixels[p + 3] = 255;
        }
        byte[] png = WicPngCodec.EncodeBgra(width, height, pixels, token);
        using var journal = RecordingJournal.Start(root, width, height, 10);
        for (int frame = 0; frame < frameCount; frame++) journal.AppendPng(png, frame * 1_000_000L, token);
        journal.Stop(frameCount * 1_000_000L); return journal.Id;
    }
    private static uint NextLargeGifNoise(uint value) { value ^= value << 13; value ^= value >> 17; value ^= value << 5; return value; }
    private sealed record LargeGifMemory(double ElapsedMs, long PrivateBytes, long WorkingSet);
    private static async Task SampleLargeGifMemory(Process process, List<LargeGifMemory> samples, Stopwatch elapsed, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                process.Refresh(); if (process.HasExited) return;
                samples.Add(new(elapsed.Elapsed.TotalMilliseconds, process.PrivateMemorySize64, process.WorkingSet64));
                await Task.Delay(50, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidOperationException) when (process.HasExited) { }
    }
}
