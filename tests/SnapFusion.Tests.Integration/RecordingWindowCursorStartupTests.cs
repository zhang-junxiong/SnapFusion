using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task WindowRecordingColdWorkerSessionsKeepTheirFirstCursorPng() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary pointer is required for the owned desktop fixture.");
        using var directory = new TestDirectory();
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
        nint restored = 0;
        var counts = new List<int>(); var processes = new List<int?>();
        int sessionCount = 8;
        string? requestedCount = Environment.GetEnvironmentVariable("SNAPFUSION_WINDOW_CURSOR_COLD_SESSIONS");
        if (!string.IsNullOrWhiteSpace(requestedCount))
            Assert.True(int.TryParse(requestedCount, out sessionCount) && sessionCount is >= 8 and <= 64,
                "SNAPFUSION_WINDOW_CURSOR_COLD_SESSIONS must be an integer from 8 through 64.");
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_WINDOW_CURSOR_COLD_EVIDENCE");
        string? folder = string.IsNullOrWhiteSpace(evidence) ? null : Path.GetFullPath(evidence);
        if (folder is not null)
        { Assert.False(Directory.Exists(folder), "Cold-worker evidence must use a new directory."); Directory.CreateDirectory(folder); }
        var observations = new List<ColdWindowCursorObservation>();
        int completedSessions = 0; string stage = "fixture"; string? failure = null;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            restored = DuplicationSetCursor(RasterLoadCursor(0, 32512));
            var target = Target(fixture);
            for (int session = 0; session < sessionCount; session++)
            {
                stage = $"cold-session-{session}";
                VerifyCursorRemainsOverFixture(initial, hwnd);
                // A newly started worker has no preceding cursor-disabled recording to warm up WGC.
                // Its storage is also independent: the production 50-job recovery limit remains intact.
                string root = Path.Combine(directory.Path, "jobs-" + session.ToString("D2"));
                await using var client = await RecordingWorkerClient.ConnectAsync(root, TestContext.Current.CancellationToken);
                processes.Add(client.ActiveProcessId);
                var started = await client.SendAsync(new(RecordingOperation.Start, target, new(5, 1280, true)), TestContext.Current.CancellationToken);
                Assert.True(started.Success, started.ErrorCode);
                await Until(client, state => state.FrameCount >= 1);
                var stopped = await client.SendAsync(new(RecordingOperation.Stop), TestContext.Current.CancellationToken);
                Assert.Equal(RecordingState.Recorded, stopped.State);
                var recovered = RecordingJournal.Recover(root, stopped.JobId!.Value);
                Assert.NotEmpty(recovered.Frames);
                string? filename = folder is null ? null : $"first-{session:D2}.png";
                if (filename is not null) File.Copy(recovered.Frames[0].Path, Path.Combine(folder!, filename), overwrite: false);
                byte[] png = File.ReadAllBytes(recovered.Frames[0].Path); string hash;
                try { hash = Convert.ToHexString(SHA256.HashData(png)); } finally { CryptographicOperations.ZeroMemory(png); }
                using var stream = File.OpenRead(recovered.Frames[0].Path);
                var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                observations.Add(new(session, client.ActiveProcessId, decoded.PixelWidth, decoded.PixelHeight,
                    recovered.Frames[0].TimestampTicks, null, hash, filename));
                Assert.Equal(0, recovered.Frames[0].TimestampTicks);
                Assert.Equal(320, decoded.PixelWidth); Assert.Equal(200, decoded.PixelHeight);
                byte[] pixels = new byte[320 * 200 * 4];
                try
                {
                    new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 320 * 4, 0);
                    int changed = CountCursorPixels(pixels); counts.Add(changed);
                    observations[^1] = observations[^1] with { CursorPixels = changed };
                    Assert.True(changed is >= 16 and <= 4096, $"Cold worker session {session} first PNG has {changed} cursor pixels.");
                    completedSessions++;
                }
                finally { CryptographicOperations.ZeroMemory(pixels); }
            }
            stage = "passed";
            TestContext.Current.TestOutputHelper!.WriteLine($"Window cold workers={string.Join(',', processes)};firstCursorPixels={string.Join(',', counts)};no prior off phase;all first timestamps=0.");
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            try
            {
                TestContext.Current.TestOutputHelper!.WriteLine($"Cold-worker completion: {completedSessions}/{sessionCount};stage={stage};evidence={folder ?? "not requested"}");
                if (folder is not null)
                    await File.WriteAllTextAsync(Path.Combine(folder, "first-frames.json"), JsonSerializer.Serialize(new
                        { requestedSessions = sessionCount, completedSessions, stage, failure, observations }), CancellationToken.None);
            }
            finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
        }
    });

    private sealed record ColdWindowCursorObservation(int Session, int? ProcessId, int Width, int Height,
        long TimestampTicks, int? CursorPixels, string Sha256, string? Png);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "NativeWgcDiagnostic")]
    public Task WindowWgcBeforeStartCursorConfigurationChecksEveryColdFirstFrame(bool primeBeforeStart) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_WINDOW_CURSOR_STARTUP_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Explicit native WGC startup experiment: set SNAPFUSION_WINDOW_CURSOR_STARTUP_EVIDENCE. No product fix is implied.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "The owned fixture needs a visible stationary pointer.");
        string folder = Path.Combine(evidence!, primeBeforeStart ? "before-start-transition" : "baseline");
        Assert.False(Directory.Exists(folder)); Directory.CreateDirectory(folder);
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
        nint restored = 0; var results = new List<WindowCursorStartupObservation>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            restored = DuplicationSetCursor(RasterLoadCursor(0, 32512));
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                for (int session = 0; session < 48; session++)
                {
                    budget.Token.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                    long before = RawCursorQpcTicks();
                    using var capture = new WgcCapture(hwnd, true, monitor: false, primeCursorBeforeStart: primeBeforeStart);
                    long after = RawCursorQpcTicks();
                    Captured? first = null; var timeout = Stopwatch.StartNew();
                    while (first is null && timeout.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        budget.Token.ThrowIfCancellationRequested(); first = capture.TryRead();
                        if (first is null) Thread.Yield();
                    }
                    Assert.NotNull(first);
                    try
                    {
                        Assert.Equal(320, first.Width); Assert.Equal(200, first.Height);
                        var description = DescribeDesktopPointer(first.Pixels);
                        results.Add(new(session, first.Timestamp, before, after, ReadRawCursorCaptureFlag(capture),
                            description.CursorPixels, description.OutsidePixels, description.Hash));
                        File.WriteAllBytes(Path.Combine(folder, $"first-{session:D2}.png"),
                            WicPngCodec.EncodeBgra(first.Width, first.Height, first.Pixels, budget.Token));
                    }
                    finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                }
            }, budget.Token);
            TestContext.Current.TestOutputHelper!.WriteLine($"Window WGC startup primeBeforeStart={primeBeforeStart};sessions={results.Count};" +
                $"missing={results.Count(x => x.CursorPixels < 16)};outside={results.Count(x => x.OutsidePixels != 0)}");
            Assert.Equal(48, results.Count);
            Assert.All(results, row =>
            {
                Assert.True(row.Enabled); Assert.Equal(0, row.OutsidePixels);
                Assert.True(row.CursorPixels is >= 16 and <= 4096, JsonSerializer.Serialize(row));
            });
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "first-frames.json"),
                    JsonSerializer.Serialize(new { primeBeforeStart, results }), CancellationToken.None);
            }
            finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
        }
    });

    private sealed record WindowCursorStartupObservation(int Session, long Timestamp, long BeforeCreate, long AfterCreate,
        bool Enabled, int CursorPixels, int OutsidePixels, string Hash);
}
