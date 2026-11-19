using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    private static async Task VerifyRecordedCursorExportsAsync(RecordingWindow controls, string root, string directory,
        RecordingRecovery recorded, IReadOnlyList<byte[]> captured, bool region, int phase, bool includeCursor)
    {
        string job = Path.Combine(root, recorded.Id.ToString("N"));
        var hashes = recorded.Frames.Select(frame => frame.Path).Append(Path.Combine(job, "manifest.json"))
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        foreach (var format in new[] { RecordingFormat.Gif, RecordingFormat.Mp4 })
        {
            await controls.PendingOperation;
            await Click(controls, format == RecordingFormat.Gif ? "导出 GIF" : "导出 MP4");
            var elapsed = Stopwatch.StartNew();
            while (controls.CurrentStatus.State == RecordingState.Encoding && elapsed.Elapsed < TimeSpan.FromSeconds(12))
                await Task.Delay(30, TestContext.Current.CancellationToken);
            await controls.PendingOperation;
            Assert.Equal(RecordingState.Completed, controls.CurrentStatus.State);
            Assert.Equal(recorded.Id, controls.CurrentStatus.JobId);
            Assert.Equal(captured.Count, controls.CurrentStatus.EncodedFrames);
            string source = Path.Combine(job, controls.CurrentStatus.OutputFile!);
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_EVIDENCE");
            string outputDirectory = string.IsNullOrWhiteSpace(evidence) ? directory : evidence;
            Directory.CreateDirectory(outputDirectory);
            string destination = Path.Combine(outputDirectory, $"{(region ? "region" : "window")}-phase-{phase}{Path.GetExtension(source)}");
            Assert.False(File.Exists(destination));
            RecordingWindow.SaveExport(source, destination);
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(source)), SHA256.HashData(File.ReadAllBytes(destination)));
            List<byte[]> decoded;
            if (format == RecordingFormat.Gif)
            {
                using var stream = File.OpenRead(destination);
                var gif = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                decoded = gif.Frames.Select(frame =>
                {
                    Assert.Equal(320, frame.PixelWidth); Assert.Equal(200, frame.PixelHeight);
                    byte[] pixels = new byte[320 * 200 * 4];
                    new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 320 * 4, 0);
                    return pixels;
                }).ToList();
                long duration = gif.Frames.Sum(frame => Convert.ToInt64(((BitmapMetadata)frame.Metadata).GetQuery("/grctlext/Delay"))) * 100_000;
                Assert.InRange(Math.Abs(duration - recorded.DurationTicks), 0, 100_000);
            }
            else
            {
                var mp4 = await Task.Run(() => RecordingMp4Tests.Reader.Read(destination), TestContext.Current.CancellationToken);
                Assert.Equal(320, mp4.Width); Assert.Equal(200, mp4.Height);
                Assert.Equal(captured.Count, mp4.Frames.Count);
                long quantum = 10_000_000L / RecordingMp4Tests.Reader.TrackTimeScale(destination);
                Assert.InRange(quantum, 1, 1000);
                for (int i = 0; i < mp4.Frames.Count; i++)
                    Assert.InRange(Math.Abs(recorded.Frames[i].TimestampTicks - mp4.Frames[i].Time), 0, quantum);
                Assert.InRange(Math.Abs(recorded.DurationTicks - mp4.Duration), 0, 2 * quantum);
                decoded = mp4.Frames.Select(frame => frame.Pixels).ToList();
            }
            Assert.Equal(captured.Count, decoded.Count);
            double maximumError = 0, minimumRetention = 1;
            for (int frame = 0; frame < decoded.Count; frame++)
            {
                byte[] pixels = decoded[frame], original = captured[frame];
                if (format == RecordingFormat.Gif)
                {
                    var distinct = new HashSet<uint>(); bool opaque = true;
                    for (int p = 0; p < original.Length && distinct.Count <= 256; p += 4)
                    {
                        opaque &= original[p + 3] == 255;
                        distinct.Add((uint)(original[p] | original[p + 1] << 8 | original[p + 2] << 16));
                    }
                    if (opaque && distinct.Count <= 256) Assert.Equal(original, pixels);
                }
                int corner = (16 * 320 + 16) * 4;
                int strongSource = 0, retained = 0, visible = 0;
                long totalError = 0;
                for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                {
                    int index = (y * 320 + x) * 4;
                    int contrast = 0, originalContrast = 0;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        totalError += Math.Abs(pixels[index + channel] - original[index + channel]);
                        contrast = Math.Max(contrast, Math.Abs(pixels[index + channel] - pixels[corner + channel]));
                        originalContrast = Math.Max(originalContrast, Math.Abs(original[index + channel] - original[corner + channel]));
                    }
                    if (contrast > 64)
                    {
                        visible++;
                        Assert.True(includeCursor && x >= 112 && x < 208 && y >= 52 && y < 148,
                            $"Unexpected exported contrast at ({x},{y}), format={format}, includeCursor={includeCursor}.");
                    }
                    if (originalContrast > 128) { strongSource++; if (contrast > 64) retained++; }
                }
                double error = totalError / (304d * 184 * 3);
                Assert.InRange(error, 0, format == RecordingFormat.Gif ? 16 : 8);
                maximumError = Math.Max(maximumError, error);
                if (includeCursor)
                {
                    Assert.True(strongSource >= 16); Assert.True(visible >= 16);
                    double retention = retained / (double)strongSource;
                    Assert.InRange(retention, .9, 1); minimumRetention = Math.Min(minimumRetention, retention);
                }
                else { Assert.Equal(0, strongSource); Assert.Equal(0, visible); }
            }
            foreach (var pair in hashes) Assert.Equal(pair.Value, SHA256.HashData(File.ReadAllBytes(pair.Key)));
            Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
            TestContext.Current.TestOutputHelper!.WriteLine($"export region={region};phase={phase};format={format};frames={decoded.Count};maxMeanRgbError={maximumError:F4};minCursorRetention={minimumRetention:F4};originalHashesUnchanged=true");
        }
    }
}
