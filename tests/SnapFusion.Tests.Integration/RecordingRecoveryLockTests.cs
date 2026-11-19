using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SnapFusion.App;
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
    public Task RecoveryLeaseContentionExplainsRetryAndPreservesFrames(RecordingFormat format) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, 64, 48, 10);
            for (int frame = 0; frame < 3; frame++)
            {
                byte[] pixels = new byte[64 * 48 * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                { pixels[i] = (byte)(50 + frame * 40); pixels[i + 1] = 100; pixels[i + 2] = 200; pixels[i + 3] = 255; }
                journal.AppendPng(WicPngCodec.EncodeBgra(64, 48, pixels), frame * 1_000_000L);
            }
            journal.Stop(3_000_000); return journal.Id;
        }, TestContext.Current.CancellationToken);
        string job = Path.Combine(root, id.ToString("N"));
        var original = Directory.GetFiles(job, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        var controls = new RecordingWindow(root) { Left = 650, Top = 100 };
        FileStream? held = null;
        try
        {
            controls.Show(); await controls.PendingOperation;
            var jobs = PriorityField<ListBox>(controls, "jobs"); jobs.SelectedIndex = 0;
            var client = PriorityField<RecordingWorkerClient>(controls, "client");
            int? processId = client.ActiveProcessId;
            held = new FileStream(Path.Combine(job, ".lease"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            await Click(controls, format == RecordingFormat.Gif ? "导出 GIF" : "导出 MP4");
            var timeout = Stopwatch.StartNew();
            while (controls.CurrentStatus.State != RecordingState.Failed && timeout.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(30, TestContext.Current.CancellationToken);
            Assert.Equal(RecordingState.Failed, controls.CurrentStatus.State);
            Assert.Equal(id, controls.CurrentStatus.JobId);
            Assert.Equal("STORAGE_BUSY", controls.CurrentStatus.ErrorCode);
            string feedback = PriorityField<TextBlock>(controls, "status").Text;
            Assert.Contains("占用", feedback);
            Assert.Contains("重试", feedback);
            Assert.DoesNotContain(root, feedback);
            Assert.Equal(processId, client.ActiveProcessId);
            Assert.True(await WorkerClient.Gate.WaitAsync(0)); WorkerClient.Gate.Release();
            await controls.PendingOperation;
            await Click(controls, "刷新列表");
            Assert.True(Assert.Single(controls.CurrentStatus.Jobs!, x => x.Id == id).Active);
            Assert.False(Descendants(controls).OfType<Button>().Single(x => Equals(x.Content, "导出 GIF")).IsEnabled);
            held.Dispose(); held = null;
            await controls.PendingOperation;
            await Click(controls, "刷新列表");
            Assert.False(Assert.Single(controls.CurrentStatus.Jobs!, x => x.Id == id).Active);
            await Click(controls, format == RecordingFormat.Gif ? "导出 GIF" : "导出 MP4");
            timeout.Restart();
            while (controls.CurrentStatus.State == RecordingState.Encoding && timeout.Elapsed < TimeSpan.FromSeconds(8))
                await Task.Delay(30, TestContext.Current.CancellationToken);
            Assert.Equal(RecordingState.Completed, controls.CurrentStatus.State);
            Assert.Equal(3, controls.CurrentStatus.EncodedFrames);
            string output = Path.Combine(job, controls.CurrentStatus.OutputFile!);
            if (format == RecordingFormat.Gif)
            {
                using var stream = File.OpenRead(output);
                Assert.Equal(3, new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count);
            }
            else Assert.Equal(3, (await Task.Run(() => RecordingMp4Tests.Reader.EncodedTimes(output, 3))).Length);
            foreach (var pair in original) Assert.Equal(pair.Value, SHA256.HashData(File.ReadAllBytes(pair.Key)));
            Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
            Assert.Equal(processId, client.ActiveProcessId);
        }
        finally { held?.Dispose(); controls.Close(); await controls.CleanupTask; }
    });
}
