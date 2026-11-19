using System.IO;
using System.Security.Cryptography;
using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnimatedCursorSnapshotsPreserveGeometryAndOutliveTheirSource(bool differentDimensions)
    {
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "owned.ani");
        var geometry = differentDimensions ? new[] { (24, 16, 2, 3), (64, 48, 2, 3) } : new[] { (32, 32, 2, 3), (32, 32, 21, 17) };
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: geometry, opaqueEdges: true));
        nint parent = GeometryLoadImage(0, path, 2, 0, 0, 0x50); Assert.NotEqual(0, parent);
        AnimatedCursorFrames? frames = null; byte[] background = SolidRecordingBackground(); var hashes = new List<string>();
        try
        {
            using (var original = new NativeCursorRaster(parent)) frames = AnimatedCursorFrames.Create(parent, original);
            Assert.Equal(2, frames.Count); Assert.True(frames.RequiresSoftwareComposition);
            Assert.InRange(frames.PeakPixelBytes, 1, AnimatedCursorFrames.MaximumPixelBytes);
            for (uint step = 0; step < 2; step++)
            {
                var renderer = frames[step].Raster; var raw = geometry[step];
                Assert.False(renderer.IsAnimated); Assert.Equal(ScaledFixtureHotspot(raw.Item3, renderer.Width, raw.Item1), renderer.HotX);
                Assert.Equal(ScaledFixtureHotspot(raw.Item4, renderer.Height, raw.Item2), renderer.HotY);
                byte[] patch = renderer.Render(background, 320, 200, 100, 80, 0);
                try { hashes.Add(Convert.ToHexString(SHA256.HashData(patch))); }
                finally { CryptographicOperations.ZeroMemory(patch); }
            }
            Assert.True(RasterDestroyCursor(parent)); parent = 0;
            for (uint step = 0; step < 2; step++)
            {
                byte[] patch = frames[step].Raster.Render(background, 320, 200, 100, 80, 0);
                try { Assert.Equal(hashes[(int)step], Convert.ToHexString(SHA256.HashData(patch))); }
                finally { CryptographicOperations.ZeroMemory(patch); }
            }
            frames.Dispose(); Assert.Equal(0, frames.PeakPixelBytes);
        }
        finally { frames?.Dispose(); if (parent != 0) RasterDestroyCursor(parent); CryptographicOperations.ZeroMemory(background); }
    }

    [Fact]
    public void AnimatedCursorSnapshotsRejectIndistinguishableImagesAtDifferentHotspots()
    {
        using var directory = new TestDirectory(); string path = Path.Combine(directory.Path, "ambiguous.ani");
        File.WriteAllBytes(path, CreateTwoFrameCursor(geometry: [(32, 32, 2, 3), (32, 32, 21, 17)], opaqueEdges: true, sameImages: true));
        nint parent = GeometryLoadImage(0, path, 2, 0, 0, 0x50); Assert.NotEqual(0, parent);
        try
        {
            using var original = new NativeCursorRaster(parent);
            var error = Assert.Throws<DesktopCaptureException>(() => AnimatedCursorFrames.Create(parent, original));
            Assert.Equal("CURSOR_CAPTURE_UNAVAILABLE", error.Code);
        }
        finally { RasterDestroyCursor(parent); }
    }
}
