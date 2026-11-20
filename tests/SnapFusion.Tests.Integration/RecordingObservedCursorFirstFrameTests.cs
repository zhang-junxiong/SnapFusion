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
    [SupportedOSPlatform("windows10.0.19041")]
    public Task DesktopRegionFirstFramesPreserveAnIndependentlyObservedStationaryCursor() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary pointer is required for the owned desktop fixture.");
        string root = Environment.GetEnvironmentVariable("SNAPFUSION_DESKTOP_REGION_EVIDENCE") ??
            Path.Combine(Path.GetTempPath(), "SnapFusion-desktop-region-evidence");
        string folder = Path.Combine(root, "observed-first-frames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        TestContext.Current.TestOutputHelper!.WriteLine("Independently observed cursor first frames: " + folder);
        nint cursor = CreateRasterTestCursor(alpha: false);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = ownedWpf;
        nint restored = 0; string stage = "fixture";
        byte[]? expectedPixels = null, referencePixels = null;
        var observations = new List<ObservedCursorFrame>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            Assert.Equal(initial.Position.X - 160, bounds.Left);
            Assert.Equal(initial.Position.Y - 100, bounds.Top);
            VerifyCursorRemainsOverFixture(initial, hwnd);
            var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            Mouse.Synchronize(); Mouse.UpdateCursor(); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                stage = "independent-observer";
                byte[] background = SolidRecordingBackground();
                try { using var renderer = new CursorRasterPoc(320, 200); expectedPixels = renderer.Draw(background, cursor, 160, 100, copyCursor: false); }
                finally { CryptographicOperations.ZeroMemory(background); }
                long before = Stopwatch.GetTimestamp(); var beforeCursor = ObserveDesktopCursor();
                Assert.Equal(cursor.ToInt64(), beforeCursor.Cursor);
                using (var observer = new WgcCapture(hwnd, captureCursor: true))
                {
                    long after = Stopwatch.GetTimestamp(); var waiting = Stopwatch.StartNew(); int index = 0; bool presented = false;
                    while (waiting.Elapsed < TimeSpan.FromSeconds(3))
                    {
                        budget.Token.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                        Captured? frame = observer.TryRead();
                        if (frame is null) { Thread.Yield(); continue; }
                        try
                        {
                            var row = Save(frame, "observer", -1, index++, before, after, beforeCursor, null);
                            if (row.Observation.CursorPixels is >= 16 and <= 4096 && row.Observation.OutsidePixels == 0 &&
                                row.Observation.BeforeCursor.Cursor == cursor.ToInt64() && row.Observation.AfterCursor.Cursor == cursor.ToInt64() &&
                                row.MatchesOwnedReference == true)
                            { referencePixels = frame.Pixels.ToArray(); presented = true; break; }
                        }
                        finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                    }
                    Assert.True(presented, "No independently observed, pixel-exact owned cursor precondition was established.");
                }
                // The observer is gone. Keep this HWND and cursor unchanged; each target is new,
                // and read exactly its first native frame. This does not test a cold graphics pipeline.
                for (int session = 0; session < 8; session++)
                {
                    stage = "target-first-frame-" + session;
                    VerifyCursorRemainsOverFixture(initial, hwnd); beforeCursor = ObserveDesktopCursor();
                    before = Stopwatch.GetTimestamp();
                    using var capture = new DesktopRegionCapture((nint)target.Handle, target.Left, target.Top, 320, 200, collectDiagnostics: true);
                    long after = Stopwatch.GetTimestamp(); Captured? first = null; var waiting = Stopwatch.StartNew();
                    while (first is null && waiting.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        first = capture.TryRead(budget.Token); if (first is null) Thread.Yield();
                    }
                    Assert.NotNull(first);
                    try { Save(first, "target", session, 0, before, after, beforeCursor, capture.LastFrameDiagnostic); }
                    finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                }
            }, budget.Token);
            stage = "assertions";
            var targets = observations.Where(row => row.Role == "target").ToArray(); Assert.Equal(8, targets.Length);
            Assert.All(targets, row =>
            {
                var sample = row.Observation; string detail = JsonSerializer.Serialize(row);
                Assert.True(sample.OutsidePixels == 0, "Unexpected non-cursor background: " + detail);
                Assert.True(sample.CursorPixels is >= 16 and <= 4096, "Unexpected cursor footprint: " + detail);
                Assert.True(row.MatchesOwnedReference == true, detail);
                Assert.True(sample.BeforeCursor.Flags == 1 && sample.AfterCursor.Flags == 1 &&
                    sample.BeforeCursor.Cursor == cursor.ToInt64() && sample.AfterCursor.Cursor == cursor.ToInt64() &&
                    sample.BeforeCursor.Window == hwnd.ToInt64() && sample.AfterCursor.Window == hwnd.ToInt64() &&
                    sample.BeforeCursor.X == initial.Position.X && sample.AfterCursor.X == initial.Position.X &&
                    sample.BeforeCursor.Y == initial.Position.Y && sample.AfterCursor.Y == initial.Position.Y, detail);
            });
            TestContext.Current.TestOutputHelper!.WriteLine("Independently observed DXGI first-frame pixels: " +
                string.Join(',', targets.Select(row => row.Observation.CursorPixels)) + ";observer warmed graphics APIs=true.");
            stage = "passed";

            ObservedCursorFrame Save(Captured frame, string role, int session, int index, long beforeCreate, long afterCreate,
                DesktopCursorObservation cursorBefore, DesktopFrameDiagnostic? native)
            {
                Assert.Equal(320, frame.Width); Assert.Equal(200, frame.Height);
                long received = Stopwatch.GetTimestamp(); var cursorAfter = ObserveDesktopCursor(); var pixels = DescribeDesktopPointer(frame.Pixels);
                File.WriteAllBytes(Path.Combine(folder, $"{role}-session-{session}-frame-{index:D3}.png"),
                    WicPngCodec.EncodeBgra(320, 200, frame.Pixels, budget.Token));
                var row = new ObservedCursorFrame(role, new(session, index, beforeCreate, afterCreate, received, frame.Timestamp,
                    pixels.CursorPixels, pixels.OutsidePixels, pixels.Hash, cursorBefore, cursorAfter, native)
                    { BackgroundSample = SampleRecordingBackground(frame.Pixels) },
                    (role == "observer" ? expectedPixels : referencePixels) is byte[] reference && SameOwnedPixels(reference, frame.Pixels));
                observations.Add(row); TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(row)); return row;
            }

            static bool SameOwnedPixels(byte[] expected, byte[] actual)
            {
                // The stationary opaque/AND/XOR fixture has no rounding allowance. Compare
                // every RGB component inside the established 8px window-border exclusion.
                // The native channels' unused alpha byte is not a visible-image oracle.
                for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                {
                    int p = (y * 320 + x) * 4;
                    if (expected[p] != actual[p] || expected[p + 1] != actual[p + 1] || expected[p + 2] != actual[p + 2]) return false;
                }
                return true;
            }
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new
                {
                    qpcFrequency = Stopwatch.Frequency, stage, observations,
                    limitation = "Independent WGC image observation of an owned static CUR, validated by full-canvas GDI, not a physical display oracle. Observer warms graphics APIs. Exactly eight new DXGI instances' first frames are checked; same-instance cursor transitions are separate."
                }), CancellationToken.None);
            }
            finally
            {
                if (referencePixels is not null) CryptographicOperations.ZeroMemory(referencePixels);
                if (expectedPixels is not null) CryptographicOperations.ZeroMemory(expectedPixels);
                if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); ownedWpf.Dispose(); RasterDestroyCursor(cursor);
            }
        }
    });

    private sealed record ObservedCursorFrame(string Role, DesktopFirstFrameObservation Observation, bool MatchesOwnedReference);
}
