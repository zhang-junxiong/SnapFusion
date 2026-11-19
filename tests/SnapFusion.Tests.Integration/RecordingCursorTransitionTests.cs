using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task WindowCursorCompositionRevalidatesStaticAndAnimatedCursorTransitions() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "transition.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: [(32, 32, 2, 3), (32, 32, 21, 17)]));
        nint animated = GeometryLoadImage(0, path, 2, 0, 0, 0x50), stationary = CreateRasterTestCursor(alpha: false); Assert.NotEqual(0, animated);
        using var animatedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(animated));
        using var stationaryWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(stationary));
        var fixture = FixtureAtCursor(initial); fixture.Cursor = stationaryWpf; fixture.Topmost = true; nint restored = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(stationary);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using var capture = new WindowCursorCapture(hwnd); var timeout = Stopwatch.StartNew(); long lastTime = 0;
                while (!capture.HasHandedOff && timeout.Elapsed < TimeSpan.FromSeconds(2))
                {
                    Captured? frame = capture.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                    Assert.True(frame.Timestamp > lastTime); lastTime = frame.Timestamp; CryptographicOperations.ZeroMemory(frame.Pixels);
                }
                Assert.True(capture.HasHandedOff);
                fixture.Dispatcher.Invoke(() => { fixture.Cursor = animatedWpf; DuplicationSetCursor(animated); });
                var seen = new HashSet<int>(); timeout.Restart();
                while (timeout.Elapsed < TimeSpan.FromSeconds(1))
                {
                    VerifyCursorRemainsOverFixture(initial, hwnd); Captured? frame = capture.TryRead();
                    if (frame is null) { Thread.Yield(); continue; }
                    try
                    {
                        Assert.True(frame.Timestamp > lastTime); lastTime = frame.Timestamp;
                        Assert.True(capture.UsesSoftwareCursorComposition); Assert.False(capture.HasHandedOff);
                        int orange = 0, blue = 0;
                        for (int p = 0; p < frame.Pixels.Length; p += 4)
                        {
                            if (frame.Pixels[p + 2] > 150 && frame.Pixels[p + 1] < 150 && frame.Pixels[p] < 50) orange++;
                            if (frame.Pixels[p + 2] < 50 && frame.Pixels[p + 1] > 130 && frame.Pixels[p] > 160) blue++;
                        }
                        Assert.True(Math.Max(orange, blue) >= 16); seen.Add(orange > blue ? 0 : 1);
                    }
                    finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                }
                Assert.Equal(2, seen.Count);
                fixture.Dispatcher.Invoke(() => { fixture.Cursor = stationaryWpf; DuplicationSetCursor(stationary); });
                Captured restoredFrame = Next(capture);
                try
                {
                    Assert.True(restoredFrame.Timestamp > lastTime); Assert.False(capture.UsesSoftwareCursorComposition); Assert.Equal(0, capture.CursorResourcePixelBytes);
                    using var reference = new CursorRasterPoc(320, 200); byte[] background = SolidRecordingBackground();
                    byte[] expected = reference.Draw(background, stationary, 160, 100, copyCursor: false);
                    try { AssertWindowInteriorEqual(expected, restoredFrame.Pixels); }
                    finally { CryptographicOperations.ZeroMemory(background); CryptographicOperations.ZeroMemory(expected); }
                }
                finally { CryptographicOperations.ZeroMemory(restoredFrame.Pixels); }
            }, TestContext.Current.CancellationToken);
        }
        finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(animated); RasterDestroyCursor(stationary); }
    });
}
