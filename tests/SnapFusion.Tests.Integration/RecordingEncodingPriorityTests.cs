using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel(bool cancel)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, 64, 48, 10);
            byte[] pixels = new byte[64 * 48 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 60; pixels[i + 1] = 40; pixels[i + 2] = 220; pixels[i + 3] = 255; }
            byte[] png = WicPngCodec.EncodeBgra(64, 48, pixels);
            for (int i = 0; i < 120; i++) journal.AppendPng(png, i * 1_000_000L);
            journal.Stop(120_000_000); return journal.Id;
        }, token);
        await using var client = await RecordingWorkerClient.ConnectAsync(root, token);
        Assert.True((await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Gif), token)).Success);
        await client.PauseForCoreCaptureAsync();
        var paused = client.Status;
        Assert.Equal(RecordingState.EncodingPaused, paused.State);
        Assert.Equal(0, paused.EncodedFrames);
        Assert.Equal(0, paused.TotalFrames);
        Assert.Equal(120, RecordingJournal.Recover(root, id, cancellationToken: token).Frames.Count);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(0, (await client.SendAsync(new(RecordingOperation.Status), token)).EncodedFrames);
        var rejected = await client.SendAsync(new(RecordingOperation.Encode, JobId: id, Format: RecordingFormat.Mp4), token);
        Assert.False(rejected.Success); Assert.Equal("RECORDING_BUSY", rejected.ErrorCode);
        Assert.Equal(RecordingState.EncodingPaused, rejected.State);
        var start = await client.SendAsync(new(RecordingOperation.Start), token);
        Assert.False(start.Success); Assert.Equal("RECORDING_BUSY", start.ErrorCode);
        Assert.True((await client.SendAsync(new(cancel ? RecordingOperation.CancelEncoding : RecordingOperation.Resume), token)).Success);
        if (cancel) Assert.Equal(RecordingState.Recorded, client.Status.State);
        else Assert.Equal(120, (await Until(client, x => x.State == RecordingState.Completed)).EncodedFrames);
        Assert.Equal(120, RecordingJournal.Recover(root, id, cancellationToken: token).Frames.Count);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, id.ToString("N")), "*.encoding.tmp"));
        Assert.True(await WorkerClient.Gate.WaitAsync(0, token)); WorkerClient.Gate.Release();
        TestContext.Current.TestOutputHelper!.WriteLine($"validationPause cancel={cancel};encoded={paused.EncodedFrames};total={paused.TotalFrames};frames=120");
    }

    private static byte[] HashOpenEncoding(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(stream);
    }

    [Theory]
    [InlineData(RecordingFormat.Gif, 0)]
    [InlineData(RecordingFormat.Gif, 1)]
    [InlineData(RecordingFormat.Gif, 2)]
    [InlineData(RecordingFormat.Mp4, 0)]
    [InlineData(RecordingFormat.Mp4, 1)]
    [InlineData(RecordingFormat.Mp4, 2)]
    public Task CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel(RecordingFormat format, int finish) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "recordings");
        new AppSettingsStore(Path.Combine(directory.Path, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false
        });
        Guid id = await Task.Run(() =>
        {
            using var journal = RecordingJournal.Start(root, 640, 360, 10);
            byte[] pixels = new byte[640 * 360 * 4];
            for (int y = 0; y < 360; y++) for (int x = 0; x < 640; x++)
            { int p = (y * 640 + x) * 4; pixels[p] = (byte)(x + y); pixels[p + 1] = (byte)(x / 4 + y / 3); pixels[p + 2] = (byte)(x / 7 + y); pixels[p + 3] = 255; }
            byte[] png = WicPngCodec.EncodeBgra(640, 360, pixels);
            for (int frame = 0; frame < 40; frame++) journal.AppendPng(png, frame * 1_000_000L);
            journal.Stop(40_000_000); return journal.Id;
        });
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
            await Click(controls, format == RecordingFormat.Gif ? "导出 GIF" : "导出 MP4");
            var client = PriorityField<RecordingWorkerClient>(controls, "client");
            var before = await Until(client, s => s.EncodedFrames >= 2);
            Assert.Equal(RecordingState.Encoding, before.State);
            int? pid = client.ActiveProcessId;
            var watch = Stopwatch.StartNew();
            await workbench.CaptureAsync(false, new PixelRect(60, 60, 320, 200)).WaitAsync(TimeSpan.FromSeconds(3));
            watch.Stop();
            Assert.NotNull(workbench.Editor); Assert.True(controls.IsVisible);
            Assert.Equal(RecordingState.EncodingPaused, controls.CurrentStatus.State);
            Assert.Equal(pid, client.ActiveProcessId);
            Assert.InRange(controls.CurrentStatus.EncodedFrames, before.EncodedFrames, 39);
            var paused = controls.CurrentStatus;
            string temporary = Assert.Single(Directory.GetFiles(job, "*.encoding.tmp"));
            byte[] temporaryHash = HashOpenEncoding(temporary);
            await Task.Delay(350, TestContext.Current.CancellationToken);
            var unchanged = await client.SendAsync(new(RecordingOperation.Status));
            Assert.Equal(paused.EncodedFrames, unchanged.EncodedFrames);
            Assert.Equal(temporaryHash, HashOpenEncoding(temporary));
            bool unexpectedlyAvailable = await WorkerClient.Gate.WaitAsync(0);
            if (unexpectedlyAvailable) WorkerClient.Gate.Release();
            Assert.False(unexpectedlyAvailable);
            Assert.Contains("编码已暂停", PriorityField<TextBlock>(controls, "status").Text);
            Assert.False(PriorityField<Button>(controls, "gif").IsEnabled);
            Assert.False(PriorityField<Button>(controls, "stop").IsEnabled);
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_ENCODING_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(evidence); controls.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(controls.ActualWidth), (int)Math.Ceiling(controls.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(controls); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
                using var output = new FileStream(Path.Combine(evidence, $"paused-{format}-{finish}.png"), FileMode.CreateNew);
                png.Save(output);
            }
            if (finish == 2) { controls.Close(); await controls.CleanupTask; }
            else await Click(controls, finish == 1 ? "取消编码" : "继续编码");
            if (finish != 0)
            {
                if (finish == 1) Assert.Equal(RecordingState.Recorded, controls.CurrentStatus.State);
                else Assert.Null(client.ActiveProcessId);
                Assert.Equal(40, RecordingJournal.Recover(root, id).Frames.Count);
            }
            else
            {
                await Click(controls, "暂停编码");
                Assert.Equal(RecordingState.EncodingPaused, controls.CurrentStatus.State);
                Assert.True(controls.CurrentStatus.EncodedFrames >= paused.EncodedFrames);
                await Click(controls, "继续编码");
                var completed = await Until(client, s => s.State == RecordingState.Completed);
                Assert.Equal(40, completed.EncodedFrames); Assert.Equal(pid, client.ActiveProcessId);
                string output = Path.Combine(job, completed.OutputFile!);
                if (format == RecordingFormat.Gif)
                {
                    using var stream = File.OpenRead(output);
                    var decoded = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    Assert.Equal(40, decoded.Frames.Count);
                    Assert.Equal(400, decoded.Frames.Sum(f => (ushort)((BitmapMetadata)f.Metadata).GetQuery("/grctlext/Delay")));
                }
                else
                {
                    var decoded = await Task.Run(() => RecordingMp4Tests.Reader.Read(output));
                    Assert.Equal(40, decoded.Frames.Count); Assert.InRange(decoded.Duration, 39_990_000, 40_010_000);
                }
            }
            Assert.True(await WorkerClient.Gate.WaitAsync(0)); WorkerClient.Gate.Release();
            Assert.Empty(Directory.GetFiles(job, "*.encoding.tmp"));
            foreach (var (path, hash) in originals) Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
            TestContext.Current.TestOutputHelper!.WriteLine($"encodingCapture format={format};finish={finish};captureMs={watch.Elapsed.TotalMilliseconds:F1};pausedFrame={paused.EncodedFrames};pid={pid}");
        }
        finally { await workbench.CloseSessionAsync(); fixture.Close(); }
    });
}
