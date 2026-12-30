using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Png;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task WindowCursorCompositionDoesNotVerifyAnInvisibleSameColorPointer() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        nint cursor = RasterCreateCursor(0, 2, 3, 32, 32, new byte[128], new byte[128]); Assert.NotEqual(0, cursor);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Background = Brushes.Black; fixture.Cursor = ownedWpf; fixture.Topmost = true; nint restored = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using (var stopped = new WindowCursorCapture(hwnd))
                {
                    Captured first = Next(stopped);
                    try { Assert.False(stopped.HasHandedOff); }
                    finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                    stopped.Dispose(); Assert.Equal(0, stopped.BufferedPixelBytes);
                }
                using var capture = new WindowCursorCapture(hwnd); Captured black = Next(capture);
                try { Assert.False(capture.HasHandedOff); }
                finally { CryptographicOperations.ZeroMemory(black.Pixels); }
                var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromMilliseconds(100))
                {
                    Captured? stillBlack = capture.TryRead(); Assert.False(capture.HasHandedOff);
                    if (stillBlack is not null) CryptographicOperations.ZeroMemory(stillBlack.Pixels); else Thread.Yield();
                }
                Assert.Equal(0,capture.CursorRefreshCount);
                fixture.Dispatcher.Invoke(() => fixture.Background = Brushes.White); Assert.Equal(0, CompositionDwmFlush());
                wait.Restart(); bool sawWhite = false;
                while (wait.Elapsed < TimeSpan.FromSeconds(2))
                {
                    Captured? frame = capture.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                    try
                    {
                        if (frame.Pixels[(10 * 320 + 10) * 4] < 254) continue;
                        byte[] background = SolidRecordingBackground(Colors.White); using var reference = new CursorRasterPoc(320, 200);
                        byte[] expected = reference.Draw(background, cursor, 160, 100, copyCursor: false);
                        try { AssertWindowInteriorEqual(expected, frame.Pixels); }
                        finally { CryptographicOperations.ZeroMemory(background); CryptographicOperations.ZeroMemory(expected); }
                        sawWhite = true; if (capture.HasHandedOff) break;
                    }
                    finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                }
                Assert.True(sawWhite,"The owned WGC stream did not supply the white background within two seconds.");
                if (!capture.HasHandedOff)
                {
                    T Field<T>(string name)=>(T)typeof(WindowCursorCapture).GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(capture)!;
                    long newest(string name)=>Field<List<Captured>>(name).LastOrDefault()?.Timestamp??0;
                    Assert.Fail($"Visible pointer not verified on white. clean={newest("cleanFrames")}, observer={newest("observedFrames")}, " +
                        $"last={Field<long>("lastTimestamp")}, scene={Field<long>("emittedContentTime")}, epoch={Field<long>("observerEpoch")}, " +
                        $"refreshes={Field<int>("refreshes")}, disabled={Field<bool>("observerDisabled")}");
                }
            }, TestContext.Current.CancellationToken);
        }
        finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WindowCursorCompositionKeepsLongAnimationHoldsWithoutAFalseTimeout(bool variableGeometry) => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "slow.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor(jiffiesPerStep: 600,
            geometry: variableGeometry ? [(32, 32, 2, 3), (32, 32, 21, 17)] : null));
        nint cursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, cursor);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = ownedWpf; nint restored = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using var capture = new WindowCursorCapture(hwnd); Captured first = Next(capture);
                try { Assert.Equal(!variableGeometry, capture.HasHandedOff); Assert.Equal(variableGeometry, capture.UsesSoftwareCursorComposition); Assert.InRange(CountCursorPixels(first.Pixels), 16, 4096); }
                finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                var duration = Stopwatch.StartNew();
                while (duration.Elapsed < TimeSpan.FromMilliseconds(2200))
                {
                    TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); Captured? frame = capture.TryRead();
                    if (frame is not null) CryptographicOperations.ZeroMemory(frame.Pixels); else Thread.Yield();
                }
                Assert.Equal(!variableGeometry, capture.HasHandedOff);
                if (variableGeometry)
                {
                    Assert.True(capture.UsesSoftwareCursorComposition);
                    Assert.InRange(capture.BufferedPixelBytes, 0, 128 * 1024 * 1024);
                    Assert.InRange(capture.CursorResourcePixelBytes, 1, AnimatedCursorFrames.MaximumPixelBytes);
                }
                else Assert.Equal(0, capture.BufferedPixelBytes);
            }, TestContext.Current.CancellationToken);
        }
        finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor); }
    });

    [Fact]
    public Task WindowCursorCompositionPreservesColdFirstFramesMovementAndOcclusion() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        nint cursor = CreateRasterTestCursor(alpha: false), restored = 0;
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = ownedWpf; Window? cover = null;
        string evidence = Path.Combine(Environment.GetEnvironmentVariable("SNAPFUSION_WINDOW_CURSOR_COMPOSITION_EVIDENCE") ??
            Path.Combine(Path.GetTempPath(), "SnapFusion-window-cursor-evidence"), "movement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence); var observations = new List<object>(); var boundaries = new List<object>();
        string stage = "cold"; string? failure = null;
        TestContext.Current.TestOutputHelper!.WriteLine("Window cursor movement evidence: " + evidence);
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                for (int session = 0; session < 8; session++)
                {
                    VerifyCursorRemainsOverFixture(initial, hwnd);
                    using var capture = new WindowCursorCapture(hwnd);
                    Captured first = Next(capture);
                    try { Save(first, $"cold-{session:D2}", capture); Assert.InRange(CountCursorPixels(first.Pixels), 16, 4096); }
                    finally { CryptographicOperations.ZeroMemory(first.Pixels); }
                }
                using var moving = new WindowCursorCapture(hwnd); Captured before = Next(moving);
                long lastMovingTimestamp = before.Timestamp;
                try
                {
                    Save(before, "before-move", moving); stage = "move";
                    long moveRequested = RawCursorQpcTicks(); Color movedColor = Color.FromRgb(210, 50, 70);
                    fixture.Dispatcher.Invoke(() =>
                    {
                        Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 128, initial.Position.Y - 100, 320, 200, 0x14));
                        fixture.Background = new SolidColorBrush(movedColor);
                    });
                    Assert.Equal(0, CompositionDwmFlush()); boundaries.Add(new { phase = stage, requestedTicks = moveRequested, flushedTicks = RawCursorQpcTicks() });
                    Captured after = NextVersion(movedColor, stage, moveRequested);
                    try
                    {
                        byte[] background = SolidRecordingBackground(movedColor); using var renderer = new CursorRasterPoc(320, 200);
                        byte[] expected = renderer.Draw(background, cursor, 128, 100, copyCursor: false);
                        try { AssertWindowInteriorEqual(expected, after.Pixels); Assert.False(before.Pixels.SequenceEqual(after.Pixels)); }
                        finally { CryptographicOperations.ZeroMemory(background); CryptographicOperations.ZeroMemory(expected); }
                    }
                    finally { CryptographicOperations.ZeroMemory(after.Pixels); }
                    stage = "occlusion"; long coverRequested = RawCursorQpcTicks(); Color coveredColor = Color.FromRgb(200, 60, 80);
                    fixture.Dispatcher.Invoke(() =>
                    {
                        cover = new Window { Width = 80, Height = 80, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                            ShowActivated = false, Topmost = true, Background = Brushes.Blue, Cursor = ownedWpf };
                        cover.Show(); nint covering = new WindowInteropHelper(cover).Handle;
                        Assert.True(CursorSetWindowPos(covering, -1, initial.Position.X - 40, initial.Position.Y - 40, 80, 80, 0x10));
                        Assert.Equal(covering, CursorWindowFromPoint(ReadRecordingCursor().Position));
                        fixture.Background = new SolidColorBrush(coveredColor);
                    });
                    Assert.Equal(0, CompositionDwmFlush()); boundaries.Add(new { phase = stage, requestedTicks = coverRequested, flushedTicks = RawCursorQpcTicks() });
                    Captured obscured = NextVersion(coveredColor, stage, coverRequested);
                    try
                    {
                        byte[] expected = SolidRecordingBackground(coveredColor);
                        try { AssertWindowInteriorEqual(expected, obscured.Pixels); }
                        finally { CryptographicOperations.ZeroMemory(expected); }
                    }
                    finally { CryptographicOperations.ZeroMemory(obscured.Pixels); }
                    stage = "uncovered"; long uncoveredRequested = RawCursorQpcTicks(); Color uncoveredColor = Color.FromRgb(180, 70, 90);
                    fixture.Dispatcher.Invoke(() =>
                    {
                        cover!.Close(); cover = null; Assert.Equal(hwnd, CursorWindowFromPoint(ReadRecordingCursor().Position));
                        fixture.Background = new SolidColorBrush(uncoveredColor);
                    });
                    Assert.Equal(0, CompositionDwmFlush()); boundaries.Add(new { phase = stage, requestedTicks = uncoveredRequested, flushedTicks = RawCursorQpcTicks() });
                    Captured uncovered = NextVersion(uncoveredColor, stage, uncoveredRequested);
                    try
                    {
                        byte[] background = SolidRecordingBackground(uncoveredColor); using var renderer = new CursorRasterPoc(320, 200);
                        byte[] expected = renderer.Draw(background, cursor, 128, 100, copyCursor: false);
                        try { AssertWindowInteriorEqual(expected, uncovered.Pixels); }
                        finally { CryptographicOperations.ZeroMemory(background); CryptographicOperations.ZeroMemory(expected); }
                    }
                    finally { CryptographicOperations.ZeroMemory(uncovered.Pixels); }
                    stage = "outside"; long outsideRequested = RawCursorQpcTicks(); Color outsideColor = Color.FromRgb(160, 80, 100);
                    fixture.Dispatcher.Invoke(() =>
                    {
                        Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 360, initial.Position.Y - 100, 320, 200, 0x14));
                        Assert.NotEqual(hwnd, CursorWindowFromPoint(ReadRecordingCursor().Position));
                        fixture.Background = new SolidColorBrush(outsideColor);
                    });
                    Assert.Equal(0, CompositionDwmFlush()); boundaries.Add(new { phase = stage, requestedTicks = outsideRequested, flushedTicks = RawCursorQpcTicks() });
                    Captured outside = NextVersion(outsideColor, stage, outsideRequested);
                    try
                    {
                        byte[] expected = SolidRecordingBackground(outsideColor);
                        try { AssertWindowInteriorEqual(expected, outside.Pixels); }
                        finally { CryptographicOperations.ZeroMemory(expected); }
                    }
                    finally { CryptographicOperations.ZeroMemory(outside.Pixels); }

                    Captured NextVersion(Color marker, string phase, long requested)
                    {
                        var timeout = Stopwatch.StartNew();
                        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
                        {
                            TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); Captured? frame = moving.TryRead();
                            if (frame is null) { Thread.Yield(); continue; }
                            Save(frame, phase, moving); int sample = (10 * 320 + 10) * 4;
                            Assert.True(frame.Timestamp > lastMovingTimestamp); lastMovingTimestamp = frame.Timestamp;
                            bool newScene = Math.Abs(frame.Pixels[sample] - marker.B) <= 1 &&
                                Math.Abs(frame.Pixels[sample + 1] - marker.G) <= 1 && Math.Abs(frame.Pixels[sample + 2] - marker.R) <= 1;
                            if (newScene)
                            {
                                Assert.True(frame.Timestamp >= requested, "The independent scene marker predates its window update.");
                                return frame;
                            }
                            CryptographicOperations.ZeroMemory(frame.Pixels);
                        }
                        throw new TimeoutException("No frame of the independently marked " + phase + " scene arrived.");
                    }
                }
                finally { CryptographicOperations.ZeroMemory(before.Pixels); }

                void Save(Captured frame, string phase, WindowCursorCapture capture)
                {
                    string filename = $"{observations.Count:D3}-{phase}.png";
                    File.WriteAllBytes(Path.Combine(evidence, filename), WicPngCodec.EncodeBgra(frame.Width, frame.Height, frame.Pixels));
                    CursorGetWindowRect(hwnd, out var rectangle); var pointer = ReadRecordingCursor(); int p = (10 * 320 + 10) * 4;
                    observations.Add(new { phase, filename, frame.Timestamp, receivedTicks = RawCursorQpcTicks(), capture.HasHandedOff,
                        pointer = new { pointer.Flags, handle = pointer.Cursor.ToInt64(), pointer.Position.X, pointer.Position.Y,
                            owner = CursorWindowFromPoint(pointer.Position).ToInt64() },
                        window = new { rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom },
                        marker = new { B = frame.Pixels[p], G = frame.Pixels[p + 1], R = frame.Pixels[p + 2] } });
                }
            }, TestContext.Current.CancellationToken);
            stage = "passed";
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            try { await File.WriteAllTextAsync(Path.Combine(evidence, "frames.json"), JsonSerializer.Serialize(new { stage, failure, boundaries, observations }), CancellationToken.None); }
            finally { cover?.Close(); if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor); }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WindowCursorCompositionPreservesRealAnimationWithStaticOrChangingContent(bool changingBackground) => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "two-frame.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor()); nint cursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, cursor);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Topmost = true; fixture.Cursor = ownedWpf; nint restored = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(19) }; int backgroundStep = 0;
        timer.Tick += (_, _) => { backgroundStep++; fixture.Background = new SolidColorBrush(Color.FromRgb((byte)(20 + backgroundStep % 200), 70, 90)); };
        var steps = new HashSet<int>(); int frames = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            if (changingBackground) timer.Start();
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using var capture = new WindowCursorCapture(hwnd); using var reference = new CursorRasterPoc(320, 200);
                var duration = Stopwatch.StartNew(); long lastTimestamp = 0;
                while (duration.Elapsed < TimeSpan.FromSeconds(2))
                {
                    VerifyCursorRemainsOverFixture(initial, hwnd);
                    Captured? frame = capture.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                    byte[] background = new byte[frame.Pixels.Length];
                    try
                    {
                        Assert.True(frame.Timestamp > lastTimestamp); lastTimestamp = frame.Timestamp;
                        Assert.True(capture.HasHandedOff);
                        Assert.InRange(capture.FirstAnimationObservationDelayTicks, 0, WindowCursorCapture.MaximumFirstAnimationObservationTicks);
                        Assert.InRange(capture.BufferedPixelBytes, 0, 320 * 200 * 4);
                        int sample = (10 * 320 + 10) * 4;
                        for (int p = 0; p < background.Length; p += 4)
                        { frame.Pixels.AsSpan(sample, 3).CopyTo(background.AsSpan(p)); background[p + 3] = 255; }
                        int matched = -1;
                        for (uint step = 0; step < 2; step++)
                        {
                            byte[] candidate = reference.Draw(background, cursor, 160, 100, step, copyCursor: false);
                            try { if (WindowInteriorEquals(candidate, frame.Pixels)) { matched = (int)step; break; } }
                            finally { CryptographicOperations.ZeroMemory(candidate); }
                        }
                        Assert.True(matched >= 0, "Recorded cursor was not a real resource animation frame, or unrelated window pixels changed.");
                        steps.Add(matched); frames++;
                    }
                    finally { CryptographicOperations.ZeroMemory(background); CryptographicOperations.ZeroMemory(frame.Pixels); }
                }
            }, TestContext.Current.CancellationToken);
            Assert.True(frames >= 3); Assert.Equal(2, steps.Count);
            TestContext.Current.TestOutputHelper!.WriteLine($"Window cursor composition: changingBackground={changingBackground};frames={frames};realAnimationSteps={steps.Count}");
        }
        finally { timer.Stop(); if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor); }
    });

    private static Captured Next(IRecordingCapture capture)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); Captured? frame = capture.TryRead();
            if (frame is not null) return frame; Thread.Yield();
        }
        throw new TimeoutException("The owned cursor capture did not produce a frame.");
    }

    private static byte[] SolidRecordingBackground(Color? color = null)
    {
        Color value = color ?? Color.FromRgb(220, 40, 60);
        byte[] pixels = new byte[320 * 200 * 4];
        for (int p = 0; p < pixels.Length; p += 4) { pixels[p] = value.B; pixels[p + 1] = value.G; pixels[p + 2] = value.R; pixels[p + 3] = 255; }
        return pixels;
    }

    private static void AssertWindowInteriorEqual(byte[] expected, byte[] actual) => Assert.True(WindowInteriorEquals(expected, actual));

    private static bool WindowInteriorEquals(byte[] expected, byte[] actual)
    {
        for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
        {
            int p = (y * 320 + x) * 4;
            for (int c = 0; c < 3; c++) if (Math.Abs(expected[p + c] - actual[p + c]) > 1) return false;
        }
        return true;
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmFlush", ExactSpelling = true)] private static extern int CompositionDwmFlush();
}
