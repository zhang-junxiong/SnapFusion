using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RegionStartAndResumeExcludeMaximizedRecordingControls(bool waitForCommittedFrames) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var fixture = Fixture();
        fixture.Topmost = true;
        fixture.Background = new SolidColorBrush(Color.FromRgb(254, 254, 254));
        fixture.Show();
        RecordingWindow? controls = null;
        try
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorGetWindowRect(hwnd, out var rect));
            var bounds = new PixelRect(rect.Left + 32, rect.Top + 32, 128, 80);
            var target = RecordingTargetFactory.Create(bounds, false);
            controls = new RecordingWindow(Path.Combine(directory.Path, "jobs"), target) { Owner = fixture, Topmost = true };
            controls.Show();
            await controls.PendingOperation;
            Descendants(controls).OfType<CheckBox>().Single(x => Equals(x.Content, "录入鼠标指针")).IsChecked = false;
            nint panel = new WindowInteropHelper(controls).Handle;
            Assert.True(CursorSetWindowPos(panel, 0, rect.Left, rect.Top, 0, 0, 0x0015));
            controls.WindowState = WindowState.Maximized;
            Assert.False(ScrollNative.WindowBounds(panel).Intersect(bounds).IsEmpty);

            await Click(controls, "开始录制");
            if (waitForCommittedFrames)
            {
                var waiting = Stopwatch.StartNew();
                while (controls.CurrentStatus.State == RecordingState.Recording && controls.CurrentStatus.FrameCount < 2 &&
                    waiting.Elapsed < TimeSpan.FromSeconds(8))
                    await Task.Delay(50, TestContext.Current.CancellationToken);
                await controls.PendingOperation;
                Assert.True(controls.CurrentStatus.FrameCount >= 2,
                    $"Recording did not establish its first frames: {controls.CurrentStatus.State} / {controls.CurrentStatus.ErrorCode}");
            }
            Assert.True(controls.CurrentStatus.State == RecordingState.Recording, controls.CurrentStatus.ErrorCode);
            Assert.Equal(WindowState.Minimized, controls.WindowState);
            controls.WindowState = WindowState.Maximized;
            var restoreWait = Stopwatch.StartNew();
            while (controls.CurrentStatus.State == RecordingState.Recording && restoreWait.Elapsed < TimeSpan.FromSeconds(8))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            await controls.PendingOperation;
            Assert.True(controls.CurrentStatus.State == RecordingState.Paused,
                $"Restoring controls did not pause the active recording: {controls.CurrentStatus.State} / {controls.CurrentStatus.ErrorCode}");
            await Click(controls, "继续录制");
            Assert.Equal(RecordingState.Recording, controls.CurrentStatus.State);
            Assert.Equal(WindowState.Minimized, controls.WindowState);
        }
        finally
        {
            if (controls is not null) { controls.Close(); await controls.CleanupTask; }
            fixture.Close();
        }
    });

    [Fact]
    [SupportedOSPlatform("windows10.0.19041")]
    public Task DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary pointer is required for the owned desktop fixture.");
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = Cursors.Arrow;
        nint restored = 0;
        var observations = new List<DesktopFirstFrameObservation>();
        string evidenceRoot = Environment.GetEnvironmentVariable("SNAPFUSION_DESKTOP_REGION_EVIDENCE") ??
            Path.Combine(Path.GetTempPath(), "SnapFusion-desktop-region-evidence");
        string folder = Path.Combine(evidenceRoot, "first-frames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        TestContext.Current.TestOutputHelper!.WriteLine("DXGI first-frame evidence: " + folder);
        int activeSession = -1; string stage = "fixture";
        long cursorSetQpc = 0, fixtureReadyQpc = 0; int fixtureCursorPolls = 0, fixtureBackgroundMisses = 0; nint requestedCursor = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            requestedCursor = RasterLoadCursor(0, 32512); Assert.NotEqual(0, requestedCursor);
            Mouse.Synchronize(); Mouse.UpdateCursor();
            restored = DuplicationSetCursor(requestedCursor); cursorSetQpc = Stopwatch.GetTimestamp();
            // The new HWND and arrow can be ready while the desktop still shows a blank surface.
            // Sample only the owned fixture's background before constructing any recording capture.
            stage = "fixture-background-and-cursor-ready";
            var fixtureWait = Stopwatch.StartNew(); int consecutiveReady = 0;
            while (fixtureWait.Elapsed < TimeSpan.FromSeconds(3) && consecutiveReady < 2)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var observedCursor = ReadRecordingCursor();
                Assert.True(observedCursor.Position.X == initial.Position.X && observedCursor.Position.Y == initial.Position.Y,
                    "Physical pointer moved while preparing the owned fixture; no first-frame sample was taken.");
                fixtureCursorPolls++;
                bool ready = observedCursor.Flags == 1 && observedCursor.Cursor == requestedCursor &&
                    CursorWindowFromPoint(observedCursor.Position) == hwnd;
                if (ready)
                {
                    bool IsFixtureRed(int x, int y)
                    {
                        var color = ReadPrioritySceneColor(fixture, new PixelRect(bounds.Left + x, bounds.Top + y, 1, 1));
                        return Math.Abs(color.R - 220) <= 1 && Math.Abs(color.G - 40) <= 1 && Math.Abs(color.B - 60) <= 1;
                    }
                    ready = IsFixtureRed(16, 16) && IsFixtureRed(300, 180);
                    if (!ready) fixtureBackgroundMisses++;
                }
                consecutiveReady = ready ? consecutiveReady + 1 : 0;
                if (consecutiveReady < 2) await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.True(consecutiveReady == 2,
                "The owned fixture background and stationary arrow were not ready before capture creation; no first-frame sample was taken.");
            fixtureReadyQpc = Stopwatch.GetTimestamp();
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                for (int session = 0; session < 8; session++)
                {
                    activeSession = session; stage = "before-create";
                    VerifyCursorRemainsOverFixture(initial, hwnd);
                    var beforeCursor = ObserveDesktopCursor();
                    Assert.True(beforeCursor.Cursor == requestedCursor.ToInt64(),
                        "Owned fixture cursor changed before capture creation; this is an invalid fixture precondition, not a native first-frame result.");
                    long beforeCreate = Stopwatch.GetTimestamp();
                    using var capture = new DesktopRegionCapture((nint)target.Handle, target.Left, target.Top, 320, 200,
                        collectDiagnostics: true);
                    long afterCreate = Stopwatch.GetTimestamp(); stage = "first-frame";
                    Captured? first = null; var timeout = Stopwatch.StartNew();
                    while (first is null && timeout.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        first = capture.TryRead(TestContext.Current.CancellationToken);
                        if (first is null) Thread.Yield();
                    }
                    Assert.NotNull(first);
                    try
                    {
                        Assert.Equal(320, first.Width); Assert.Equal(200, first.Height); Assert.True(first.Timestamp > 0);
                        var description = SaveFrame(first, frame: 0);
                        // A failed first frame remains the first frame. Preserve subsequent native observations
                        // only to distinguish a transient update from a permanently absent pointer.
                        if (description.CursorPixels < 16 || description.OutsidePixels != 0)
                        {
                            stage = "following-failed-first-frame";
                            var followup = Stopwatch.StartNew(); int frame = 1;
                            while (followup.Elapsed < TimeSpan.FromMilliseconds(250) && frame <= 8)
                            {
                                Captured? next = capture.TryRead(TestContext.Current.CancellationToken);
                                if (next is null) { Thread.Yield(); continue; }
                                try { SaveFrame(next, frame++); }
                                finally { CryptographicOperations.ZeroMemory(next.Pixels); }
                            }
                        }
                        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                        canceled.Cancel(); Assert.ThrowsAny<OperationCanceledException>(() => capture.TryRead(canceled.Token));
                    }
                    finally { CryptographicOperations.ZeroMemory(first.Pixels); }

                    (int CursorPixels, int OutsidePixels, string Hash) SaveFrame(Captured captured, int frame)
                    {
                        long received = Stopwatch.GetTimestamp();
                        var afterCursor = ObserveDesktopCursor();
                        var description = DescribeDesktopPointer(captured.Pixels);
                        File.WriteAllBytes(Path.Combine(folder, $"session-{session:D2}-frame-{frame:D3}.png"),
                            WicPngCodec.EncodeBgra(captured.Width, captured.Height, captured.Pixels, TestContext.Current.CancellationToken));
                        var row = new DesktopFirstFrameObservation(session, frame, beforeCreate, afterCreate, received,
                            captured.Timestamp, description.CursorPixels, description.OutsidePixels, description.Hash,
                            beforeCursor, afterCursor, capture.LastFrameDiagnostic)
                        {
                            BackgroundSample = SampleRecordingBackground(captured.Pixels)
                        };
                        observations.Add(row);
                        TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(row));
                        return description;
                    }
                }
            }, TestContext.Current.CancellationToken);
            stage = "assertions";
            VerifyCursorRemainsOverFixture(initial, hwnd);
            var firstFrames = observations.Where(row => row.Frame == 0).ToArray();
            Assert.Equal(8, firstFrames.Length);
            foreach (var row in firstFrames)
            {
                string detail = JsonSerializer.Serialize(row);
                Assert.True(row.OutsidePixels == 0, "Unexpected non-cursor background: " + detail);
                Assert.True(row.CursorPixels is >= 16 and <= 4096, "Unexpected cursor footprint: " + detail);
                Assert.True(row.BeforeCursor.Flags == 1 && row.AfterCursor.Flags == 1 &&
                    row.BeforeCursor.Cursor == requestedCursor.ToInt64() && row.AfterCursor.Cursor == requestedCursor.ToInt64(), detail);
                Assert.True(row.BeforeCursor.Window == hwnd.ToInt64() && row.AfterCursor.Window == hwnd.ToInt64() &&
                    row.BeforeCursor.X == initial.Position.X && row.AfterCursor.X == initial.Position.X &&
                    row.BeforeCursor.Y == initial.Position.Y && row.AfterCursor.Y == initial.Position.Y, detail);
            }
            TestContext.Current.TestOutputHelper!.WriteLine("DXGI product first-frame cursor pixels: " + string.Join(",", firstFrames.Select(row => row.CursorPixels)));
            stage = "passed";
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new
                {
                    qpcFrequency = Stopwatch.Frequency, cursorSetQpc, fixtureReadyQpc, fixtureCursorPolls, fixtureBackgroundMisses, requestedCursor = requestedCursor.ToInt64(),
                    activeSession, stage, observations
                }), CancellationToken.None);
            }
            finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); }
        }
    });

    private static DesktopCursorObservation ObserveDesktopCursor()
    {
        var cursor = ReadRecordingCursor();
        return new(Stopwatch.GetTimestamp(), cursor.Flags, cursor.Cursor.ToInt64(), cursor.Position.X, cursor.Position.Y,
            CursorWindowFromPoint(cursor.Position).ToInt64());
    }

    private sealed record DesktopCursorObservation(long Qpc, uint Flags, long Cursor, int X, int Y, long Window);
    private static RecordingBackgroundSample SampleRecordingBackground(ReadOnlySpan<byte> pixels)
    {
        // This point is inside the known 320×200 fixture and outside the cursor box.
        const int x = 16, y = 16, fixtureWidth = 320;
        int offset = (y * fixtureWidth + x) * 4;
        return new(x, y, pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    private readonly record struct RecordingBackgroundSample(int X, int Y, byte Blue, byte Green, byte Red, byte Alpha);
    private sealed record DesktopFirstFrameObservation(int Session, int Frame, long BeforeCreateQpc, long AfterCreateQpc,
        long ReceivedQpc, long TimestampTicks, int CursorPixels, int OutsidePixels, string Hash,
        DesktopCursorObservation BeforeCursor, DesktopCursorObservation AfterCursor, DesktopFrameDiagnostic? Native)
    {
        public RecordingBackgroundSample BackgroundSample { get; init; }
    }

    [Fact]
    public Task DesktopRegionAnimatedCursorSurvivesRecordedPngGifAndMp4() => RecordAnimatedCursorWithExports(region: true, covered: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WindowAnimatedCursorPreservesOwnPixelsAndExportsEvenWhenPartlyCovered(bool covered) =>
        RecordAnimatedCursorWithExports(region: false, covered);

    private static Task RecordAnimatedCursorWithExports(bool region, bool covered) => OnSta(async () =>
    {
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary pointer is required for the owned desktop fixture.");
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = Cursors.Wait;
        RecordingWindow? controls = null; Window? cover = null; nint restored = 0;
        var captured = new List<byte[]>();
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            var target = region ? RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false) : Target(fixture);
            if (covered)
            {
                cover = Fixture(new PixelRect(bounds.Left + 16, bounds.Top + 16, 60, 40));
                cover.Background = Brushes.Lime; cover.Topmost = true; cover.Show();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(new WindowInteropHelper(cover).Handle,
                    CursorWindowFromPoint(new CursorPoint { X = bounds.Left + 30, Y = bounds.Top + 30 }));
            }
            controls = new RecordingWindow(root, target) { Left = bounds.Right + 40, Top = 20 };
            controls.Show(); await controls.PendingOperation;
            Descendants(controls).OfType<CheckBox>().Single(x => Equals(x.Content, "录入鼠标指针")).IsChecked = true;
            nint wait = RasterLoadCursor(0, 32514); restored = DuplicationSetCursor(wait);
            await Click(controls, "开始录制");
            var timeout = Stopwatch.StartNew();
            while (controls.CurrentStatus.FrameCount < 10 && controls.CurrentStatus.State == RecordingState.Recording && timeout.Elapsed < TimeSpan.FromSeconds(8))
            {
                VerifyCursorRemainsOverFixture(initial, hwnd);
                Assert.Equal(wait, ReadRecordingCursor().Cursor);
                await Task.Delay(30, TestContext.Current.CancellationToken);
            }
            Assert.True(controls.CurrentStatus.FrameCount >= 10, controls.CurrentStatus.ErrorCode);
            await controls.PendingOperation; await Click(controls, "停止录制");
            Assert.Equal(RecordingState.Recorded, controls.CurrentStatus.State);
            var recovered = RecordingJournal.Recover(root, controls.CurrentStatus.JobId!.Value);
            Assert.Equal(0, recovered.Frames[0].TimestampTicks);
            var pointerHashes = new HashSet<string>();
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_EVIDENCE");
            foreach (var frame in recovered.Frames)
            {
                using var stream = File.OpenRead(frame.Path);
                var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                Assert.Equal(320, decoded.PixelWidth); Assert.Equal(200, decoded.PixelHeight);
                byte[] pixels = new byte[320 * 200 * 4];
                new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 320 * 4, 0);
                captured.Add(pixels);
                var description = DescribeDesktopPointer(pixels);
                if (description.OutsidePixels != 0 || description.CursorPixels is < 16 or > 4096)
                {
                    if (!string.IsNullOrWhiteSpace(evidence))
                    {
                        Directory.CreateDirectory(evidence);
                        string badFrame = Path.Combine(evidence, $"animation-{target.Kind}-frame-{frame.Index}-{Guid.NewGuid():N}.png");
                        File.Copy(frame.Path, badFrame, overwrite: false);
                        TestContext.Current.TestOutputHelper!.WriteLine("First failed animation PNG: " + badFrame);
                    }

                    var detail = JsonSerializer.Serialize(new
                    {
                        target.Kind, frame.Index, frame.TimestampTicks, description.OutsidePixels,
                        description.CursorPixels, BackgroundSample = SampleRecordingBackground(pixels)
                    });
                    Assert.True(description.OutsidePixels == 0, "Unexpected non-cursor background in animation PNG: " + detail);
                    Assert.True(description.CursorPixels is >= 16 and <= 4096, "Unexpected cursor footprint in animation PNG: " + detail);
                }
                pointerHashes.Add(description.Hash);
            }
            Assert.True(pointerHashes.Count > 1, "The real wait cursor was frozen across the recording.");
            await VerifyRecordedCursorExportsAsync(controls, root, directory.Path, recovered, captured, region, phase: region ? 99 : covered ? 98 : 97, includeCursor: true);
            TestContext.Current.TestOutputHelper!.WriteLine($"Product animation: region={region};covered={covered};frames={captured.Count};" +
                $"distinctPointerFrames={pointerHashes.Count};firstTimestamp=0;GIF/MP4 checked frame-by-frame;owned background retained.");
        }
        finally
        {
            if (restored != 0) DuplicationSetCursor(restored);
            if (controls is not null) { controls.Close(); await controls.CleanupTask; }
            cover?.Close(); fixture.Close();
            foreach (byte[] pixels in captured) CryptographicOperations.ZeroMemory(pixels);
        }
    });
}
