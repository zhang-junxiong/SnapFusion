using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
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
    public void NativeCursorPatchRenderingPreservesAlphaXorAndWindowClipping(bool alpha)
    {
        nint cursor = CreateRasterTestCursor(alpha); byte[] background = RasterBackground();
        try
        {
            using var patchRenderer = new NativeCursorRaster(cursor); using var reference = new CursorRasterPoc(64, 48);
            Assert.Equal(1, patchRenderer.FrameCount);
            foreach (var point in new[] { (X: 10, Y: 11), (X: -5, Y: -5), (X: 63, Y: 47), (X: 80, Y: 70) })
            {
                byte[] expected = reference.Draw(background, cursor, point.X, point.Y, copyCursor: false);
                byte[] actual = background.ToArray(); int left = point.X - patchRenderer.HotX, top = point.Y - patchRenderer.HotY;
                byte[] patch = patchRenderer.Render(background, 64, 48, left, top, 0);
                try
                {
                    patchRenderer.Apply(actual, 64, 48, left, top, patch); Assert.Equal(expected, actual);
                }
                finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(actual); CryptographicOperations.ZeroMemory(patch); }
            }
        }
        finally { CryptographicOperations.ZeroMemory(background); if (alpha) RasterDestroyIcon(cursor); else RasterDestroyCursor(cursor); }
    }

    [Fact]
    public void PublicCursorRasterDistinguishesAnOwnedTwoFrameAnimationFromAStaticCursor()
    {
        using var directory = new TestDirectory();
        string path = Path.Combine(directory.Path, "two-frame.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor());
        nint cursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, cursor);
        using var raster = new CursorRasterPoc(64, 48); byte[] background = RasterBackground();
        var images = new List<byte[]>();
        try
        {
            images.Add(raster.Draw(background, cursor, 20, 20, 0, copyCursor: false));
            images.Add(raster.Draw(background, cursor, 20, 20, 1, copyCursor: false));
            Assert.False(images[0].SequenceEqual(images[1]));
            Assert.Throws<Win32Exception>(() => raster.Draw(background, cursor, 20, 20, 2, copyCursor: false));
            Assert.Throws<Win32Exception>(() => raster.Draw(background, cursor, 20, 20, uint.MaxValue, copyCursor: false));
            nint arrow = RasterLoadCursor(0, 32512); Assert.NotEqual(0, arrow);
            images.Add(raster.Draw(background, arrow, 20, 20, 0, copyCursor: false));
            images.Add(raster.Draw(background, arrow, 20, 20, uint.MaxValue, copyCursor: false));
            Assert.Equal(images[2], images[3]);
        }
        finally
        {
            foreach (byte[] pixels in images) CryptographicOperations.ZeroMemory(pixels);
            CryptographicOperations.ZeroMemory(background); RasterDestroyCursor(cursor);
        }
    }

    private static byte[] CreateTwoFrameCursor(uint jiffiesPerStep = 6,
        (int Width, int Height, int HotX, int HotY)[]? geometry = null, bool opaqueEdges = false, bool sameImages = false)
    {
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write("RIFF"u8); writer.Write(0u); writer.Write("ACON"u8);
        writer.Write("anih"u8); writer.Write(36u);
        foreach (uint value in new uint[] { 36, 2, 2, 0, 0, 0, 0, jiffiesPerStep, 1 }) writer.Write(value);
        writer.Write("LIST"u8); long listSize = output.Position; writer.Write(0u); writer.Write("fram"u8);
        for (int frame = 0; frame < 2; frame++)
        {
            var size = geometry?[frame] ?? (Width: 32, Height: 32, HotX: 2, HotY: 3);
            int maskBytes = ((size.Width + 31) / 32) * 4 * size.Height;
            int imageBytes = size.Width * size.Height * 4 + maskBytes;
            using var resource = new MemoryStream(); using var icon = new BinaryWriter(resource);
            icon.Write((ushort)0); icon.Write((ushort)2); icon.Write((ushort)1);
            icon.Write((byte)size.Width); icon.Write((byte)size.Height); icon.Write((byte)0); icon.Write((byte)0);
            icon.Write((ushort)size.HotX); icon.Write((ushort)size.HotY); icon.Write((uint)(40 + imageBytes)); icon.Write(22u);
            icon.Write(40u); icon.Write(size.Width); icon.Write(size.Height * 2); icon.Write((ushort)1); icon.Write((ushort)32);
            icon.Write(0u); icon.Write((uint)imageBytes); icon.Write(0); icon.Write(0); icon.Write(0u); icon.Write(0u);
            for (int y = 0; y < size.Height; y++) for (int x = 0; x < size.Width; x++)
            {
                bool opaque = opaqueEdges || (x is >= 8 and < 24 && y is >= 8 and < 24);
                icon.Write(opaque ? (frame == 0 || sameImages ? 0xFFFF4000u : 0xFF00C0FFu) : 0u);
            }
            icon.Write(new byte[maskBytes]); icon.Flush(); byte[] bytes = resource.ToArray();
            writer.Write("icon"u8); writer.Write((uint)bytes.Length); writer.Write(bytes);
            if ((bytes.Length & 1) != 0) writer.Write((byte)0);
        }
        long end = output.Position; output.Position = listSize; writer.Write((uint)(end - listSize - 4));
        output.Position = 4; writer.Write((uint)(end - 8)); writer.Flush(); return output.ToArray();
    }

    [DllImport("user32.dll", EntryPoint = "LoadCursorFromFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint MatchLoadCursorFromFile(string path);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public Task EmbeddedCursorPixelsIdentifyPublicRasterAnimationFrames(bool animated) => RunCursorFrameMatch(animated, false, false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public Task OwnedAnimatedCursorFramesCanBeIdentifiedIndependentlyOfTheWindowBackground(bool changingBackground) =>
        RunCursorFrameMatch(true, true, changingBackground);

    private Task RunCursorFrameMatch(bool animated, bool ownedAnimation, bool changingBackground) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_FRAME_MATCH_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit cursor frame matching experiment.");
        var initial = ReadRecordingCursor();
        Assert.True(initial.Flags == 1 && initial.Cursor != 0, "A visible stationary desktop cursor is required.");
        string folder = Path.Combine(evidence!, ownedAnimation ? changingBackground ? "owned-dynamic" : "owned-static" : animated ? "animated" : "static"); Directory.CreateDirectory(folder);
        using var directory = new TestDirectory(); nint ownedCursor = 0;
        Cursor? ownedWpf = null;
        if (ownedAnimation)
        {
            string path = Path.Combine(directory.Path, "two-frame.ani"); File.WriteAllBytes(path, CreateTwoFrameCursor());
            ownedCursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, ownedCursor);
            ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(ownedCursor));
        }
        var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = ownedWpf ?? (animated ? Cursors.Wait : Cursors.Arrow);
        var backgroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(19) }; int backgroundStep = 0;
        backgroundTimer.Tick += (_, _) => { backgroundStep++; fixture.Background = new SolidColorBrush(Color.FromRgb((byte)(20 + backgroundStep % 200), 70, 90)); };
        nint restored = 0; var observations = new List<object>(); var matches = new HashSet<int>();
        int unmatched = 0, anchorUnmatched = 0, anchorAmbiguous = 0, count = 0; bool acceptsOutOfRange = false;
        var candidates = new List<byte[]>();
        var anchors = new List<List<(int Offset, byte B, byte G, byte R)>>();
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(CursorGetWindowRect(hwnd, out var bounds));
            var target = RecordingTargetFactory.Create(new PixelRect(bounds.Left, bounds.Top, 320, 200), false);
            nint requested = ownedCursor != 0 ? ownedCursor : RasterLoadCursor(0, animated ? 32514 : 32512); restored = DuplicationSetCursor(requested);
            if (changingBackground) backgroundTimer.Start();
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                byte[] background = new byte[320 * 200 * 4];
                for (int p = 0; p < background.Length; p += 4)
                { background[p] = 60; background[p + 1] = 40; background[p + 2] = 220; background[p + 3] = 255; }
                try
                {
                    using var raster = new CursorRasterPoc(320, 200);
                    for (uint step = 0; step < (animated ? 256 : 1); step++)
                    {
                        try { candidates.Add(raster.Draw(background, requested, 160, 100, step, copyCursor: false)); }
                        catch (Win32Exception) { break; }
                    }
                    Assert.NotEmpty(candidates);
                    File.WriteAllBytes(Path.Combine(folder, "candidate-0.png"), WicPngCodec.EncodeBgra(320, 200, candidates[0]));
                    Assert.True(CountCursorPixels(candidates[0]) >= 16, "Public cursor rendering produced no visible cursor pixels.");
                    try
                    {
                        byte[] extreme = raster.Draw(background, requested, 160, 100, uint.MaxValue, copyCursor: false);
                        acceptsOutOfRange = true; CryptographicOperations.ZeroMemory(extreme);
                    }
                    catch (Win32Exception) { }
                    byte[] black = new byte[background.Length], white = Enumerable.Repeat((byte)255, background.Length).ToArray();
                    try
                    {
                        for (int p = 3; p < black.Length; p += 4) black[p] = 255;
                        for (uint step = 0; step < candidates.Count; step++)
                        {
                            byte[] onBlack = raster.Draw(black, requested, 160, 100, step, copyCursor: false);
                            byte[] onWhite = raster.Draw(white, requested, 160, 100, step, copyCursor: false);
                            try
                            {
                                if (step == 0)
                                {
                                    File.WriteAllBytes(Path.Combine(folder, "candidate-black.png"), WicPngCodec.EncodeBgra(320, 200, onBlack));
                                    File.WriteAllBytes(Path.Combine(folder, "candidate-white.png"), WicPngCodec.EncodeBgra(320, 200, onWhite));
                                }
                                var pixels = new List<(int, byte, byte, byte)>();
                                for (int y = 52; y < 148; y++) for (int x = 112; x < 208; x++)
                                {
                                    int p = (y * 320 + x) * 4;
                                    if (onBlack[p] == onWhite[p] && onBlack[p + 1] == onWhite[p + 1] && onBlack[p + 2] == onWhite[p + 2])
                                        pixels.Add((p, onBlack[p], onBlack[p + 1], onBlack[p + 2]));
                                }
                                anchors.Add(pixels);
                            }
                            finally { CryptographicOperations.ZeroMemory(onBlack); CryptographicOperations.ZeroMemory(onWhite); }
                        }
                    }
                    finally { CryptographicOperations.ZeroMemory(black); CryptographicOperations.ZeroMemory(white); }
                    using var capture = new DesktopRegionCapture((nint)target.Handle, bounds.Left, bounds.Top, 320, 200);
                    var duration = Stopwatch.StartNew();
                    while (duration.Elapsed < TimeSpan.FromMilliseconds(1600))
                    {
                        TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                        Assert.Equal(requested, ReadRecordingCursor().Cursor);
                        Captured? frame = capture.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                        try
                        {
                            int selected = -1, minimum = int.MaxValue;
                            for (int step = 0; step < candidates.Count; step++)
                            {
                                int mismatched = 0;
                                for (int y = 52; y < 148; y++) for (int x = 112; x < 208; x++)
                                {
                                    int p = (y * 320 + x) * 4;
                                    for (int c = 0; c < 3; c++)
                                        if (Math.Abs(frame.Pixels[p + c] - candidates[step][p + c]) > 1) { mismatched++; break; }
                                }
                                if (mismatched < minimum) { minimum = mismatched; selected = step; }
                            }
                            if (minimum == 0) matches.Add(selected); else unmatched++;
                            var anchorMatches = new List<int>();
                            for (int step = 0; step < anchors.Count; step++)
                                if (anchors[step].Count >= 4 && anchors[step].All(p =>
                                    Math.Abs(frame.Pixels[p.Offset] - p.B) <= 1 && Math.Abs(frame.Pixels[p.Offset + 1] - p.G) <= 1 &&
                                    Math.Abs(frame.Pixels[p.Offset + 2] - p.R) <= 1)) anchorMatches.Add(step);
                            if (anchorMatches.Count == 0) anchorUnmatched++; else if (anchorMatches.Count > 1) anchorAmbiguous++;
                            count++; observations.Add(new { frame.Timestamp, selected, minimum, anchorMatches,
                                cursorPixels = changingBackground ? -1 : CountCursorPixels(frame.Pixels) });
                        }
                        finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                    }
                }
                finally { CryptographicOperations.ZeroMemory(background); }
            }, TestContext.Current.CancellationToken);
            Assert.True(count > 0); Assert.Equal(!animated, acceptsOutOfRange);
            Assert.True(animated ? candidates.Count > 1 && (changingBackground || matches.Count > 1) : candidates.Count == 1 && matches.Count == 1);
            if (!changingBackground) Assert.Equal(0, unmatched);
            Assert.Equal(0, anchorUnmatched); Assert.Equal(0, anchorAmbiguous);
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "matches.json"), JsonSerializer.Serialize(new
                { animated, ownedAnimation, changingBackground, acceptsOutOfRange, candidates = candidates.Count,
                    distinctCandidates = candidates.Select(x => Convert.ToHexString(SHA256.HashData(x))).Distinct().Count(), anchorCounts = anchors.Select(x => x.Count),
                    frames = count, distinctMatchedSteps = matches.Count, unmatched, anchorUnmatched, anchorAmbiguous, observations }));
            foreach (byte[] pixels in candidates) CryptographicOperations.ZeroMemory(pixels);
            backgroundTimer.Stop(); if (restored != 0) DuplicationSetCursor(restored); fixture.Close();
            ownedWpf?.Dispose(); if (ownedCursor != 0) RasterDestroyCursor(ownedCursor);
        }
    });

    private sealed class BorrowedMatchCursor : SafeHandle
    {
        internal BorrowedMatchCursor(nint value) : base(0, ownsHandle: false) => SetHandle(value);
        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle() => true;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "NativeCursorMetadataPoc")]
    public Task OwnedAnimatedCursorStepsMatchTheWindowCaptureWithoutDesktopPixels(bool changingBackground) => OnSta(async () =>
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_CURSOR_FRAME_MATCH_EVIDENCE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence), "Explicit two-stream WGC cursor experiment.");
        var initial = ReadRecordingCursor(); Assert.True(initial.Flags == 1 && initial.Cursor != 0);
        string folder = Path.Combine(evidence!, changingBackground ? "window-dynamic" : "window-static"); Directory.CreateDirectory(folder);
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "two-frame.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor()); nint requested = MatchLoadCursorFromFile(path); Assert.NotEqual(0, requested);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(requested));
        var fixture = Fixture(); fixture.Topmost = true; fixture.Cursor = ownedWpf;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(19) }; int backgroundStep = 0;
        timer.Tick += (_, _) => { backgroundStep++; fixture.Background = new SolidColorBrush(Color.FromRgb((byte)(20 + backgroundStep % 200), 70, 90)); };
        nint restored = 0; var observations = new List<object>(); var matchedSteps = new HashSet<int>();
        var cleanFrames = new List<Captured>(); Captured? firstClean = null; int nativeFrames = 0, matched = 0;
        try
        {
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            restored = DuplicationSetCursor(requested); if (changingBackground) timer.Start();
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using var cleanCapture = new WgcCapture(hwnd, captureCursor: false);
                using var observedCapture = new WgcCapture(hwnd, captureCursor: true);
                using var raster = new CursorRasterPoc(320, 200); var duration = Stopwatch.StartNew();
                while (duration.Elapsed < TimeSpan.FromSeconds(2))
                {
                    TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                    Assert.Equal(requested, ReadRecordingCursor().Cursor);
                    Captured? clean = cleanCapture.TryRead();
                    if (clean is not null)
                    {
                        firstClean ??= new Captured(clean.Width, clean.Height, clean.Timestamp, clean.Pixels.ToArray());
                        cleanFrames.Add(clean);
                        if (cleanFrames.Count > 3) { CryptographicOperations.ZeroMemory(cleanFrames[0].Pixels); cleanFrames.RemoveAt(0); }
                    }
                    Captured? observed = observedCapture.TryRead();
                    if (observed is null) { Thread.Yield(); continue; }
                    try
                    {
                        int best = int.MaxValue, selected = -1; long selectedClean = 0;
                        foreach (Captured candidateBase in cleanFrames) for (uint step = 0; step < 2; step++)
                        {
                            byte[] composed = raster.Draw(candidateBase.Pixels, requested, 160, 100, step, copyCursor: false);
                            try
                            {
                                int mismatched = 0;
                                for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
                                {
                                    int p = (y * 320 + x) * 4;
                                    for (int c = 0; c < 3; c++)
                                        if (Math.Abs(observed.Pixels[p + c] - composed[p + c]) > 1) { mismatched++; break; }
                                }
                                if (mismatched < best) { best = mismatched; selected = (int)step; selectedClean = candidateBase.Timestamp; }
                            }
                            finally { CryptographicOperations.ZeroMemory(composed); }
                        }
                        nativeFrames++; observations.Add(new { observed.Timestamp, best, selected, selectedClean });
                        if (best == 0)
                        {
                            matched++; matchedSteps.Add(selected);
                            if (matched == 1)
                            {
                                Assert.NotNull(firstClean);
                                byte[] output = raster.Draw(firstClean.Pixels, requested, 160, 100, (uint)selected, copyCursor: false);
                                try
                                {
                                    File.WriteAllBytes(Path.Combine(folder, "first-clean.png"), WicPngCodec.EncodeBgra(320, 200, firstClean.Pixels));
                                    File.WriteAllBytes(Path.Combine(folder, "first-composed.png"), WicPngCodec.EncodeBgra(320, 200, output));
                                }
                                finally { CryptographicOperations.ZeroMemory(output); }
                            }
                        }
                    }
                    finally { CryptographicOperations.ZeroMemory(observed.Pixels); }
                }
            }, TestContext.Current.CancellationToken);
            Assert.True(matched > 2, "No reliable native animation-step observations."); Assert.Equal(2, matchedSteps.Count);
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "matches.json"), JsonSerializer.Serialize(new
                { changingBackground, nativeFrames, matched, firstTimestamp = firstClean?.Timestamp, matchedSteps, observations }));
            foreach (Captured frame in cleanFrames) CryptographicOperations.ZeroMemory(frame.Pixels);
            if (firstClean is not null) CryptographicOperations.ZeroMemory(firstClean.Pixels);
            timer.Stop(); if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(requested);
        }
    });
}
