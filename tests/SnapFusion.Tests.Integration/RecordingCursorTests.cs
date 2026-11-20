using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Recording.Journal;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CursorOptionChangesOnlyCursorPixelsInActualRecording(bool region) => OnSta(async () =>
    {
        var cursor = ReadRecordingCursor();
        Assert.SkipWhen(cursor.Flags != 1 || cursor.Cursor == 0, "A visible stationary desktop cursor is required; no pointer input is synthesized.");
        using var directory = new TestDirectory(); string root = Path.Combine(directory.Path, "jobs");
        var fixture = FixtureAtCursor(cursor); fixture.Topmost = true; fixture.Show();
        nint hwnd = new WindowInteropHelper(fixture).Handle;
        RecordingWindow? controls = null;
        try
        {
            Assert.True(CursorSetWindowPos(hwnd, 0, cursor.Position.X - 160, cursor.Position.Y - 100, 320, 200, 0x14));
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            Assert.Equal(320, bounds.Right - bounds.Left); Assert.Equal(200, bounds.Bottom - bounds.Top);
            VerifyCursorRemainsOverFixture(cursor, hwnd);
            var target = region ? RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false)
                : new RecordingTarget(RecordingTargetKind.Window, hwnd, (uint)Environment.ProcessId, bounds.Left, bounds.Top, 320, 200);
            controls = new RecordingWindow(root, target) { Left = bounds.Right + 40, Top = 20 };
            controls.Show(); await controls.PendingOperation;
            var checkbox = Descendants(controls).OfType<CheckBox>().Single(x => Equals(x.Content, "录入鼠标指针"));
            byte[]? firstDisabled = null;
            for (int phase = 0; phase < 3; phase++)
            {
                bool enabled = phase == 1; checkbox.IsChecked = enabled;
                VerifyCursorRemainsOverFixture(cursor, hwnd);
                await Click(controls, "开始录制");
                var timeout = Stopwatch.StartNew();
                while (controls.CurrentStatus.FrameCount < 3 && controls.CurrentStatus.State == RecordingState.Recording && timeout.Elapsed < TimeSpan.FromSeconds(8))
                {
                    VerifyCursorRemainsOverFixture(cursor, hwnd);
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                }
                Assert.True(controls.CurrentStatus.FrameCount >= 3, controls.CurrentStatus.ErrorCode);
                await controls.PendingOperation; // Wait for the status poll to re-enable the stop button.
                await Click(controls, "停止录制");
                Assert.Equal(RecordingState.Recorded, controls.CurrentStatus.State);
                VerifyCursorRemainsOverFixture(cursor, hwnd);
                var recorded = RecordingJournal.Recover(root, controls.CurrentStatus.JobId!.Value);
                Assert.True(recorded.Stopped); Assert.True(recorded.Frames.Count >= 3);
                int checkedFrames = 0, minChanged = int.MaxValue, maxChanged = 0;
                var capturedFrames = new List<byte[]>();
                foreach (var frame in recorded.Frames)
                {
                    using var stream = File.OpenRead(frame.Path);
                    var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                    Assert.Equal(320, decoded.PixelWidth); Assert.Equal(200, decoded.PixelHeight);
                    var bgra = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
                    byte[] pixels = new byte[320 * 200 * 4]; bgra.CopyPixels(pixels, 320 * 4, 0);
                    string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_EVIDENCE");
                    if (!string.IsNullOrWhiteSpace(evidence))
                    {
                        Directory.CreateDirectory(evidence);
                        File.Copy(frame.Path, Path.Combine(evidence, $"{(region ? "region" : "window")}-phase-{phase}-frame-{checkedFrames}.png"), false);
                    }
                    int changed = 0;
                    // Ignore only the outer capture border; inspect every remaining pixel.
                    for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                    {
                        int i = (y * 320 + x) * 4;
                        bool differs = Math.Abs(pixels[i] - 60) > 1 || Math.Abs(pixels[i + 1] - 40) > 1 || Math.Abs(pixels[i + 2] - 220) > 1;
                        if (!differs) continue;
                        changed++;
                        Assert.True(enabled && x >= 112 && x < 208 && y >= 52 && y < 148,
                            $"Unexpected pixel at ({x},{y}), target={target.Kind}, phase={phase}, frame={frame.Index}, enabled={enabled}, " +
                            $"BGRA={pixels[i]},{pixels[i+1]},{pixels[i+2]},{pixels[i+3]}");
                    }
                    if (enabled && changed is < 16 or > 4096)
                    {
                        var observed = ReadRecordingCursor();
                        TestContext.Current.TestOutputHelper!.WriteLine($"cursorMismatch region={region};phase={phase};frame={frame.Index};changedPixels={changed};flags={observed.Flags};cursor={observed.Cursor};initialCursor={cursor.Cursor};pointerUnmoved={observed.Position.X == cursor.Position.X && observed.Position.Y == cursor.Position.Y};overFixture={CursorWindowFromPoint(observed.Position) == hwnd}");
                    }
                    if (enabled) Assert.InRange(changed, 16, 4096); else Assert.Equal(0, changed);
                    if (phase == 0) firstDisabled ??= pixels;
                    if (phase == 2) Assert.Equal(firstDisabled, pixels);
                    minChanged = Math.Min(minChanged, changed); maxChanged = Math.Max(maxChanged, changed); checkedFrames++;
                    capturedFrames.Add(pixels);
                }
                TestContext.Current.TestOutputHelper!.WriteLine($"region={region};phase={phase};includeCursor={enabled};frames={checkedFrames};cursorPixels={minChanged}..{maxChanged};pointerUnmoved=true");
                await VerifyRecordedCursorExportsAsync(controls, root, directory.Path, recorded, capturedFrames, region, phase, enabled);
            }
        }
        finally
        {
            if (controls is not null) { controls.Close(); await controls.CleanupTask; }
            fixture.Close();
        }
    });

    private static CursorState ReadRecordingCursor()
    {
        var cursor = new CursorState { Size = Marshal.SizeOf<CursorState>() };
        Assert.True(CursorGetInfo(ref cursor)); return cursor;
    }
    private static void VerifyCursorRemainsOverFixture(CursorState expected, nint fixture)
    {
        var current = ReadRecordingCursor();
        Assert.True(expected.Position.X == current.Position.X && expected.Position.Y == current.Position.Y,
            $"Stationary-cursor fixture was disturbed: physical pointer moved from ({expected.Position.X},{expected.Position.Y}) to ({current.Position.X},{current.Position.Y}). This sample cannot judge native cursor pixels; rerun this short test without pointer interaction.");
        Assert.True(current.Flags == 1u,
            "The stationary-cursor fixture lost its visible desktop pointer; this is an invalid capture precondition, not a passing cursor sample.");
        Assert.True(fixture == CursorWindowFromPoint(current.Position),
            "Another window covers the owned fixture beneath the stationary pointer. Restore an unobstructed desktop before rerunning this short test.");
    }
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorState { public int Size; public uint Flags; public nint Cursor; public CursorPoint Position; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetCursorInfo", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CursorGetInfo(ref CursorState info);
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint", ExactSpelling = true)] private static extern nint CursorWindowFromPoint(CursorPoint point);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CursorSetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CursorGetWindowRect(nint hwnd, out CursorRect rect);
}
