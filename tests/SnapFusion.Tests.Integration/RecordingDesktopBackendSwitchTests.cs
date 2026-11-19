using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    [Trait("Category", "NativeDesktopBackendSwitchDiagnostic")]
    [SupportedOSPlatform("windows10.0.19041")]
    public Task DesktopRegionFirstFramesAfterRealWorkerBackendShutdownAndTermination() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_DESKTOP_REGION_SWITCH_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Explicit backend transition diagnostic: set SNAPFUSION_DESKTOP_REGION_SWITCH_EVIDENCE. Every target native first frame is retained.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "The experiment needs a visible stationary pointer.");
        string folder = Path.Combine(evidence!, "backend-switch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        TestContext.Current.TestOutputHelper!.WriteLine("DXGI backend transition evidence: " + folder);
        var conditions = new[]
        {
            new DesktopBackendCondition("dxgi-on-stop", true, true, false),
            new DesktopBackendCondition("wgc-on-stop", false, true, false),
            new DesktopBackendCondition("wgc-off-stop", false, false, false),
            new DesktopBackendCondition("dxgi-on-terminate", true, true, true),
            new DesktopBackendCondition("wgc-on-terminate", false, true, true),
            new DesktopBackendCondition("wgc-off-terminate", false, false, true)
        };
        var predecessors = new List<DesktopBackendPredecessor>(); var frames = new List<DesktopBackendFrame>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(45));
        int activeCycle = -1; string activeMode = "not-started", stage = "not-started";
        try
        {
            // Repeat in reverse order to expose a simple order effect. Each predecessor is a fresh
            // real worker with its own journal and a new fixture, not a mocked capture or a timed sleep.
            for (int cycle = 0; cycle < 2; cycle++)
                foreach (var condition in cycle == 0 ? conditions : conditions.Reverse())
                {
                    budget.Token.ThrowIfCancellationRequested(); activeCycle = cycle; activeMode = condition.Name;
                    stage = "predecessor-fixture";
                    string sample = $"cycle-{cycle}-{condition.Name}";
                    string jobs = Path.Combine(folder, sample, "jobs"); Directory.CreateDirectory(jobs);
                    var previous = Fixture(); previous.Topmost = true; previous.Cursor = Cursors.Wait;
                    RecordingWorkerClient? client = null; nint restored = 0;
                    long previousEnd = 0;
                    try
                    {
                        previous.Show(); nint hwnd = new WindowInteropHelper(previous).Handle;
                        Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Assert.True(CursorGetWindowRect(hwnd, out var bounds)); VerifyCursorRemainsOverFixture(initial, hwnd);
                        nint wait = RasterLoadCursor(0, 32514); Assert.NotEqual(0, wait); restored = DuplicationSetCursor(wait);
                        var target = condition.Region
                            ? RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false)
                            : Target(previous);
                        stage = "predecessor-start";
                        client = await RecordingWorkerClient.ConnectAsync(jobs, budget.Token);
                        int? pid = client.ActiveProcessId;
                        long startedQpc = Stopwatch.GetTimestamp();
                        var status = await client.SendAsync(new(RecordingOperation.Start, target, new(30, 1280, condition.IncludeCursor)), budget.Token);
                        Assert.True(status.Success, status.ErrorCode);
                        var waiting = Stopwatch.StartNew();
                        while (status.State == RecordingState.Recording && status.FrameCount < 3 && waiting.Elapsed < TimeSpan.FromSeconds(5))
                        {
                            VerifyCursorRemainsOverFixture(initial, hwnd);
                            await Task.Delay(10, budget.Token);
                            status = await client.SendAsync(new(RecordingOperation.Status), budget.Token);
                        }
                        Assert.True(status.FrameCount >= 3, $"{sample}: predecessor never confirmed three frames: {status.ErrorCode}.");
                        var cursorBeforeExit = ObserveDesktopCursor();
                        Assert.Equal(wait.ToInt64(), cursorBeforeExit.Cursor);
                        long exitRequested = Stopwatch.GetTimestamp(); stage = "predecessor-exit";
                        if (!condition.Terminate)
                        {
                            var stopped = await client.SendAsync(new(RecordingOperation.Stop), budget.Token);
                            Assert.True(stopped.Success, stopped.ErrorCode); Assert.Equal(RecordingState.Recorded, stopped.State);
                            var shutdown = await client.SendAsync(new(RecordingOperation.Shutdown), budget.Token);
                            Assert.True(shutdown.Success, shutdown.ErrorCode);
                        }
                        // While recording, DisposeAsync terminates this client's dedicated Job. The normal
                        // branch has already synchronously stopped/disposed native capture before this call.
                        await client.DisposeAsync(); client = null; previousEnd = Stopwatch.GetTimestamp();
                        predecessors.Add(new(cycle, condition.Name, condition.Region, condition.IncludeCursor,
                            condition.Terminate, pid, status.JobId, status.FrameCount, startedQpc, exitRequested,
                            previousEnd, cursorBeforeExit, ObserveDesktopCursor()));
                    }
                    finally
                    {
                        if (client is not null) await client.DisposeAsync();
                        if (restored != 0) DuplicationSetCursor(restored);
                        previous.Close();
                    }

                    stage = "target-fixture";
                    var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
                    restored = 0;
                    try
                    {
                        fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
                        Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Assert.True(CursorGetWindowRect(hwnd, out var bounds));
                        var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
                        nint arrow = RasterLoadCursor(0, 32512); Assert.NotEqual(0, arrow);
                        // The prior WPF source used Wait. Re-hit-test the unmoved pointer against this
                        // new source before setting Arrow; this processes no capture frames and moves no input.
                        Mouse.Synchronize(); Mouse.UpdateCursor();
                        restored = DuplicationSetCursor(arrow); long cursorSet = Stopwatch.GetTimestamp();
                        Assert.Equal(arrow, ReadRecordingCursor().Cursor);
                        await Task.Run(() =>
                        {
                            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                            VerifyCursorRemainsOverFixture(initial, hwnd);
                            var beforeCursor = ObserveDesktopCursor();
                            long before = Stopwatch.GetTimestamp(); stage = "target-first-frame";
                            using var capture = new DesktopRegionCapture((nint)target.Handle, target.Left, target.Top, 320, 200, collectDiagnostics: true);
                            long after = Stopwatch.GetTimestamp();
                            Captured? first = null; var timeout = Stopwatch.StartNew();
                            while (first is null && timeout.Elapsed < TimeSpan.FromSeconds(5))
                            {
                                first = capture.TryRead(budget.Token); if (first is null) Thread.Yield();
                            }
                            Assert.NotNull(first);
                            DesktopBackendFrame firstRow;
                            try { firstRow = Save(first, 0); }
                            finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                            if (firstRow.Observation.CursorPixels < 16 || firstRow.Observation.OutsidePixels != 0)
                            {
                                stage = "target-following-failed-first-frame";
                                var followup = Stopwatch.StartNew(); int frame = 1;
                                while (followup.Elapsed < TimeSpan.FromMilliseconds(250) && frame <= 8)
                                {
                                    Captured? next = capture.TryRead(budget.Token);
                                    if (next is null) { Thread.Yield(); continue; }
                                    try { Save(next, frame++); }
                                    finally { CryptographicOperations.ZeroMemory(next.Pixels); }
                                }
                            }

                            DesktopBackendFrame Save(Captured captured, int index)
                            {
                                Assert.Equal(320, captured.Width); Assert.Equal(200, captured.Height);
                                long received = Stopwatch.GetTimestamp(); var cursor = ObserveDesktopCursor();
                                var description = DescribeDesktopPointer(captured.Pixels);
                                File.WriteAllBytes(Path.Combine(folder, sample, $"target-frame-{index:D3}.png"),
                                    WicPngCodec.EncodeBgra(320, 200, captured.Pixels, budget.Token));
                                var observation = new DesktopFirstFrameObservation(cycle, index, before, after, received,
                                    captured.Timestamp, description.CursorPixels, description.OutsidePixels, description.Hash,
                                    beforeCursor, cursor, capture.LastFrameDiagnostic);
                                var row = new DesktopBackendFrame(cycle, condition.Name, previousEnd, cursorSet,
                                    hwnd.ToInt64(), arrow.ToInt64(), observation);
                                frames.Add(row); TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(row));
                                return row;
                            }
                        }, budget.Token);
                        VerifyCursorRemainsOverFixture(initial, hwnd);
                    }
                    finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
                }

            stage = "assertions";
            var firstFrames = frames.Where(row => row.Observation.Frame == 0).ToArray();
            foreach (var group in firstFrames.GroupBy(row => row.Mode))
                TestContext.Current.TestOutputHelper!.WriteLine($"Backend transition {group.Key}: firstPixels=" +
                    string.Join(',', group.Select(row => row.Observation.CursorPixels)));
            Assert.Equal(12, predecessors.Count); Assert.Equal(12, firstFrames.Length);
            Assert.All(firstFrames, row =>
            {
                var observation = row.Observation; string detail = JsonSerializer.Serialize(row);
                Assert.True(observation.CursorPixels is >= 16 and <= 4096 && observation.OutsidePixels == 0, detail);
                Assert.True(observation.BeforeCursor.Flags == 1 && observation.AfterCursor.Flags == 1 &&
                    observation.BeforeCursor.Cursor == row.RequestedCursor && observation.AfterCursor.Cursor == row.RequestedCursor &&
                    observation.BeforeCursor.Window == row.ExpectedWindow && observation.AfterCursor.Window == row.ExpectedWindow &&
                    observation.BeforeCursor.X == initial.Position.X && observation.AfterCursor.X == initial.Position.X &&
                    observation.BeforeCursor.Y == initial.Position.Y && observation.AfterCursor.Y == initial.Position.Y, detail);
            });
            stage = "passed";
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new
            {
                qpcFrequency = Stopwatch.Frequency, activeCycle, activeMode, stage, predecessors, frames
            }), CancellationToken.None);
        }
    });

    private sealed record DesktopBackendCondition(string Name, bool Region, bool IncludeCursor, bool Terminate);
    private sealed record DesktopBackendPredecessor(int Cycle, string Mode, bool Region, bool IncludeCursor, bool Terminated,
        int? ProcessId, Guid? JobId, int ConfirmedFrames, long StartedQpc, long ExitRequestedQpc, long ExitedQpc,
        DesktopCursorObservation CursorBeforeExit, DesktopCursorObservation CursorAfterExit);
    private sealed record DesktopBackendFrame(int Cycle, string Mode, long PredecessorExitedQpc, long CursorSetQpc,
        long ExpectedWindow, long RequestedCursor, DesktopFirstFrameObservation Observation);
}
