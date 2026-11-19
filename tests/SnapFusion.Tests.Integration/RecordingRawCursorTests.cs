using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Interop;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [Trait("Category", "NativeWgcDiagnostic")]
    [InlineData(false)]
    [InlineData(true)]
    public Task RawWgcCursorFramesSurviveWindowRegionAndSessionSwitches(bool disableTransitions) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_STARTUP_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Opt-in native WGC diagnostic with known startup failures: set SNAPFUSION_CURSOR_STARTUP_EVIDENCE to a fresh evidence directory. See ADR-0076.");
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary cursor is required; no pointer input is synthesized.");
        var frames = new List<RawCursorFrame>(); var observations = new List<RawCursorObservation>();
        var sessions = new List<RawCursorSession>();
        string? folder = string.IsNullOrWhiteSpace(evidence) ? null : Path.Combine(evidence, disableTransitions ? "transitions-disabled" : "transitions-default");
        if (folder is not null) { Assert.False(Directory.Exists(folder)); Directory.CreateDirectory(folder); }
        var fixture = Fixture(); fixture.Topmost = true; CaptureWindowTransitions? transitions = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            if (disableTransitions) transitions = CaptureWindowTransitions.Disable(fixture);
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Task.Delay(200, budget.Token);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds)); VerifyCursorRemainsOverFixture(initial, hwnd);
            var regionTarget = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException("WGC cursor capture requires Windows 10 2004 or later.");
                var sweep = Stopwatch.StartNew();
                for (int session = 0; session < 24; session++)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    bool region = session % 4 >= 2, enabled = session % 2 == 1;
                    long beforeCreate = RawCursorQpcTicks();
                    using var capture = new WgcCapture(region ? (nint)regionTarget.Handle : hwnd, enabled, region);
                    long afterCreate = RawCursorQpcTicks();
                    bool reportedEnabled = ReadRawCursorCaptureFlag(capture);
                    sessions.Add(new(session, region, enabled, reportedEnabled, beforeCreate, afterCreate));
                    var elapsed = Stopwatch.StartNew(); double firstFrameAt = -1, nextObservation = 0; int frameIndex = 0;
                    while (firstFrameAt < 0 ? elapsed.Elapsed < TimeSpan.FromSeconds(5) : elapsed.Elapsed.TotalMilliseconds - firstFrameAt < 500)
                    {
                        budget.Token.ThrowIfCancellationRequested();
                        var cursor = ReadRecordingCursor();
                        bool unmoved = cursor.Position.X == initial.Position.X && cursor.Position.Y == initial.Position.Y;
                        bool overFixture = CursorWindowFromPoint(cursor.Position) == hwnd;
                        if (elapsed.Elapsed.TotalMilliseconds >= nextObservation)
                        {
                            observations.Add(new(session, sweep.Elapsed.TotalMilliseconds, elapsed.Elapsed.TotalMilliseconds,
                                cursor.Flags, cursor.Cursor.ToInt64(), unmoved, overFixture));
                            nextObservation += 20;
                        }
                        Captured? raw = capture.TryRead();
                        if (raw is null) { Thread.Sleep(2); continue; }
                        byte[]? pixels = null;
                        try
                        {
                            double receivedMs = elapsed.Elapsed.TotalMilliseconds;
                            if (firstFrameAt < 0) firstFrameAt = receivedMs;
                            pixels = FrameTransform.CropResize(raw.Pixels, raw.Width, raw.Height,
                                region ? regionTarget.Left - regionTarget.MonitorLeft : 0,
                                region ? regionTarget.Top - regionTarget.MonitorTop : 0, 320, 200, 320, 200);
                            int cursorPixels = 0, outsidePixels = 0; string? firstOutside = null;
                            for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                            {
                                int p = (y * 320 + x) * 4;
                                if (Math.Abs(pixels[p] - 60) <= 1 && Math.Abs(pixels[p+1] - 40) <= 1 && Math.Abs(pixels[p+2] - 220) <= 1) continue;
                                if (x >= 112 && x < 208 && y >= 52 && y < 148) cursorPixels++;
                                else { outsidePixels++; firstOutside ??= $"{x},{y}:{pixels[p]},{pixels[p+1]},{pixels[p+2]},{pixels[p+3]}"; }
                            }
                            frames.Add(new(session, region, enabled, frameIndex, receivedMs, raw.Timestamp, cursorPixels, outsidePixels,
                                firstOutside, cursor.Flags, cursor.Cursor.ToInt64(), unmoved, overFixture,
                                (raw.Timestamp - beforeCreate) / 10000d, (raw.Timestamp - afterCreate) / 10000d));
                            if (folder is not null)
                                File.WriteAllBytes(Path.Combine(folder, $"session-{session:D2}-frame-{frameIndex:D3}.png"), WicPngCodec.EncodeBgra(320, 200, pixels, budget.Token));
                            frameIndex++;
                        }
                        finally { CryptographicOperations.ZeroMemory(raw.Pixels); if (pixels is not null) CryptographicOperations.ZeroMemory(pixels); }
                    }
                    Assert.True(frameIndex > 0, $"No native frame in session {session}.");
                }
            }, budget.Token);
            Assert.All(sessions, session => Assert.Equal(session.Enabled, session.ReportedEnabled));
            Assert.All(observations, observation => Assert.True(observation.Unmoved && observation.OverFixture && observation.Flags == 1));
            foreach (var frame in frames)
            {
                Assert.True(frame.OutsidePixels == 0, JsonSerializer.Serialize(frame));
                Assert.True(frame.Enabled ? frame.CursorPixels is >= 16 and <= 4096 : frame.CursorPixels == 0, JsonSerializer.Serialize(frame));
            }
            TestContext.Current.TestOutputHelper!.WriteLine($"rawCursor transitionsDisabled={disableTransitions};sessions=24;frames={frames.Count};missingEnabled={frames.Count(x => x.Enabled && x.CursorPixels < 16)};unexpectedBackground={frames.Count(x => x.OutsidePixels != 0)}");
        }
        finally
        {
            try
            {
                if (folder is not null)
                    await File.WriteAllTextAsync(Path.Combine(folder, "observations.json"), JsonSerializer.Serialize(new { disableTransitions, sessions, frames, observations }), CancellationToken.None);
            }
            finally { transitions?.Dispose(); fixture.Close(); }
        }
    });

    [Fact]
    [Trait("Category", "NativeWgcDiagnostic")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
    public Task CursorFlagToggleExperimentCanPrimeTheFirstFrame() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_TOGGLE_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Opt-in native WGC experiment: set SNAPFUSION_CURSOR_TOGGLE_EVIDENCE. See ADR-0076/0078.");
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary cursor is required; no pointer input is synthesized.");
        var fixture = Fixture(); fixture.Topmost = true;
        var results = new List<object>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Task.Delay(200, budget.Token);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds)); VerifyCursorRemainsOverFixture(initial, hwnd);
            await Task.Run(() =>
            {
                for (int session = 0; session < 10; session++)
                {
                    foreach (string variant in new[] { "baseline", "toggle" })
                    {
                        budget.Token.ThrowIfCancellationRequested();
                        using var capture = new WgcCapture(hwnd, true, false);
                        if (variant == "toggle")
                        {
                            SetRawCursorCaptureFlag(capture, false);
                            SetRawCursorCaptureFlag(capture, true);
                        }
                        Captured? raw = null; var elapsed = Stopwatch.StartNew();
                        while (raw is null && elapsed.Elapsed < TimeSpan.FromSeconds(3))
                        {
                            budget.Token.ThrowIfCancellationRequested();
                            raw = capture.TryRead();
                            if (raw is null) Thread.Sleep(2);
                        }
                        Assert.NotNull(raw);
                        byte[] pixels = FrameTransform.CropResize(raw!.Pixels, raw.Width, raw.Height, 0, 0, 320, 200, 320, 200);
                        int cursorPixels = 0;
                        for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                        {
                            int p = (y * 320 + x) * 4;
                            if (Math.Abs(pixels[p] - 60) <= 1 && Math.Abs(pixels[p + 1] - 40) <= 1 && Math.Abs(pixels[p + 2] - 220) <= 1) continue;
                            if (x >= 112 && x < 208 && y >= 52 && y < 148) cursorPixels++;
                        }
                        results.Add(new { session, variant, raw.Width, raw.Height, raw.Timestamp, cursorPixels });
                    }
                }
            }, budget.Token);
            int baselineMissing = results.Count(item => (string)item.GetType().GetProperty("variant")!.GetValue(item)! == "baseline" &&
                (int)item.GetType().GetProperty("cursorPixels")!.GetValue(item)! < 16);
            int toggleMissing = results.Count(item => (string)item.GetType().GetProperty("variant")!.GetValue(item)! == "toggle" &&
                (int)item.GetType().GetProperty("cursorPixels")!.GetValue(item)! < 16);
            Directory.CreateDirectory(evidence!);
            await File.WriteAllTextAsync(Path.Combine(evidence!, "toggle-experiment.json"),
                JsonSerializer.Serialize(new { baselineMissing, toggleMissing, results }), CancellationToken.None);
            TestContext.Current.TestOutputHelper!.WriteLine($"baselineMissing={baselineMissing};toggleMissing={toggleMissing};sessions=10");
            Assert.Equal(0, toggleMissing);
        }
        finally { fixture.Close(); }
    });

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
    private static void SetRawCursorCaptureFlag(WgcCapture capture, bool enabled)
    {
        nint session = (nint)typeof(WgcCapture).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(capture)!;
        Guid iid = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(session, in iid, out nint session2));
        try
        {
            nint method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(session2), 7 * nint.Size);
            var setter = Marshal.GetDelegateForFunctionPointer<RawCursorFlagSetter>(method);
            Marshal.ThrowExceptionForHR(setter(session2, enabled ? (byte)1 : (byte)0));
        }
        finally { Marshal.Release(session2); }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RawCursorFlagSetter(nint session, byte enabled);

    private static long RawCursorQpcTicks() => (long)((decimal)Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency);

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
    private static bool ReadRawCursorCaptureFlag(WgcCapture capture)
    {
        nint session = (nint)typeof(WgcCapture).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(capture)!;
        Guid iid = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(session, in iid, out nint session2));
        try
        {
            nint method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(session2), 6 * nint.Size);
            var getter = Marshal.GetDelegateForFunctionPointer<RawCursorFlagGetter>(method);
            Marshal.ThrowExceptionForHR(getter(session2, out byte enabled)); return enabled != 0;
        }
        finally { Marshal.Release(session2); }
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RawCursorFlagGetter(nint session, out byte enabled);
    private sealed record RawCursorSession(int Session, bool Region, bool Enabled, bool ReportedEnabled, long BeforeCreate, long AfterCreate);
    private sealed record RawCursorObservation(int Session, double SweepMs, double SessionMs, uint Flags, long Cursor, bool Unmoved, bool OverFixture);
    private sealed record RawCursorFrame(int Session, bool Region, bool Enabled, int Frame, double ReceivedMs, long NativeTimestamp,
        int CursorPixels, int OutsidePixels, string? FirstOutside, uint Flags, long Cursor, bool Unmoved, bool OverFixture,
        double NativeAfterCreateBeginMs, double NativeAfterCreateEndMs);
}
