using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Png;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    // The native 96-DPI reference scales a 24px cursor's hotspot 2 to 3 at 32px,
    // not the truncated 2. Keep the independent pixel comparison below exact.
    // Use nearest-integer scaling (positive ties up), consistent with MulDiv.
    private static int ScaledFixtureHotspot(int value, int targetSize, int sourceSize) =>
        checked((int)Math.Round((double)value * targetSize / sourceSize, MidpointRounding.AwayFromZero));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task WindowCursorCompositionMatchesNativeAnimationGeometry(bool differentDimensions, bool changingBackground) => OnSta(async () =>
    {
        var initial = ReadRecordingCursor(); Assert.SkipWhen(initial.Flags != 1, "The owned fixture requires a visible stationary pointer.");
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "geometry.ani");
        var geometry = differentDimensions ? new[] { (24, 16, 2, 3), (64, 48, 2, 3) } : new[] { (32, 32, 2, 3), (32, 32, 21, 17) };
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: geometry, opaqueEdges: true));
        nint cursor = MatchLoadCursorFromFile(path); Assert.NotEqual(0, cursor);
        using var ownedWpf = CursorInteropHelper.Create(new BorrowedMatchCursor(cursor));
        var fixture = FixtureAtCursor(initial); fixture.Cursor = ownedWpf; fixture.Topmost = true; nint restored = 0;
        int backgroundMarker = 19;
        var backgroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(19) };
        backgroundTimer.Tick += (_, _) => fixture.Background = new SolidColorBrush(Color.FromRgb((byte)Math.Min(220, ++backgroundMarker), 70, 90));
        string evidence = Path.Combine(Environment.GetEnvironmentVariable("SNAPFUSION_WINDOW_CURSOR_COMPOSITION_EVIDENCE") ??
            Path.Combine(Path.GetTempPath(), "SnapFusion-window-cursor-evidence"),
            (differentDimensions ? "sizes-" : changingBackground ? "hotspots-dynamic-" : "hotspots-") + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence); var observations = new List<object>(); var references = new Dictionary<int, Captured>();
        object? resource = null; string? failure = null; var mismatches = new List<object>(); var rejectedNative = new List<object>();
        var observedMarkers = new HashSet<int>(); int previousMarker = -1; long previousTimestamp = 0;
        TestContext.Current.TestOutputHelper!.WriteLine("Window cursor geometry evidence: " + evidence);
        try
        {
            RecordPackagedCursorAssemblyIdentity(evidence);
            fixture.Show(); nint hwnd = new WindowInteropHelper(fixture).Handle;
            Assert.True(CursorSetWindowPos(hwnd, 0, initial.Position.X - 160, initial.Position.Y - 100, 320, 200, 0x14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); restored = DuplicationSetCursor(cursor);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException();
                using (var raster = new NativeCursorRaster(cursor)) resource = new { raster.Width, raster.Height, raster.HotX, raster.HotY, raster.FrameCount };
                var stableSamples = new Dictionary<int, int>();
                using (var native = new WgcCapture(hwnd, captureCursor: true))
                {
                    var timeout = Stopwatch.StartNew();
                    // The first native frame can still carry the preceding animation
                    // phase's hotspot. Keep that evidence and establish an independent
                    // recurring-phase baseline before checking the product's cold start.
                    while (timeout.Elapsed < TimeSpan.FromSeconds(1))
                    {
                        TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                        Captured? frame = native.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                        var shape = Geometry(frame.Pixels);
                        Save(frame, "native", shape.Phase, false);
                        if (shape.Phase < 0) { CryptographicOperations.ZeroMemory(frame.Pixels); continue; }
                        var raw = geometry[shape.Phase]; int expectedLeft = 160 - ScaledFixtureHotspot(raw.Item3, shape.Width, raw.Item1);
                        int expectedTop = 100 - ScaledFixtureHotspot(raw.Item4, shape.Height, raw.Item2);
                        if (shape.Left != expectedLeft || shape.Top != expectedTop)
                        {
                            rejectedNative.Add(new { frame.Timestamp, shape.Phase, shape.Left, shape.Top, shape.Width, shape.Height, expectedLeft, expectedTop });
                            CryptographicOperations.ZeroMemory(frame.Pixels); continue;
                        }
                        if (references.Remove(shape.Phase, out Captured? prior))
                        {
                            stableSamples[shape.Phase] = WindowInteriorEquals(prior.Pixels, frame.Pixels) ? stableSamples[shape.Phase] + 1 : 1;
                            CryptographicOperations.ZeroMemory(prior.Pixels);
                        }
                        else stableSamples[shape.Phase] = 1;
                        references.Add(shape.Phase, frame);
                    }
                }
                Assert.Equal(2, references.Count);
                Assert.All(stableSamples.Values, count => Assert.True(count >= 3, "The native animation geometry did not establish a recurring stable baseline."));
                if (changingBackground) fixture.Dispatcher.Invoke(backgroundTimer.Start);
                for (int session = 0; session < 4; session++)
                {
                    using var capture = new WindowCursorCapture(hwnd); var seen = new HashSet<int>(); bool first = true;
                    var duration = Stopwatch.StartNew();
                    while (duration.Elapsed < TimeSpan.FromMilliseconds(500))
                    {
                        TestContext.Current.CancellationToken.ThrowIfCancellationRequested(); VerifyCursorRemainsOverFixture(initial, hwnd);
                        Captured? frame = capture.TryRead(); if (frame is null) { Thread.Yield(); continue; }
                        try
                        {
                            var shape = Geometry(frame.Pixels); Save(frame, $"session-{session:D2}" + (first ? "-first" : ""), shape.Phase, capture.HasHandedOff);
                            Assert.True(shape.Phase >= 0, "The recorded animation frame has no real cursor pixels.");
                            Assert.True(frame.Timestamp > previousTimestamp, "Recorded timestamps must increase across every output and cold session.");
                            previousTimestamp = frame.Timestamp;
                            byte[] expected = references[shape.Phase].Pixels;
                            if (changingBackground)
                            {
                                int corner = (10 * 320 + 10) * 4;
                                Color color = Color.FromRgb(frame.Pixels[corner + 2], frame.Pixels[corner + 1], frame.Pixels[corner]);
                                if (color == Color.FromRgb(220, 40, 60))
                                    Assert.True(previousMarker < 0, "The original preserved background cannot reappear after a newer marker.");
                                else
                                {
                                    Assert.Equal((byte)70, color.G); Assert.Equal((byte)90, color.B); Assert.InRange(color.R, (byte)20, (byte)220);
                                    Assert.True(color.R >= previousMarker, $"Clean window content regressed from marker {previousMarker} to {color.R}.");
                                    previousMarker = color.R; observedMarkers.Add(color.R);
                                }
                                expected = SolidRecordingBackground(color);
                                // Both owned CUR images are opaque rectangles. Copy only the independently
                                // observed native glyph at its known correct hotspot onto the current scene.
                                // No product renderer or native misposition participates in this oracle.
                                var referenceShape = Geometry(references[shape.Phase].Pixels);
                                for (int y = referenceShape.Top; y < referenceShape.Top + referenceShape.Height; y++)
                                {
                                    int start = (y * 320 + referenceShape.Left) * 4;
                                    references[shape.Phase].Pixels.AsSpan(start, referenceShape.Width * 4).CopyTo(expected.AsSpan(start));
                                }
                            }
                            try
                            {
                                if (!WindowInteriorEquals(expected, frame.Pixels))
                                    mismatches.Add(new { session, first, frame.Timestamp, shape.Phase, shape.Left, shape.Top });
                            }
                            finally { if (changingBackground) CryptographicOperations.ZeroMemory(expected); }
                            Assert.InRange(capture.FirstAnimationObservationDelayTicks, 0, WindowCursorCapture.MaximumFirstAnimationObservationTicks);
                            Assert.True(capture.UsesSoftwareCursorComposition); Assert.False(capture.HasHandedOff);
                            Assert.InRange(capture.CursorResourcePixelBytes, 1, AnimatedCursorFrames.MaximumPixelBytes);
                            first = false; seen.Add(shape.Phase);
                        }
                        finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
                    }
                    Assert.False(first); Assert.Equal(2, seen.Count); Assert.True(capture.UsesSoftwareCursorComposition);
                }
                Assert.Empty(mismatches);
                if (changingBackground) Assert.True(observedMarkers.Count >= 3, "The software ANI path must preserve multiple actual background changes.");

                void Save(Captured frame, string phase, int animation, bool handoff)
                {
                    string filename = $"{observations.Count:D3}-{phase}.png";
                    File.WriteAllBytes(Path.Combine(evidence, filename), WicPngCodec.EncodeBgra(320, 200, frame.Pixels));
                    var shape = Geometry(frame.Pixels);
                    observations.Add(new { phase, filename, animation, handoff, frame.Timestamp, shape.Left, shape.Top, shape.Width, shape.Height,
                        effectiveHotspotX = 160 - shape.Left, effectiveHotspotY = 100 - shape.Top,
                        cornerB = frame.Pixels[(10 * 320 + 10) * 4], cornerG = frame.Pixels[(10 * 320 + 10) * 4 + 1], cornerR = frame.Pixels[(10 * 320 + 10) * 4 + 2] });
                }
            }, TestContext.Current.CancellationToken);
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            backgroundTimer.Stop();
            try { await File.WriteAllTextAsync(Path.Combine(evidence, "geometry.json"), JsonSerializer.Serialize(new { differentDimensions, changingBackground, observedMarkers, resource, failure, rejectedNative, mismatches, observations }), CancellationToken.None); }
            finally
            {
                foreach (Captured frame in references.Values) CryptographicOperations.ZeroMemory(frame.Pixels);
                if (restored != 0) DuplicationSetCursor(restored); fixture.Close(); RasterDestroyCursor(cursor);
            }
        }

        static (int Phase, int Left, int Top, int Width, int Height) Geometry(byte[] pixels)
        {
            int orange = 0, blue = 0, left = 320, top = 200, right = 0, bottom = 0;
            for (int y = 8; y < 192; y++) for (int x = 8; x < 312; x++)
            {
                int p = (y * 320 + x) * 4;
                bool first = pixels[p + 2] > 150 && pixels[p + 1] < 150 && pixels[p] < 50;
                bool second = pixels[p + 2] < 50 && pixels[p + 1] > 130 && pixels[p] > 160;
                if (!first && !second) continue;
                if (first) orange++; else blue++;
                left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
            }
            return (Math.Max(orange, blue) < 100 ? -1 : orange > blue ? 0 : 1, left, top, right - left, bottom - top);
        }
    });
}
