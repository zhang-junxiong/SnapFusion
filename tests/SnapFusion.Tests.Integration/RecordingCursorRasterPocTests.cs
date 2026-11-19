using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
    public Task Win32CursorRasterPocComposesFirstRawFrameWithoutWgcCursor(bool region) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_RASTER_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit native PoC requires a fresh SNAPFUSION_CURSOR_RASTER_EVIDENCE folder; this is not product acceptance.");
        var initial = ReadRecordingCursor();
        Assert.SkipWhen(initial.Flags != 1 || initial.Cursor == 0, "A visible stationary cursor is required; no pointer input is synthesized.");
        var fixture = Fixture(); fixture.Topmost = true;
        string? folder = string.IsNullOrWhiteSpace(evidence) ? null : Path.Combine(evidence, region ? "region" : "window");
        if (folder is not null) { Assert.False(Directory.Exists(folder)); Directory.CreateDirectory(folder); }
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds)); VerifyCursorRemainsOverFixture(initial, hwnd);
            var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using var raster = new CursorRasterPoc(320, 200);
                byte[]? reference = null; nint referenceCursor = 0;
                try
                {
                    using (var capture = new WgcCapture(region ? (nint)target.Handle : hwnd, true, region))
                    {
                        var timer = Stopwatch.StartNew(); double firstAt = -1; int nativeFrames = 0, missing = 0;
                        while (firstAt < 0 ? timer.ElapsedMilliseconds < 5000 : timer.Elapsed.TotalMilliseconds - firstAt < 200)
                        {
                            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                            var raw = capture.TryRead(); if (raw is null) { Thread.Sleep(2); continue; }
                            if (firstAt < 0) firstAt = timer.Elapsed.TotalMilliseconds;
                            try
                            {
                                if (reference is not null) CryptographicOperations.ZeroMemory(reference);
                                reference = Crop(raw); referenceCursor = ReadRecordingCursor().Cursor;
                                int changed = CountCursorPixels(reference); if (changed == 0) missing++;
                                Save(reference, $"native-reference-{nativeFrames++:D3}.png");
                            }
                            finally { CryptographicOperations.ZeroMemory(raw.Pixels); }
                        }
                        Assert.NotNull(reference); Assert.InRange(CountCursorPixels(reference), 16, 4096);
                        TestContext.Current.TestOutputHelper!.WriteLine($"reference region={region};frames={nativeFrames};missingNativeFrames={missing};lastCursorPixels={CountCursorPixels(reference)}");
                    }
                    for (int session = 0; session < 8; session++)
                    {
                        VerifyCursorRemainsOverFixture(initial, hwnd);
                        using var capture = new WgcCapture(region ? (nint)target.Handle : hwnd, false, region);
                        var timer = Stopwatch.StartNew(); Captured? raw;
                        while ((raw = capture.TryRead()) is null && timer.ElapsedMilliseconds < 5000) Thread.Sleep(2);
                        Assert.NotNull(raw); byte[]? clean = null, composed = null;
                        try
                        {
                            clean = Crop(raw); Assert.Equal(0, CountCursorPixels(clean));
                            var cursor = ReadRecordingCursor(); Assert.Equal(referenceCursor, cursor.Cursor);
                            composed = raster.Draw(clean, cursor.Cursor, cursor.Position.X - bounds.Left, cursor.Position.Y - bounds.Top);
                            Save(clean, $"session-{session}-native-off.png"); Save(composed, $"session-{session}-win32.png");
                            int changed = CountCursorPixels(composed); int differentPixels = 0, maxRgbDelta = 0; long totalRgbDelta = 0;
                            for (int y = 52; y < 148; y++) for (int x = 112; x < 208; x++)
                            {
                                bool differs = false; int p = (y * 320 + x) * 4;
                                for (int c = 0; c < 3; c++) { int d = Math.Abs(composed[p + c] - reference[p + c]); maxRgbDelta = Math.Max(maxRgbDelta, d); totalRgbDelta += d; differs |= d != 0; }
                                if (differs) differentPixels++;
                            }
                            TestContext.Current.TestOutputHelper!.WriteLine($"raster region={region};session={session};cursorPixels={changed};differentPixels={differentPixels};maxRgbDelta={maxRgbDelta};meanRgbDelta={totalRgbDelta / (96d * 96 * 3):F6};alphaWasRestored={raster.AlphaPixelsRestored}");
                            Assert.InRange(changed, 16, 4096); Assert.Equal(0, differentPixels);
                        }
                        finally { CryptographicOperations.ZeroMemory(raw.Pixels); if (clean is not null) CryptographicOperations.ZeroMemory(clean); if (composed is not null) CryptographicOperations.ZeroMemory(composed); }
                    }
                }
                finally { if (reference is not null) CryptographicOperations.ZeroMemory(reference); }
                byte[] Crop(Captured raw) => FrameTransform.CropResize(raw.Pixels, raw.Width, raw.Height,
                    region ? target.Left - target.MonitorLeft : 0, region ? target.Top - target.MonitorTop : 0, 320, 200, 320, 200);
                void Save(byte[] pixels, string name)
                {
                    if (folder is not null) File.WriteAllBytes(Path.Combine(folder, name), WicPngCodec.EncodeBgra(320, 200, pixels));
                }
            }, TestContext.Current.CancellationToken);
            VerifyCursorRemainsOverFixture(initial, hwnd);
        }
        finally { fixture.Close(); }
    });

    [Theory]
    [InlineData(false, 10, 11)]
    [InlineData(false, -2, -3)]
    [InlineData(false, 63, 47)]
    [InlineData(true, 10, 11)]
    [InlineData(true, -2, -3)]
    [InlineData(true, 63, 47)]
    public void Win32CursorRasterPocHonorsAlphaXorHotspotAndClipping(bool alpha, int hotX, int hotY)
    {
        byte[] background = RasterBackground(); byte[] original = background.ToArray();
        nint cursor = CreateRasterTestCursor(alpha);
        try
        {
            using var raster = new CursorRasterPoc(64, 48);
            byte[] result = raster.Draw(background, cursor, hotX, hotY);
            byte[] direct = raster.Draw(background, cursor, hotX, hotY, copyCursor: false);
            Assert.Equal(direct, result); CryptographicOperations.ZeroMemory(direct);
            for (int y = 0; y < 48; y++) for (int x = 0; x < 64; x++)
            {
                int sx = x - (hotX - 2), sy = y - (hotY - 3), p = (y * 64 + x) * 4;
                int band = sx >= 0 && sx < 32 && sy >= 0 && sy < 32 ? sx / 8 : -1;
                for (int c = 0; c < 3; c++)
                {
                    int expected = background[p + c];
                    if (!alpha) expected = band switch { 1 => 0, 2 => 255, 3 => 255 - expected, _ => expected };
                    else if (band == 1) expected = Math.Min(255, (c == 2 ? 128 : 0) + (int)Math.Round(expected * 127d / 255));
                    else if (band == 2) expected = c == 1 ? 255 : 0;
                    else if (band == 3) expected = (int)Math.Round(expected * 127d / 255);
                    int tolerance = alpha && band is 1 or 3 ? 1 : 0;
                    Assert.InRange((int)result[p + c], Math.Max(0, expected - tolerance), Math.Min(255, expected + tolerance));
                }
                Assert.Equal(255, result[p + 3]);
            }
            Assert.Equal(original, background);
            TestContext.Current.TestOutputHelper!.WriteLine($"alpha={alpha};hotspot=2,3;target={hotX},{hotY};restoredOpaquePixels={raster.AlphaPixelsRestored}");
            CryptographicOperations.ZeroMemory(result);
        }
        finally { if (alpha) RasterDestroyIcon(cursor); else RasterDestroyCursor(cursor); CryptographicOperations.ZeroMemory(background); }
    }

    [Theory]
    [InlineData("none", 0)]
    [InlineData("held-bitmap", 1)]
    [InlineData("released-baseline-bitmap", -1)]
    public async Task Win32CursorRasterPocReleasesCopiedIconsMasksAndDibResources(string control, int expectedGdiDelta)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--owned-cursor-raster-resources"); start.ArgumentList.Add(control);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cursor resource fixture did not start.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, await error);
            string report = await output; TestContext.Current.TestOutputHelper!.WriteLine(report);
            using var json = System.Text.Json.JsonDocument.Parse(report); var root = json.RootElement;
            Assert.Equal(control, root.GetProperty("control").GetString());
            Assert.Equal(500, root.GetProperty("cycles").GetInt32());
            Assert.Equal(expectedGdiDelta, root.GetProperty("finalGdi").GetInt32() - root.GetProperty("gdi").GetInt32());
            Assert.Equal(root.GetProperty("user").GetUInt32(), root.GetProperty("finalUser").GetUInt32());
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
        }
    }

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void InitializeOwnedCursorRasterResources()
    {
        var args = Environment.GetCommandLineArgs(); int index = Array.IndexOf(args, "--owned-cursor-raster-resources");
        if (index < 0) return;
        try { RunOwnedCursorRasterResources(args[index + 1]); Environment.Exit(0); }
        catch (Exception error) { Console.Error.WriteLine(error); Environment.Exit(2); }
    }

    private static void RunOwnedCursorRasterResources(string control)
    {
        // No WPF windows or previous UI tests in this process; preserve exact resource equality.
        Cycle(true); Cycle(false);
        using var process = Process.GetCurrentProcess(); nint controlBitmap = 0;
        try
        {
            if (control == "released-baseline-bitmap") controlBitmap = MakeControlBitmap();
            uint gdi = RasterGetGuiResources(process.Handle, 0), user = RasterGetGuiResources(process.Handle, 1);
            var timer = Stopwatch.StartNew();
            if (control == "held-bitmap") controlBitmap = MakeControlBitmap();
            for (int i = 0; i < 500; i++)
            {
                Cycle(i % 2 == 0);
                if (i == 250 && control == "released-baseline-bitmap") { Assert.True(RasterDeleteObject(controlBitmap)); controlBitmap = 0; }
            }
            uint finalGdi = RasterGetGuiResources(process.Handle, 0), finalUser = RasterGetGuiResources(process.Handle, 1);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { control, cycles = 500, elapsedMs = timer.Elapsed.TotalMilliseconds, gdi, finalGdi, user, finalUser }));
        }
        finally { if (controlBitmap != 0) Assert.True(RasterDeleteObject(controlBitmap)); }
        static nint MakeControlBitmap()
        {
            nint bitmap = RasterCreateBitmap(1, 1, 1, 1, new byte[2]); Assert.NotEqual(0, bitmap); return bitmap;
        }
        static void Cycle(bool alpha)
        {
            nint cursor = CreateRasterTestCursor(alpha);
            try
            {
                using var raster = new CursorRasterPoc(64, 48); byte[] input = RasterBackground();
                byte[] output = raster.Draw(input, cursor, 10, 11);
                CryptographicOperations.ZeroMemory(input); CryptographicOperations.ZeroMemory(output);
            }
            finally { if (alpha) RasterDestroyIcon(cursor); else RasterDestroyCursor(cursor); }
        }
    }

    [Fact]
    public void Win32CursorRasterPocCharacterizesSharedWaitAnimationWithoutChangingCursor()
    {
        var initial = ReadRecordingCursor(); nint wait = RasterLoadCursor(0, 32514); Assert.NotEqual(0, wait);
        using var raster = new CursorRasterPoc(64, 48); byte[] input = RasterBackground(); var hashes = new List<string>(); var directHashes = new List<string>();
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_RASTER_EVIDENCE");
        string? folder = string.IsNullOrWhiteSpace(evidence) ? null : Path.Combine(evidence, "animation");
        if (folder is not null) { Assert.False(Directory.Exists(folder)); Directory.CreateDirectory(folder); }
        int? firstRejected = null; int? errorCode = null;
        try
        {
            for (uint step = 0; step < 32; step++)
            {
                byte[]? direct = null, copy = null;
                try
                {
                    direct = raster.Draw(input, wait, 20, 20, step, copyCursor: false);
                    copy = raster.Draw(input, wait, 20, 20, step);
                    directHashes.Add(Convert.ToHexString(SHA256.HashData(direct)));
                    hashes.Add(Convert.ToHexString(SHA256.HashData(copy)));
                    if (folder is not null)
                    {
                        File.WriteAllBytes(Path.Combine(folder, $"direct-{step:D2}.png"), WicPngCodec.EncodeBgra(64, 48, direct, TestContext.Current.CancellationToken));
                        File.WriteAllBytes(Path.Combine(folder, $"copy-{step:D2}.png"), WicPngCodec.EncodeBgra(64, 48, copy, TestContext.Current.CancellationToken));
                    }
                }
                catch (Win32Exception error) { firstRejected = (int)step; errorCode = error.NativeErrorCode; break; }
                finally { if (direct is not null) CryptographicOperations.ZeroMemory(direct); if (copy is not null) CryptographicOperations.ZeroMemory(copy); }
            }
            Assert.NotEmpty(hashes);
            var after = ReadRecordingCursor(); Assert.Equal(initial.Cursor, after.Cursor); Assert.Equal(initial.Flags, after.Flags);
            Assert.Equal(initial.Position.X, after.Position.X); Assert.Equal(initial.Position.Y, after.Position.Y);
            TestContext.Current.TestOutputHelper!.WriteLine($"sharedWaitFramesDrawn={hashes.Count};distinctRasterHashes={hashes.Distinct().Count()};directDistinctRasterHashes={directHashes.Distinct().Count()};copiedMatchesDirect={hashes.SequenceEqual(directHashes)};firstRejected={firstRejected};nativeError={errorCode};globalCursorUnchanged=true");
            if (folder is not null) File.WriteAllText(Path.Combine(folder, "hashes.json"), System.Text.Json.JsonSerializer.Serialize(new { copied = hashes, direct = directHashes, firstRejected, errorCode }));
        }
        finally { CryptographicOperations.ZeroMemory(input); }
        // Characterization only: no assertion of real-time animation fidelity or cursor-plane synchronization.
    }

    private static byte[] RasterBackground()
    {
        byte[] pixels = new byte[64 * 48 * 4];
        for (int y = 0; y < 48; y++) for (int x = 0; x < 64; x++)
        {
            int p = (y * 64 + x) * 4; pixels[p] = (byte)(x * 3 + 20); pixels[p + 1] = (byte)(y * 4 + 10);
            pixels[p + 2] = (byte)(x + y + 30); pixels[p + 3] = 255;
        }
        return pixels;
    }

    private static nint CreateRasterTestCursor(bool alpha)
    {
        if (!alpha)
        {
            byte[] and = new byte[128], xor = new byte[128];
            for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
            {
                int band = x / 8, p = y * 4 + x / 8; byte bit = (byte)(0x80 >> (x % 8));
                if (band is 0 or 3) and[p] |= bit; if (band is 2 or 3) xor[p] |= bit;
            }
            nint cursor = RasterCreateCursor(0, 2, 3, 32, 32, and, xor); Assert.NotEqual(0, cursor); return cursor;
        }
        var info = new RasterBitmapInfo { Size = 40, Width = 32, Height = -32, Planes = 1, BitCount = 32 };
        nint color = RasterCreateDIBSection(0, ref info, 0, out nint bits, 0, 0), mask = 0;
        try
        {
            Assert.NotEqual(0, color); byte[] pixels = new byte[32 * 32 * 4];
            for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
            {
                int p = (y * 32 + x) * 4, band = x / 8;
                // CreateIconIndirect fixture uses straight red; DrawIconEx applies its 128/255 opacity.
                if (band == 1) { pixels[p + 2] = 255; pixels[p + 3] = 128; }
                else if (band == 2) { pixels[p + 1] = 255; pixels[p + 3] = 255; }
                else if (band == 3) pixels[p + 3] = 128;
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length); mask = RasterCreateBitmap(32, 32, 1, 1, new byte[128]); Assert.NotEqual(0, mask);
            var icon = new RasterIconInfo { HotspotX = 2, HotspotY = 3, Color = color, Mask = mask };
            nint cursor = RasterCreateIconIndirect(ref icon); Assert.NotEqual(0, cursor); return cursor;
        }
        finally { if (color != 0) RasterDeleteObject(color); if (mask != 0) RasterDeleteObject(mask); }
    }

    private static int CountCursorPixels(byte[] pixels)
    {
        int changed = 0;
        for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
        {
            int p = (y * 320 + x) * 4;
            bool differs = Math.Abs(pixels[p] - 60) > 1 || Math.Abs(pixels[p + 1] - 40) > 1 || Math.Abs(pixels[p + 2] - 220) > 1;
            if (!differs) continue;
            Assert.True(x >= 112 && x < 208 && y >= 52 && y < 148, $"Unexpected background pixel {x},{y}"); changed++;
        }
        return changed;
    }

    private sealed class CursorRasterPoc : IDisposable
    {
        private nint dc, bitmap, previous, bits;
        private readonly byte[] zeros;
        public int AlphaPixelsRestored { get; private set; }
        public CursorRasterPoc(int width, int height)
        {
            zeros = new byte[checked(width * height * 4)];
            try
            {
                dc = RasterCreateCompatibleDC(0); Check(dc != 0);
                var info = new RasterBitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
                bitmap = RasterCreateDIBSection(dc, ref info, 0, out bits, 0, 0); Check(bitmap != 0 && bits != 0);
                previous = RasterSelectObject(dc, bitmap); Check(previous != 0 && previous != -1);
            }
            catch { Dispose(); throw; }
        }
        public byte[] Draw(byte[] pixels, nint cursor, int hotX, int hotY, uint step = 0, bool copyCursor = true)
        {
            if (pixels.Length != zeros.Length) throw new ArgumentException("Frame size mismatch.");
            nint copy = copyCursor ? RasterCopyIcon(cursor) : cursor; Check(copy != 0); RasterIconInfo icon = default;
            try
            {
                Check(RasterGetIconInfo(copy, out icon)); Marshal.Copy(pixels, 0, bits, pixels.Length);
                Check(RasterDrawIconEx(dc, checked(hotX - (int)icon.HotspotX), checked(hotY - (int)icon.HotspotY), copy, 0, 0, step, 0, 3));
                Check(RasterGdiFlush());
                byte[] result = new byte[zeros.Length]; Marshal.Copy(bits, result, 0, result.Length); AlphaPixelsRestored = 0;
                // Recording frames are already opaque; GDI's XOR/AND path may overwrite the unused alpha byte.
                for (int i = 3; i < result.Length; i += 4) { if (result[i] != 255) AlphaPixelsRestored++; result[i] = 255; }
                return result;
            }
            finally
            {
                Marshal.Copy(zeros, 0, bits, zeros.Length);
                if (icon.Mask != 0) RasterDeleteObject(icon.Mask); if (icon.Color != 0) RasterDeleteObject(icon.Color);
                if (copyCursor) RasterDestroyIcon(copy);
            }
        }
        public void Dispose()
        {
            if (bits != 0) Marshal.Copy(zeros, 0, bits, zeros.Length);
            if (dc != 0 && previous != 0 && previous != -1) RasterSelectObject(dc, previous);
            if (bitmap != 0) RasterDeleteObject(bitmap); if (dc != 0) RasterDeleteDC(dc);
            dc = bitmap = previous = bits = 0;
        }
        private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RasterBitmapInfo { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, ImageSize; public int XPels, YPels; public uint ColorsUsed, ColorsImportant, Color; }
    [StructLayout(LayoutKind.Sequential)] private struct RasterIconInfo { public int IsIcon; public uint HotspotX, HotspotY; public nint Mask, Color; }
    [DllImport("gdi32.dll", EntryPoint = "CreateCompatibleDC", SetLastError = true)] private static extern nint RasterCreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", EntryPoint = "CreateDIBSection", SetLastError = true)] private static extern nint RasterCreateDIBSection(nint dc, ref RasterBitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", EntryPoint = "SelectObject", SetLastError = true)] private static extern nint RasterSelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")] private static extern bool RasterDeleteObject(nint obj);
    [DllImport("gdi32.dll", EntryPoint = "DeleteDC")] private static extern bool RasterDeleteDC(nint dc);
    [DllImport("gdi32.dll", EntryPoint = "GdiFlush", SetLastError = true)] private static extern bool RasterGdiFlush();
    [DllImport("user32.dll", EntryPoint = "CopyIcon", SetLastError = true)] private static extern nint RasterCopyIcon(nint cursor);
    [DllImport("user32.dll", EntryPoint = "GetIconInfo", SetLastError = true)] private static extern bool RasterGetIconInfo(nint cursor, out RasterIconInfo info);
    [DllImport("user32.dll", EntryPoint = "DrawIconEx", SetLastError = true)] private static extern bool RasterDrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("user32.dll", EntryPoint = "DestroyIcon")] private static extern bool RasterDestroyIcon(nint icon);
    [DllImport("user32.dll", EntryPoint = "CreateCursor", SetLastError = true)] private static extern nint RasterCreateCursor(nint instance, int hotX, int hotY, int width, int height, byte[] and, byte[] xor);
    [DllImport("user32.dll", EntryPoint = "DestroyCursor")] private static extern bool RasterDestroyCursor(nint cursor);
    [DllImport("user32.dll", EntryPoint = "CreateIconIndirect", SetLastError = true)] private static extern nint RasterCreateIconIndirect(ref RasterIconInfo info);
    [DllImport("gdi32.dll", EntryPoint = "CreateBitmap", SetLastError = true)] private static extern nint RasterCreateBitmap(int width, int height, uint planes, uint bits, byte[] pixels);
    [DllImport("user32.dll", EntryPoint = "GetGuiResources")] private static extern uint RasterGetGuiResources(nint process, uint flags);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW", SetLastError = true)] private static extern nint RasterLoadCursor(nint instance, nint name);
}
