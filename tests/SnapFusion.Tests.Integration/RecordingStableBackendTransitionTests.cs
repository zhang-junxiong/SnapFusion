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
    [Trait("Category", "NativeStableBackendTransitionDiagnostic")]
    [SupportedOSPlatform("windows10.0.19041")]
    public Task StableVisibleCursorSurvivesImmediateWorkerToNativeBackendTransitions() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_STABLE_CURSOR_TRANSITION_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Explicit stable-fixture experiment: set SNAPFUSION_STABLE_CURSOR_TRANSITION_EVIDENCE. All observer and target first frames are retained.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "The experiment needs a visible stationary pointer.");
        string folder = Path.Combine(evidence!, "stable-transition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        TestContext.Current.TestOutputHelper!.WriteLine("Stable cursor transition evidence: " + folder);
        var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
        nint restored = 0;
        var frames = new List<StableBackendFrame>(); var predecessors = new List<DesktopBackendPredecessor>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(45));
        string stage = "fixture", activeMode = "observer"; long cursorSet = 0;
        var conditions = new[]
        {
            new DesktopBackendCondition("dxgi-on-stop", true, true, false),
            new DesktopBackendCondition("wgc-on-stop", false, true, false),
            new DesktopBackendCondition("wgc-off-stop", false, false, false),
            new DesktopBackendCondition("dxgi-on-terminate", true, true, true),
            new DesktopBackendCondition("wgc-on-terminate", false, true, true),
            new DesktopBackendCondition("wgc-off-terminate", false, false, true)
        };
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            var region = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            var window = Target(fixture);
            nint arrow = RasterLoadCursor(0, 32512); Assert.NotEqual(0, arrow);
            Mouse.Synchronize(); Mouse.UpdateCursor(); restored = DuplicationSetCursor(arrow);
            cursorSet = Stopwatch.GetTimestamp(); Assert.Equal(arrow, ReadRecordingCursor().Cursor);

            // This observer establishes a pixel precondition before any measured transition.
            // It is then disposed. No observer remains alive to change the backend mix under test.
            stage = "independent-observer";
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                var beforeCursor = ObserveDesktopCursor(); long before = Stopwatch.GetTimestamp();
                using var observer = new WgcCapture(hwnd, captureCursor: true);
                long after = Stopwatch.GetTimestamp(); var waiting = Stopwatch.StartNew(); bool presented = false; int index = 0;
                while (waiting.Elapsed < TimeSpan.FromSeconds(3))
                {
                    budget.Token.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                    Captured? frame = observer.TryRead();
                    if (frame is null) { Thread.Yield(); continue; }
                    try
                    {
                        var row = Save(frame, observer, "observer", "wgc", "observer", index++, 0, before, after, beforeCursor);
                        if (row.Observation.CursorPixels is >= 16 and <= 4096 && row.Observation.OutsidePixels == 0 &&
                            row.Observation.AfterCursor.Cursor == arrow.ToInt64()) { presented = true; break; }
                    }
                    finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                }
                Assert.True(presented, "The independent observer never established the visible fixture/cursor pixel precondition.");
            }, budget.Token);

            // One HWND and one Arrow setting are kept throughout all 12 transitions. In particular,
            // no Show/Close/SetCursor/dispatcher wait occurs between predecessor exit and target creation.
            foreach (string targetBackend in new[] { "dxgi", "wgc" })
                foreach (var condition in conditions)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    string mode = condition.Name + "-to-" + targetBackend; activeMode = mode;
                    string jobs = Path.Combine(folder, mode, "jobs"); Directory.CreateDirectory(jobs);
                    stage = "predecessor-start";
                    RecordingWorkerClient? client = null; long exited = 0;
                    try
                    {
                        VerifyCursorRemainsOverFixture(initial, hwnd); Assert.Equal(arrow, ReadRecordingCursor().Cursor);
                        client = await RecordingWorkerClient.ConnectAsync(jobs, budget.Token);
                        int? pid = client.ActiveProcessId; long started = Stopwatch.GetTimestamp();
                        var status = await client.SendAsync(new(RecordingOperation.Start, condition.Region ? region : window,
                            new(30, 1280, condition.IncludeCursor)), budget.Token);
                        Assert.True(status.Success, status.ErrorCode); var waiting = Stopwatch.StartNew();
                        while (status.State == RecordingState.Recording && status.FrameCount < 3 && waiting.Elapsed < TimeSpan.FromSeconds(5))
                        {
                            await Task.Delay(10, budget.Token);
                            status = await client.SendAsync(new(RecordingOperation.Status), budget.Token);
                        }
                        Assert.True(status.FrameCount >= 3, $"{mode}: predecessor did not confirm three frames: {status.ErrorCode}.");
                        var cursorBefore = ObserveDesktopCursor(); Assert.Equal(arrow.ToInt64(), cursorBefore.Cursor);
                        long exitRequested = Stopwatch.GetTimestamp(); stage = "predecessor-exit";
                        if (!condition.Terminate)
                        {
                            var stopped = await client.SendAsync(new(RecordingOperation.Stop), budget.Token);
                            Assert.True(stopped.Success, stopped.ErrorCode); Assert.Equal(RecordingState.Recorded, stopped.State);
                            var shutdown = await client.SendAsync(new(RecordingOperation.Shutdown), budget.Token);
                            Assert.True(shutdown.Success, shutdown.ErrorCode);
                        }
                        await client.DisposeAsync(); client = null; exited = Stopwatch.GetTimestamp();
                        predecessors.Add(new(targetBackend == "dxgi" ? 0 : 1, mode, condition.Region, condition.IncludeCursor,
                            condition.Terminate, pid, status.JobId, status.FrameCount, started, exitRequested, exited,
                            cursorBefore, ObserveDesktopCursor()));
                    }
                    finally { if (client is not null) await client.DisposeAsync(); }

                    stage = "target-first-frame";
                    await Task.Run(() =>
                    {
                        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                        var beforeCursor = ObserveDesktopCursor(); long before = Stopwatch.GetTimestamp();
                        using IRecordingCapture target = targetBackend == "dxgi"
                            ? new DesktopRegionCapture((nint)region.Handle, region.Left, region.Top, 320, 200, collectDiagnostics: true)
                            : new WgcCapture(hwnd, captureCursor: true);
                        long after = Stopwatch.GetTimestamp(); Captured? first = null; var waiting = Stopwatch.StartNew();
                        while (first is null && waiting.Elapsed < TimeSpan.FromSeconds(5))
                        {
                            budget.Token.ThrowIfCancellationRequested(); first = target.TryRead();
                            if (first is null) Thread.Yield();
                        }
                        Assert.NotNull(first); StableBackendFrame firstRow;
                        try { firstRow = Save(first, target, mode, targetBackend, "target", 0, exited, before, after, beforeCursor); }
                        finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                        if (firstRow.Observation.CursorPixels < 16 || firstRow.Observation.OutsidePixels != 0)
                        {
                            stage = "target-following-failed-first-frame";
                            var followup = Stopwatch.StartNew(); int index = 1;
                            while (followup.Elapsed < TimeSpan.FromMilliseconds(250) && index <= 8)
                            {
                                budget.Token.ThrowIfCancellationRequested(); Captured? next = target.TryRead();
                                if (next is null) { Thread.Yield(); continue; }
                                try { Save(next, target, mode, targetBackend, "target", index++, exited, before, after, beforeCursor); }
                                finally { CryptographicOperations.ZeroMemory(next.Pixels); }
                            }
                        }
                    }, budget.Token);
                }

            stage = "assertions";
            var targets = frames.Where(row => row.Role == "target" && row.Observation.Frame == 0).ToArray();
            Assert.Equal(12, predecessors.Count); Assert.Equal(12, targets.Length);
            foreach (var row in targets)
                TestContext.Current.TestOutputHelper!.WriteLine($"Stable transition {row.Mode}: cursor={row.Observation.CursorPixels};" +
                    $"exitToCreateMs={(row.Observation.BeforeCreateQpc - row.PredecessorExitedQpc) * 1000d / Stopwatch.Frequency:F4}.");
            Assert.All(targets, row =>
            {
                var observation = row.Observation; string detail = JsonSerializer.Serialize(row);
                Assert.True(observation.CursorPixels is >= 16 and <= 4096 && observation.OutsidePixels == 0, detail);
                Assert.True(observation.BeforeCursor.Flags == 1 && observation.AfterCursor.Flags == 1 &&
                    observation.BeforeCursor.Cursor == arrow.ToInt64() && observation.AfterCursor.Cursor == arrow.ToInt64() &&
                    observation.BeforeCursor.Window == hwnd.ToInt64() && observation.AfterCursor.Window == hwnd.ToInt64() &&
                    observation.BeforeCursor.X == initial.Position.X && observation.AfterCursor.X == initial.Position.X &&
                    observation.BeforeCursor.Y == initial.Position.Y && observation.AfterCursor.Y == initial.Position.Y, detail);
            });
            stage = "passed";

            StableBackendFrame Save(Captured frame, IRecordingCapture source, string mode, string backend, string role,
                int index, long predecessorExit, long before, long after, DesktopCursorObservation beforeCursor)
            {
                Assert.Equal(320, frame.Width); Assert.Equal(200, frame.Height);
                long received = Stopwatch.GetTimestamp(); var cursor = ObserveDesktopCursor();
                var pixels = DescribeDesktopPointer(frame.Pixels);
                string imageFolder = Path.Combine(folder, mode); Directory.CreateDirectory(imageFolder);
                File.WriteAllBytes(Path.Combine(imageFolder, $"{role}-{index:D3}.png"), WicPngCodec.EncodeBgra(320, 200, frame.Pixels, budget.Token));
                var observation = new DesktopFirstFrameObservation(0, index, before, after, received, frame.Timestamp,
                    pixels.CursorPixels, pixels.OutsidePixels, pixels.Hash, beforeCursor, cursor,
                    (source as DesktopRegionCapture)?.LastFrameDiagnostic);
                var row = new StableBackendFrame(mode, backend, role, predecessorExit, observation);
                frames.Add(row); TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(row)); return row;
            }
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new
                {
                    qpcFrequency = Stopwatch.Frequency, cursorSetQpc = cursorSet, activeMode, stage,
                    limitation = "An independent WGC observer establishes initial pixels and is then closed. The same fixture/cursor remains; graphics APIs are already warm.",
                    predecessors, frames
                }), CancellationToken.None);
            }
            finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
        }
    });

    private sealed record StableBackendFrame(string Mode, string TargetBackend, string Role, long PredecessorExitedQpc,
        DesktopFirstFrameObservation Observation);
}
