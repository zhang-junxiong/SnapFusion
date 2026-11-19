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

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    [Trait("Category", "NativeDesktopPresentationDiagnostic")]
    [SupportedOSPlatform("windows10.0.19041")]
    public Task DesktopRegionFirstFramesCompareFreshFixturesBeforeAndAfterPresentationObservation() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_DESKTOP_REGION_READY_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Explicit presentation experiment: set SNAPFUSION_DESKTOP_REGION_READY_EVIDENCE. Observer initialization warms graphics APIs and is not proof of a product fix.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "The experiment needs a visible stationary pointer.");
        string folder = Path.Combine(evidence!, "presentation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        TestContext.Current.TestOutputHelper!.WriteLine("DXGI presentation experiment: " + folder);
        var frames = new List<DesktopPresentationFrame>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(40));
        string activeMode = "not-started", stage = "not-started"; int activeSession = -1;
        try
        {
            // Fixed order is intentional: no presentation observer exists before the baseline group.
            // Every sample creates a new fixture. No target capture exists while its observer runs.
            // Later groups still inherit process/driver warmth; these are observations, not a causal proof.
            foreach (string mode in new[] { "baseline", "wgc-observed", "dxgi-observed" })
            {
                activeMode = mode;
                for (int session = 0; session < 8; session++)
                {
                    budget.Token.ThrowIfCancellationRequested(); activeSession = session; stage = "fixture";
                    var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
                    nint restored = 0;
                    try
                    {
                        fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
                        Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Assert.True(CursorGetWindowRect(hwnd, out var bounds));
                        var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
                        nint requested = RasterLoadCursor(0, 32512); Assert.NotEqual(0, requested);
                        restored = DuplicationSetCursor(requested); long cursorSet = Stopwatch.GetTimestamp();
                        await Task.Run(() =>
                        {
                            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                            VerifyCursorRemainsOverFixture(initial, hwnd);
                            if (mode != "baseline")
                            {
                                stage = "observer";
                                long observerBefore = Stopwatch.GetTimestamp();
                                using IRecordingCapture observer = mode == "wgc-observed"
                                    ? new WgcCapture(hwnd, captureCursor: true)
                                    : new DesktopRegionCapture((nint)target.Handle, target.Left, target.Top, 320, 200, collectDiagnostics: true);
                                long observerAfter = Stopwatch.GetTimestamp();
                                var waiting = Stopwatch.StartNew(); bool presented = false; int observerFrame = 0;
                                while (waiting.Elapsed < TimeSpan.FromSeconds(3))
                                {
                                    budget.Token.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                                    Captured? frame = observer.TryRead();
                                    if (frame is null) { Thread.Yield(); continue; }
                                    try
                                    {
                                        var row = Save(frame, observer, "observer", observerFrame++, observerBefore, observerAfter);
                                        if (row.CursorPixels is >= 16 and <= 4096 && row.OutsidePixels == 0)
                                        { presented = true; break; }
                                    }
                                    finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                                }
                                Assert.True(presented, $"{mode} session {session}: the independent observer never saw the fixture and pointer.");
                            } // Observer is closed before a new target capture is constructed.

                            stage = "target-first-frame";
                            long before = Stopwatch.GetTimestamp();
                            using var capture = new DesktopRegionCapture((nint)target.Handle, target.Left, target.Top, 320, 200, collectDiagnostics: true);
                            long after = Stopwatch.GetTimestamp();
                            Captured? first = null; var timeout = Stopwatch.StartNew();
                            while (first is null && timeout.Elapsed < TimeSpan.FromSeconds(5))
                            {
                                first = capture.TryRead(budget.Token);
                                if (first is null) Thread.Yield();
                            }
                            Assert.NotNull(first);
                            DesktopPresentationFrame firstRow;
                            try { firstRow = Save(first, capture, "target", 0, before, after); }
                            finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                            if (firstRow.CursorPixels < 16 || firstRow.OutsidePixels != 0)
                            {
                                stage = "target-following-failed-first-frame";
                                var followup = Stopwatch.StartNew(); int index = 1;
                                while (followup.Elapsed < TimeSpan.FromMilliseconds(250) && index <= 8)
                                {
                                    Captured? next = capture.TryRead(budget.Token);
                                    if (next is null) { Thread.Yield(); continue; }
                                    try { Save(next, capture, "target", index++, before, after); }
                                    finally { CryptographicOperations.ZeroMemory(next.Pixels); }
                                }
                            }

                            DesktopPresentationFrame Save(Captured frame, IRecordingCapture source, string role, int index,
                                long beforeCreate, long afterCreate)
                            {
                                Assert.Equal(320, frame.Width); Assert.Equal(200, frame.Height);
                                var cursor = ObserveDesktopCursor();
                                var description = DescribeDesktopPointer(frame.Pixels);
                                File.WriteAllBytes(Path.Combine(folder, $"{mode}-session-{session:D2}-{role}-{index:D3}.png"),
                                    WicPngCodec.EncodeBgra(frame.Width, frame.Height, frame.Pixels, budget.Token));
                                var row = new DesktopPresentationFrame(mode, session, role, index, hwnd.ToInt64(), requested.ToInt64(), cursorSet,
                                    beforeCreate, afterCreate, frame.Timestamp, description.CursorPixels, description.OutsidePixels,
                                    description.Hash, cursor, (source as DesktopRegionCapture)?.LastFrameDiagnostic);
                                frames.Add(row); TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(row));
                                return row;
                            }
                        }, budget.Token);
                        VerifyCursorRemainsOverFixture(initial, hwnd);
                    }
                    finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
                }
            }
            stage = "assertions";
            var firstFrames = frames.Where(row => row.Role == "target" && row.Frame == 0).ToArray();
            foreach (var group in firstFrames.GroupBy(row => row.Mode))
                TestContext.Current.TestOutputHelper!.WriteLine($"Presentation comparison mode={group.Key};" +
                    $"sessions={group.Count()};firstPixels={string.Join(',', group.Select(row => row.CursorPixels))};" +
                    $"missing={group.Count(row => row.CursorPixels < 16)};observersWarmGraphicsApis={group.Key != "baseline"}.");
            Assert.Equal(24, firstFrames.Length);
            // A successful observer must not turn a failed target first frame into a passing sample.
            // Baseline failures remain failures as well, after the other groups have left their evidence.
            Assert.All(firstFrames, row =>
            {
                Assert.True(row.CursorPixels is >= 16 and <= 4096 && row.OutsidePixels == 0, JsonSerializer.Serialize(row));
                Assert.True(row.Cursor.Flags == 1 && row.Cursor.Cursor == row.RequestedCursor &&
                    row.Cursor.Window == row.ExpectedWindow && row.Cursor.X == initial.Position.X && row.Cursor.Y == initial.Position.Y,
                    JsonSerializer.Serialize(row));
            });
            stage = "passed";
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new
            {
                qpcFrequency = Stopwatch.Frequency, activeMode, activeSession, stage,
                modeOrder = new[] { "baseline", "wgc-observed", "dxgi-observed" },
                limitation = "Independent observer capture can warm graphics APIs. Passing does not establish a fixture-only cause or fix the product.",
                frames
            }), CancellationToken.None);
        }
    });

    private sealed record DesktopPresentationFrame(string Mode, int Session, string Role, int Frame, long ExpectedWindow, long RequestedCursor, long CursorSetQpc,
        long BeforeCreateQpc, long AfterCreateQpc, long TimestampTicks, int CursorPixels, int OutsidePixels, string Hash,
        DesktopCursorObservation Cursor, DesktopFrameDiagnostic? Native);
}
