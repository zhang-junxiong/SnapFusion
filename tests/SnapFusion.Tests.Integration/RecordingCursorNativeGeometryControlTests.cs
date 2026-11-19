using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Png;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public void PublicCursorResourceMetadataExposesAnimationSource()
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_GEOMETRY_CONTROL");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit public cursor resource metadata experiment.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "source.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: [(32, 32, 2, 3), (32, 32, 21, 17)], opaqueEdges: true));
        nint owned = MatchLoadCursorFromFile(path); Assert.NotEqual(0, owned); var records = new List<object>();
        try
        {
            foreach (var item in new[] { (Name: "owned", Cursor: owned), (Name: "arrow", Cursor: RasterLoadCursor(0, 32512)), (Name: "wait", Cursor: RasterLoadCursor(0, 32514)) })
            {
                var info = new GeometryIconInfoEx { Size = (uint)Marshal.SizeOf<GeometryIconInfoEx>(), Module = "", Resource = "" };
                bool success = GeometryGetIconInfoEx(item.Cursor, ref info);
                try { records.Add(new { item.Name, success, info.HotX, info.HotY, info.ResourceId, info.Module, info.Resource }); }
                finally { if (info.Mask != 0) RasterDeleteObject(info.Mask); if (info.Color != 0) RasterDeleteObject(info.Color); }
            }
        }
        finally
        {
            Directory.CreateDirectory(evidence!); File.WriteAllText(Path.Combine(evidence!, "resource-sources.json"), JsonSerializer.Serialize(records)); RasterDestroyCursor(owned);
        }
    }

    [Fact]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public void PublicCursorCopyPreservesAnimationFramesAndDoesNotAliasLiveResource()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_GEOMETRY_CONTROL")),
            "Explicit CopyImage ANI fidelity experiment; the implementation must not silently freeze animated cursors.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "copy.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor()); nint original = MatchLoadCursorFromFile(path); Assert.NotEqual(0, original);
        nint copied = GeometryCopyImage(original, 2, 0, 0, 0); Assert.NotEqual(0, copied); Assert.NotEqual(original, copied);
        byte[] background = SolidRecordingBackground();
        try
        {
            using var source = new NativeCursorRaster(original); using var copy = new NativeCursorRaster(copied);
            Assert.Equal(2, source.FrameCount); Assert.Equal(2, copy.FrameCount);
            Assert.Equal(source.Width, copy.Width); Assert.Equal(source.Height, copy.Height);
            Assert.Equal(source.HotX, copy.HotX); Assert.Equal(source.HotY, copy.HotY);
            var seen = new HashSet<string>();
            for (uint step = 0; step < 2; step++)
            {
                byte[] expected = source.Render(background, 320, 200, 100, 80, step);
                byte[] actual = copy.Render(background, 320, 200, 100, 80, step);
                try { Assert.Equal(expected, actual); seen.Add(Convert.ToHexString(SHA256.HashData(actual))); }
                finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(actual); }
            }
            Assert.Equal(2, seen.Count);
        }
        finally { CryptographicOperations.ZeroMemory(background); RasterDestroyCursor(copied); RasterDestroyCursor(original); }
    }

    [Fact]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public Task WindowNativeAnimationGeometryIsolationControls() => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_GEOMETRY_CONTROL");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit native ANI geometry isolation experiment.");
        var initial = ReadRecordingCursor(); Assert.True(initial.Flags == 1);
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "geometry.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: [(32, 32, 2, 3), (32, 32, 21, 17)], opaqueEdges: true));
        nint cursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, cursor);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = Fixture(); fixture.Cursor = ownedWpf; fixture.Topmost = true; nint restored = 0;
        string folder = Path.Combine(evidence!, "controls-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var observations = new List<object>(); string? failure = null;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                foreach (string variant in new[] { "native-only", "close-companion", "close-raster", "close-copied-raster", "close-both", "retain-companion" })
                {
                    WgcCapture? clean = variant is "close-companion" or "close-both" or "retain-companion" ? new WgcCapture(hwnd, captureCursor: false) : null;
                    NativeCursorRaster? raster = null;
                    try
                    {
                        using var native = new WgcCapture(hwnd, captureCursor: true); var duration = Stopwatch.StartNew(); bool changed = false;
                        while (duration.Elapsed < TimeSpan.FromSeconds(2))
                        {
                            TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                            Captured? frame = native.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                            try
                            {
                                int left = 320, top = 200, right = 0, bottom = 0, phase = -1;
                                for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                                {
                                    int p = (y * 320 + x) * 4;
                                    bool orange = frame.Pixels[p + 2] > 150 && frame.Pixels[p + 1] < 150 && frame.Pixels[p] < 50;
                                    bool blue = frame.Pixels[p + 2] < 50 && frame.Pixels[p + 1] > 130 && frame.Pixels[p] > 160;
                                    if (!orange && !blue) continue;
                                    phase = orange ? 0 : 1; left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
                                }
                                string filename = $"{observations.Count:D3}-{variant}.png";
                                File.WriteAllBytes(Path.Combine(folder, filename), WicPngCodec.EncodeBgra(320, 200, frame.Pixels));
                                observations.Add(new { variant, changed, filename, frame.Timestamp, phase, left, top, width = right - left, height = bottom - top });
                                if (!changed && phase >= 0)
                                {
                                    if (variant is "close-raster" or "close-copied-raster" or "close-both")
                                    {
                                        nint copied = variant == "close-copied-raster" ? GeometryCopyImage(cursor, 2, 0, 0, 0) : 0;
                                        if (variant == "close-copied-raster") { Assert.NotEqual(0, copied); Assert.NotEqual(cursor, copied); }
                                        raster = new NativeCursorRaster(copied != 0 ? copied : cursor); byte[] background = SolidRecordingBackground();
                                        try
                                        {
                                            for (uint step = 0; step < raster.FrameCount; step++)
                                            {
                                                byte[] patch = raster.Render(background, 320, 200, 160 - raster.HotX, 100 - raster.HotY, step);
                                                CryptographicOperations.ZeroMemory(patch);
                                            }
                                        }
                                        finally { CryptographicOperations.ZeroMemory(background); raster.Dispose(); raster = null; if (copied != 0) RasterDestroyCursor(copied); }
                                    }
                                    if (variant is "close-companion" or "close-both") { clean?.Dispose(); clean = null; }
                                    changed = true;
                                }
                            }
                            finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                        }
                    }
                    finally { raster?.Dispose(); clean?.Dispose(); }
                }
            }, TestContext.Current.CancellationToken);
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            try { await File.WriteAllTextAsync(Path.Combine(folder, "controls.json"), JsonSerializer.Serialize(new { failure, observations }), CancellationToken.None); }
            finally { if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor); }
        }
    });

    [DllImport("user32.dll", EntryPoint = "CopyImage", ExactSpelling = true, SetLastError = true)]
    private static extern nint GeometryCopyImage(nint image, uint type, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct GeometryIconInfoEx
    {
        public uint Size; public int IsIcon; public uint HotX, HotY; public nint Mask, Color; public ushort ResourceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Module;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Resource;
    }
    [DllImport("user32.dll", EntryPoint = "GetIconInfoExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GeometryGetIconInfoEx(nint cursor, ref GeometryIconInfoEx info);
}
