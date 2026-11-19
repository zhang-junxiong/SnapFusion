using System.Security.Cryptography;
using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public void SharedWindowsWaitCursorSnapshotsPreserveEveryRealStepAndTheSharedHandle()
    {
        nint shared = RasterLoadCursor(0, 32514); Assert.NotEqual(0, shared);
        var descriptor = NativeCursorRaster.Describe(shared); int totalSteps = 0; bool visible = false;
        for (int round = 0; round < 2; round++)
        {
            using var original = new NativeCursorRaster(shared); AnimatedCursorFrames? frames = null;
            NativeCursorRaster? stationary = null; nint stationaryCopy = 0;
            try
            {
                if (original.IsAnimated) frames = AnimatedCursorFrames.Create(shared, original);
                else
                {
                    stationaryCopy = RasterCopyIcon(shared); Assert.NotEqual(0, stationaryCopy); Assert.NotEqual(shared, stationaryCopy);
                    stationary = new NativeCursorRaster(stationaryCopy); Assert.False(stationary.IsAnimated);
                }
                int count = frames?.Count ?? 1; totalSteps += count;
                Assert.Equal(original.FrameCount, count);
                if (frames is not null) Assert.InRange(frames.PeakPixelBytes, 1, AnimatedCursorFrames.MaximumPixelBytes);
                for (uint step = 0; step < count; step++)
                {
                    NativeCursorRaster snapshot = frames?[step].Raster ?? stationary!;
                    int width = Math.Max(original.Width, snapshot.Width) + 16, height = Math.Max(original.Height, snapshot.Height) + 16;
                    byte[] background = new byte[width * height * 4];
                    for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                    {
                        int p = (y * width + x) * 4;
                        background[p] = (byte)((x * 37 + y * 3 + 11) & 255); background[p + 1] = (byte)((x * 5 + y * 31 + 41) & 255);
                        background[p + 2] = (byte)((x * 13 + y * 7 + 91) & 255); background[p + 3] = 255;
                    }
                    byte[]? expected = null, actual = null, patch = null;
                    try
                    {
                        using var reference = new CursorRasterPoc(width, height);
                        expected = reference.Draw(background, shared, 8 + original.HotX, 8 + original.HotY, step, copyCursor: false);
                        actual = background.ToArray(); patch = snapshot.Render(background, width, height, 8, 8, 0);
                        snapshot.Apply(actual, width, height, 8, 8, patch);
                        Assert.Equal(expected, actual); visible |= !expected.AsSpan().SequenceEqual(background);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(background); if (expected is not null) CryptographicOperations.ZeroMemory(expected);
                        if (actual is not null) CryptographicOperations.ZeroMemory(actual); if (patch is not null) CryptographicOperations.ZeroMemory(patch);
                    }
                }
                TestContext.Current.TestOutputHelper!.WriteLine($"Shared IDC_WAIT round={round};animated={original.IsAnimated};steps={count};geometry={descriptor};ownedPeakBytes={frames?.PeakPixelBytes ?? 0}");
            }
            finally { frames?.Dispose(); stationary?.Dispose(); if (stationaryCopy != 0) RasterDestroyCursor(stationaryCopy); }
            Assert.Equal(descriptor, NativeCursorRaster.Describe(shared));
        }
        Assert.True(totalSteps >= 2); Assert.True(visible, "The actual shared Wait resource rendered no visible pointer pixels.");
        // LoadCursor returns a shared system object. It must never be passed to DestroyCursor.
    }
}
