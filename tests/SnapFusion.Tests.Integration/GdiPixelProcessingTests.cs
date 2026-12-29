using System.Diagnostics;
using System.Numerics;
using SnapFusion.Capture.Windows;

namespace SnapFusion.Tests.Integration;

public sealed class GdiPixelProcessingTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(16383)]
    [InlineData(16384)]
    [InlineData(16385)]
    [InlineData(65537)]
    public void PreservesRgbExactlyAcrossVectorAndCancellationBlockBoundaries(int pixelCount)
    {
        byte[] actual = new byte[pixelCount * 4];
        new Random(701 + pixelCount).NextBytes(actual);
        byte[] expected = actual.ToArray();
        byte[] independent = new byte[actual.Length];
        byte[] before = actual.ToArray();
        bool black = ScalarReference(expected, TestContext.Current.CancellationToken);
        Assert.Equal(black, GdiCaptureProvider.CopyOpaque(actual, independent, TestContext.Current.CancellationToken));
        Assert.Equal(before, actual);
        Assert.Equal(expected, independent);
        Assert.Equal(black, GdiCaptureProvider.NormalizeBgra32(actual, TestContext.Current.CancellationToken));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BlackDetectionIgnoresReservedAlphaAndFindsAnySingleRgbBit()
    {
        const int count = 16385;
        byte[] original = new byte[count * 4];
        for (int i = 0; i < count; i++) original[i * 4 + 3] = (byte)(i * 37);
        byte[] black = original.ToArray();
        Assert.True(GdiCaptureProvider.NormalizeBgra32(black, TestContext.Current.CancellationToken));
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(0, black[i * 4]); Assert.Equal(0, black[i * 4 + 1]); Assert.Equal(0, black[i * 4 + 2]);
            Assert.Equal(255, black[i * 4 + 3]);
        }
        foreach (int pixel in new[] { 0, Vector<uint>.Count - 1, Vector<uint>.Count, 16383, 16384 })
        foreach (int channel in new[] { 0, 1, 2 })
        {
            byte[] nonBlack = original.ToArray(); nonBlack[pixel * 4 + channel] = 1;
            Assert.False(GdiCaptureProvider.NormalizeBgra32(nonBlack, TestContext.Current.CancellationToken));
            Assert.Equal(1, nonBlack[pixel * 4 + channel]);
        }
    }

    [Fact]
    public void CancellationAndMalformedInputCannotExposeAPartiallyAcceptedBuffer()
    {
        byte[] pixels = [1, 2, 3, 4, 5, 6, 7, 8], original = pixels.ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => GdiCaptureProvider.NormalizeBgra32(pixels, cancellation.Token));
        Assert.Equal(original, pixels);
        byte[] malformed = [1, 2, 3];
        Assert.Throws<ArgumentException>(() => GdiCaptureProvider.NormalizeBgra32(malformed, TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3 }, malformed);
    }

    [Fact]
    public void FullDesktopPixelsMatchTheIndependentReferenceAndReportPostprocessingCost()
    {
        const int width = 2560, height = 1600;
        byte[] original = new byte[width * height * 4]; new Random(20261111).NextBytes(original);
        byte[] scalar = original.ToArray(), vector = original.ToArray();
        Assert.Equal(ScalarReference(scalar, TestContext.Current.CancellationToken),
            GdiCaptureProvider.NormalizeBgra32(vector, TestContext.Current.CancellationToken));
        Assert.Equal(scalar, vector);
        var scalarTimes = new List<double>(); var vectorTimes = new List<double>();
        for (int iteration = 0; iteration < 12; iteration++)
        {
            original.CopyTo(scalar, 0); original.CopyTo(vector, 0);
            var clock = Stopwatch.StartNew(); ScalarReference(scalar, TestContext.Current.CancellationToken);
            double scalarMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart(); GdiCaptureProvider.NormalizeBgra32(vector, TestContext.Current.CancellationToken);
            double vectorMs = clock.Elapsed.TotalMilliseconds;
            if (iteration >= 3) { scalarTimes.Add(scalarMs); vectorTimes.Add(vectorMs); }
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"BGRA 2560x1600;vectorHardware={Vector.IsHardwareAccelerated};lanes={Vector<uint>.Count};warm=9;scalarMedianMs={scalarTimes.Order().ElementAt(4):F3};vectorMedianMs={vectorTimes.Order().ElementAt(4):F3};scalarSamples={string.Join(',', scalarTimes.Select(value => value.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)))};vectorSamples={string.Join(',', vectorTimes.Select(value => value.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)))}");
        // End-to-end capture still owns the 160/200 ms gates. This diagnostic reports only
        // the replaced postprocessing step and does not claim a desktop latency result.
    }

    private static bool ScalarReference(byte[] buffer, CancellationToken cancellationToken)
    {
        bool black = true;
        for (int offset = 0; offset < buffer.Length; offset += 4)
        {
            if ((offset & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            black &= (buffer[offset] | buffer[offset + 1] | buffer[offset + 2]) == 0;
            buffer[offset + 3] = 255;
        }
        return black;
    }
}
