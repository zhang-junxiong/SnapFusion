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
    public Task FramedWindowCursorFirstFrameUsesVisibleBoundsAtActualMonitorDpi() => OnSta(async () =>
    {
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0,
            "This native test needs a visible stationary pointer; it does not move the pointer or change display settings.");
        nint cursor = CreateRasterTestCursor(alpha: false);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = new Window
        {
            Title = "SnapFusion owned framed recording fixture", Width = 640, Height = 420,
            WindowStyle = WindowStyle.SingleBorderWindow, ResizeMode = ResizeMode.CanResize,
            ShowActivated = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual,
            Background = new SolidColorBrush(Color.FromRgb(220, 40, 60)), Cursor = ownedWpf
        };
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_FRAMED_CURSOR_EVIDENCE");
        var observations = new List<object>();
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            uint dpi = RecordingGetDpiForWindow(hwnd); Assert.True(dpi >= 96);
            fixture.Width = 640 * 96d / dpi; fixture.Height = 420 * 96d / dpi;
            // The stationary pointer occupies different client positions. The window,
            // not the pointer, moves; the native title bar and resize border remain.
            var positions = new[] { (X: 160, Y: 140), (X: 240, Y: 200), (X: 355, Y: 180) };
            for (int session = 0; session < positions.Length; session++)
            {
                var position = positions[session];
                Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - position.X,
                    initial.Position.Y - position.Y, 640, 420, 0x14));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(120, TestContext.Current.CancellationToken);
                Assert.True(FramedCursorDwmFlush() >= 0);
                DuplicationSetCursor(cursor); VerifyCursorRemainsOverFixture(initial, hwnd);
                Assert.Equal(cursor, ReadRecordingCursor().Cursor);
                uint actualDpi = RecordingGetDpiForWindow(hwnd);
                int sample = session;
                await Task.Run(() =>
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                    nint previousDpi = SetThreadDpiAwarenessContext(-4);
                    Captured? clean = null, actual = null; byte[]? expected = null;
                    try
                    {
                        Assert.True(CursorGetWindowRect(hwnd, out var outer));
                        Assert.True(FramedCursorDwmBounds(hwnd, 9, out var visible, Marshal.SizeOf<CursorRect>()) >= 0);
                        Assert.Equal(640, outer.Right - outer.Left); Assert.Equal(420, outer.Bottom - outer.Top);
                        Assert.True(visible.Left >= outer.Left && visible.Top >= outer.Top &&
                            visible.Right <= outer.Right && visible.Bottom <= outer.Bottom);
                        Assert.True(visible.Left != outer.Left || visible.Top != outer.Top ||
                            visible.Right != outer.Right || visible.Bottom != outer.Bottom,
                            "The fixture must retain a real resize-frame inset; a borderless fixture cannot validate this coordinate path.");

                        using (var withoutCursor = new WgcCapture(hwnd, captureCursor: false)) clean = Next(withoutCursor);
                        VerifyCursorRemainsOverFixture(initial, hwnd); Assert.Equal(cursor, ReadRecordingCursor().Cursor);
                        using (var withCursor = new WindowCursorCapture(hwnd)) actual = Next(withCursor);
                        VerifyCursorRemainsOverFixture(initial, hwnd); Assert.Equal(cursor, ReadRecordingCursor().Cursor);

                        int visibleWidth = visible.Right - visible.Left, visibleHeight = visible.Bottom - visible.Top;
                        TestContext.Current.TestOutputHelper!.WriteLine($"framed-session={sample};dpi={actualDpi};" +
                            $"outer={outer.Left},{outer.Top},{outer.Right},{outer.Bottom};visible={visible.Left},{visible.Top},{visible.Right},{visible.Bottom};" +
                            $"off={clean.Width}x{clean.Height};actual-first={actual.Width}x{actual.Height};pointer={initial.Position.X},{initial.Position.Y}");
                        Assert.Equal(visibleWidth, clean.Width); Assert.Equal(visibleHeight, clean.Height);
                        Assert.Equal(clean.Width, actual.Width); Assert.Equal(clean.Height, actual.Height);
                        Assert.Equal(checked(clean.Width * clean.Height * 4), clean.Pixels.Length);
                        Assert.Equal(clean.Pixels.Length, actual.Pixels.Length);
                        int hotX = initial.Position.X - visible.Left, hotY = initial.Position.Y - visible.Top;
                        Assert.InRange(hotX, 40, visibleWidth - 40); Assert.InRange(hotY, 80, visibleHeight - 40);
                        using var reference = new CursorRasterPoc(clean.Width, clean.Height);
                        expected = reference.Draw(clean.Pixels, cursor, hotX, hotY, copyCursor: false);
                        int cursorPixels = 0, mismatches = 0; string? firstMismatch = null;
                        // Only the outer 8 px containing DWM's capture indication are
                        // excluded. Inspect title-bar and all remaining client pixels.
                        for (int y = 8; y < clean.Height - 8; y++) for (int x = 8; x < clean.Width - 8; x++)
                        {
                            int p = (y * clean.Width + x) * 4;
                            bool cursorChanged = false, differs = false;
                            for (int channel = 0; channel < 3; channel++)
                            {
                                cursorChanged |= Math.Abs(expected[p + channel] - clean.Pixels[p + channel]) > 1;
                                differs |= Math.Abs(expected[p + channel] - actual.Pixels[p + channel]) > 1;
                            }
                            if (cursorChanged) cursorPixels++;
                            if (differs) { mismatches++; firstMismatch ??= $"{x},{y}"; }
                        }
                        var observation = new
                        {
                            session = sample, dpi = actualDpi, scale = actualDpi / 96d,
                            outer = new[] { outer.Left, outer.Top, outer.Right, outer.Bottom },
                            visible = new[] { visible.Left, visible.Top, visible.Right, visible.Bottom },
                            clean.Width, clean.Height, hotX, hotY, cursorPixels, mismatches, firstMismatch,
                            cleanHash = Convert.ToHexString(SHA256.HashData(clean.Pixels)),
                            expectedHash = Convert.ToHexString(SHA256.HashData(expected)),
                            actualHash = Convert.ToHexString(SHA256.HashData(actual.Pixels))
                        };
                        observations.Add(observation);
                        TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(observation));
                        if (!string.IsNullOrWhiteSpace(evidence))
                        {
                            Directory.CreateDirectory(evidence);
                            Save("off", clean.Pixels); Save("expected", expected); Save("actual-first", actual.Pixels);
                            void Save(string name, byte[] pixels) => File.WriteAllBytes(Path.Combine(evidence, $"framed-{sample}-{name}.png"),
                                WicPngCodec.EncodeBgra(clean.Width, clean.Height, pixels, TestContext.Current.CancellationToken));
                        }
                        Assert.InRange(cursorPixels, 128, 1024);
                        Assert.True(mismatches == 0, $"Framed first cursor frame differs at {mismatches} pixels; first={firstMismatch}; dpi={actualDpi}; hotspot={hotX},{hotY}.");
                    }
                    finally
                    {
                        if (clean is not null) CryptographicOperations.ZeroMemory(clean.Pixels);
                        if (actual is not null) CryptographicOperations.ZeroMemory(actual.Pixels);
                        if (expected is not null) CryptographicOperations.ZeroMemory(expected);
                        SetThreadDpiAwarenessContext(previousDpi);
                    }
                }, TestContext.Current.CancellationToken);
            }
            Assert.Equal(3, observations.Count);
        }
        finally
        {
            fixture.Close(); DuplicationSetCursor(initial.Cursor); RasterDestroyCursor(cursor);
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(evidence);
                await File.WriteAllTextAsync(Path.Combine(evidence, "framed-observations.json"), JsonSerializer.Serialize(new
                { observations, scope = "Standard WPF title bar and resize frame, actual monitor DPI, independently rasterized static cursor over WGC cursor-off content. Window moved beneath an unmoved pointer; no global input or display-setting changes." },
                    new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            }
        }
    });

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute", ExactSpelling = true)]
    private static extern int FramedCursorDwmBounds(nint window, uint attribute, out CursorRect bounds, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmFlush", ExactSpelling = true)]
    private static extern int FramedCursorDwmFlush();
}
