using System.Diagnostics;
using System.Numerics;
using SnapFusion.App.Diagnostics;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class OwnedScenePixelOracleTests
{
    [Theory]
    [InlineData(17, 17, 0)]
    [InlineData(23, 19, 4)]
    [InlineData(24, 21, 12)]
    [InlineData(25, 18, 0)]
    [InlineData(31, 19, 8)]
    [InlineData(32, 20, 0)]
    [InlineData(33, 21, 4)]
    [InlineData(63, 18, 12)]
    [InlineData(64, 19, 0)]
    [InlineData(65, 20, 4)]
    public void EveryInteriorPixelAndChannelMatchesTheOldByteReference(int width, int height, int padding)
    {
        var expected = new PixelColor(220, 40, 60, 173);
        var frame = Create(width, height, padding, expected);
        Assert.Null(ScalarReference(frame, expected));
        Assert.Null(VectorOracle(frame, expected));
        for (int y = 8; y < height - 8; y++)
        for (int x = 8; x < width - 8; x++)
        for (int channel = 0; channel < 4; channel++)
        {
            int index = y * frame.Stride + x * 4 + channel;
            frame.Bgra32[index] ^= 1;
            Assert.Equal(new PixelPoint(x, y), ScalarReference(frame, expected));
            Assert.Equal(ScalarReference(frame, expected), VectorOracle(frame, expected));
            frame.Bgra32[index] ^= 1;
        }
        // The random border and row padding already differ from the solid interior and must stay excluded.
        Assert.Null(VectorOracle(frame, expected));
    }

    [Fact]
    public void RandomMultipleDifferencesKeepTheSameFirstCoordinateAndNeverMutatePixels()
    {
        var random = new Random(20261111);
        for (int iteration = 0; iteration < 200; iteration++)
        {
            var expected = new PixelColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            var frame = Create(random.Next(17, 100), random.Next(17, 42), random.Next(4) * 4, expected);
            for (int change = 0; change < 12; change++) frame.Bgra32[random.Next(frame.Bgra32.Length)] ^= (byte)(1 << random.Next(8));
            byte[] before = frame.Bgra32.ToArray();
            Assert.Equal(ScalarReference(frame, expected), VectorOracle(frame, expected));
            Assert.Equal(before, frame.Bgra32);
        }
    }

    [Fact]
    public void FullPhysicalDesktopReferenceAndVectorOracleReportTheirOwnCost()
    {
        var expected = new PixelColor(220, 40, 60, 255);
        var frame = Create(2560, 1600, 0, expected);
        Assert.Null(ScalarReference(frame, expected));
        Assert.Null(VectorOracle(frame, expected));
        var scalarTimes = new List<double>(); var vectorTimes = new List<double>();
        for (int iteration = 0; iteration < 12; iteration++)
        {
            // Alternate order so the report does not always give the vector path a warmer cache.
            var clock = Stopwatch.StartNew();
            if ((iteration & 1) == 0) Assert.Null(ScalarReference(frame, expected));
            else Assert.Null(VectorOracle(frame, expected));
            double first = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            if ((iteration & 1) == 0) Assert.Null(VectorOracle(frame, expected));
            else Assert.Null(ScalarReference(frame, expected));
            double second = clock.Elapsed.TotalMilliseconds;
            if (iteration < 3) continue;
            scalarTimes.Add((iteration & 1) == 0 ? first : second);
            vectorTimes.Add((iteration & 1) == 0 ? second : first);
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"Owned-scene oracle 2560x1600 border8 all4channels;hardware={Vector.IsHardwareAccelerated};lanes={Vector<uint>.Count};warm=9;scalarMedianMs={scalarTimes.Order().ElementAt(4):F3};vectorMedianMs={vectorTimes.Order().ElementAt(4):F3}");
        // This is diagnostic cost, not product speed. The desktop latency test keeps the oracle inside its original timer.
    }

    private static CaptureFrame Create(int width, int height, int padding, PixelColor expected)
    {
        int stride = width * 4 + padding;
        byte[] pixels = new byte[stride * height]; new Random(width * 1000 + height).NextBytes(pixels);
        for (int y = 8; y < height - 8; y++) for (int x = 8; x < width - 8; x++)
        {
            int p = y * stride + x * 4;
            pixels[p] = expected.B; pixels[p + 1] = expected.G; pixels[p + 2] = expected.R; pixels[p + 3] = expected.A;
        }
        return new CaptureFrame(new PixelPoint(-37, 21), width, height, stride, pixels);
    }

    private static PixelPoint? VectorOracle(CaptureFrame frame, PixelColor expected)
    {
        int index = ExactScenePixelVerifier.FindFirstMismatch(frame, expected);
        return index < 0 ? null : new PixelPoint(index % frame.Width, index / frame.Width);
    }

    private static PixelPoint? ScalarReference(CaptureFrame frame, PixelColor expected)
    {
        for (int y = 8; y < frame.Height - 8; y++) for (int x = 8; x < frame.Width - 8; x++)
        {
            int p = y * frame.Stride + x * 4;
            if (frame.Bgra32[p] != expected.B || frame.Bgra32[p + 1] != expected.G ||
                frame.Bgra32[p + 2] != expected.R || frame.Bgra32[p + 3] != expected.A) return new PixelPoint(x, y);
        }
        return null;
    }
}
