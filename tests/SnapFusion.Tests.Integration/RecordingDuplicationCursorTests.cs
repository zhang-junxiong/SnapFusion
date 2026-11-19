using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public Task DesktopDuplicationReportsInitialAndAnimatedPointerShapesWithoutDiscardingWgcFrames(bool animated) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_DUPLICATION_CURSOR_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Explicit DXGI metadata PoC: set SNAPFUSION_DUPLICATION_CURSOR_EVIDENCE; this is not product acceptance.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "The probe needs a visible stationary desktop pointer.");
        string folder = Path.Combine(evidence!, animated ? "animated" : "static");
        Assert.False(Directory.Exists(folder)); Directory.CreateDirectory(folder);
        var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = animated ? Cursors.Wait : Cursors.Arrow;
        nint restoredCursor = 0;
        var updates = new List<NativeDuplicationPointerPoc.PointerUpdate>();
        var rawFrames = new List<object>();
        var desktopFrames = new List<object>();
        var desktopHashes = new HashSet<string>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        long beforeDuplication = 0, beforeWgc = 0, firstWgc = 0;
        int firstCleanCursorPixels = -1, rotation = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            // Set only our own window's current cursor. Never move the pointer or activate a window.
            nint requestedCursor = RasterLoadCursor(0, animated ? 32514 : 32512);
            Assert.NotEqual(0, requestedCursor);
            restoredCursor = DuplicationSetCursor(requestedCursor);
            VerifyCursorRemainsOverFixture(initial, hwnd);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                beforeDuplication = Stopwatch.GetTimestamp();
                using var pointer = new NativeDuplicationPointerPoc((nint)target.Handle);
                rotation = pointer.Rotation;
                WgcCapture? capture = null;
                var duration = Stopwatch.StartNew();
                try
                {
                    while (duration.Elapsed < TimeSpan.FromMilliseconds(1200))
                    {
                        budget.Token.ThrowIfCancellationRequested();
                        VerifyCursorRemainsOverFixture(initial, hwnd);
                        var cursor = ReadRecordingCursor();
                        Assert.Equal(requestedCursor, cursor.Cursor);
                        var update = pointer.TryRead(new PixelRect(bounds.Left, bounds.Top, 320, 200));
                        if (update is not null)
                        {
                            if (update.DesktopPixels is byte[] desktop)
                            {
                                try
                                {
                                    var pixels = DescribeDesktopPointer(desktop);
                                    desktopFrames.Add(new { update.PresentQpc, pixels.CursorPixels, pixels.OutsidePixels, pixels.Hash });
                                    if (desktopHashes.Add(pixels.Hash) && desktopHashes.Count <= 32)
                                        File.WriteAllBytes(Path.Combine(folder, $"dxgi-shape-{desktopHashes.Count - 1:D3}.png"),
                                            WicPngCodec.EncodeBgra(320, 200, desktop, budget.Token));
                                }
                                finally { CryptographicOperations.ZeroMemory(desktop); }
                            }
                            updates.Add(update with { DesktopPixels = null });
                            // Start on the first metadata frame, regardless of whether it has a shape.
                            // Waiting until a preferred shape appears would conceal a startup failure.
                            if (capture is null)
                            {
                                beforeWgc = Stopwatch.GetTimestamp();
                                capture = new WgcCapture(hwnd, captureCursor: false);
                            }
                        }
                        Captured? raw = capture?.TryRead();
                        if (raw is not null)
                        {
                            try
                            {
                                int cursorPixels = CountCursorPixels(raw.Pixels);
                                if (firstWgc == 0) { firstWgc = raw.Timestamp; firstCleanCursorPixels = cursorPixels; }
                                rawFrames.Add(new { raw.Timestamp, raw.Width, raw.Height, cursorPixels, receivedQpc = Stopwatch.GetTimestamp() });
                                File.WriteAllBytes(Path.Combine(folder, $"wgc-off-{rawFrames.Count - 1:D3}.png"),
                                    WicPngCodec.EncodeBgra(raw.Width, raw.Height, raw.Pixels, budget.Token));
                            }
                            finally { CryptographicOperations.ZeroMemory(raw.Pixels); }
                        }
                        if (update is null && raw is null) Thread.Yield();
                    }
                }
                finally { capture?.Dispose(); }
            }, budget.Token);

            Assert.NotEmpty(updates);
            Assert.NotNull(updates[0].Shape);
            Assert.True(updates[0].SeparatePointerVisible,
                "The first DXGI frame has no separate pointer; software-composed and hidden pointers cannot share the hardware-only path.");
            Assert.True(updates[0].PointerQpc > 0);
            Assert.True(firstWgc > 0, "The first WGC frame was never observed.");
            Assert.Equal(0, firstCleanCursorPixels);
            int distinct = updates.Where(x => x.Shape is not null).Select(x => x.Shape!.Hash).Distinct().Count();
            Assert.True(animated ? distinct > 1 : distinct == 1,
                $"DXGI shape updates did not represent the requested {(animated ? "real animation" : "stationary arrow")}: distinct={distinct}.");
            TestContext.Current.TestOutputHelper!.WriteLine($"DXGI cursor PoC animated={animated};updates={updates.Count};distinctShapes={distinct};" +
                $"firstVisible={updates[0].SeparatePointerVisible};firstShape={updates[0].Shape?.Type};wgcFrames={rawFrames.Count};" +
                $"firstWgcCursorPixels={firstCleanCursorPixels};rotation={rotation}");
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "metadata.json"), JsonSerializer.Serialize(new
                {
                    animated, qpcFrequency = Stopwatch.Frequency, beforeDuplication, beforeWgc, firstWgc,
                    firstCleanCursorPixels, rotation, pointer = new { initial.Position.X, initial.Position.Y }, updates, rawFrames,
                    desktopDistinctPointerHashes = desktopHashes.Count, desktopFrames
                }), CancellationToken.None);
            }
            finally
            {
                if (restoredCursor != 0) DuplicationSetCursor(restoredCursor);
                fixture.Close();
                foreach (var update in updates) if (update.Shape is not null) CryptographicOperations.ZeroMemory(update.Shape.Bytes);
            }
        }
    });

    [DllImport("user32.dll", EntryPoint = "SetCursor", ExactSpelling = true)]
    private static extern nint DuplicationSetCursor(nint cursor);

    private static (int CursorPixels, int OutsidePixels, string Hash) DescribeDesktopPointer(byte[] pixels)
    {
        int cursorPixels = 0, outsidePixels = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 8; y < 192; y++)
            for (int x = 8; x < 312; x++)
            {
                int p = (y * 320 + x) * 4;
                bool inside = x >= 112 && x < 208 && y >= 52 && y < 148;
                if (inside) hash.AppendData(pixels.AsSpan(p, 4));
                if (Math.Abs(pixels[p] - 60) <= 1 && Math.Abs(pixels[p + 1] - 40) <= 1 && Math.Abs(pixels[p + 2] - 220) <= 1) continue;
                if (inside) cursorPixels++; else outsidePixels++;
            }
        return (cursorPixels, outsidePixels, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
