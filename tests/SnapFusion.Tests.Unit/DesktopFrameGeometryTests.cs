using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Unit;

public sealed class DesktopFrameGeometryTests
{
    [Theory]
    [InlineData(DesktopRotation.Identity, 2, 1, 3, 2)]
    [InlineData(DesktopRotation.Rotate90, 1, 3, 2, 3)]
    [InlineData(DesktopRotation.Rotate180, 3, 3, 3, 2)]
    [InlineData(DesktopRotation.Rotate270, 3, 2, 2, 3)]
    public void PhysicalRegionMapsToTheCorrectUnrotatedGpuBox(DesktopRotation rotation, int left, int top, int width, int height) =>
        Assert.Equal(new DesktopSourceBounds(left, top, width, height), DesktopFrameGeometry.SourceBounds(8, 6, 2, 1, 3, 2, rotation));

    [Theory]
    [InlineData(DesktopRotation.Identity, 3, 2, "ABCDEF")]
    [InlineData(DesktopRotation.Rotate90, 2, 3, "DAEBFC")]
    [InlineData(DesktopRotation.Rotate180, 3, 2, "FEDCBA")]
    [InlineData(DesktopRotation.Rotate270, 2, 3, "CFBEAD")]
    public void PaddedGpuRowsRotateIntoIndependentPhysicalPixelGoldens(DesktopRotation rotation, int width, int height, string golden)
    {
        byte[] source = Enumerable.Repeat((byte)0xEE, 32).ToArray();
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 3; x++)
            {
                int p = y * 16 + x * 4; byte value = (byte)('A' + y * 3 + x);
                source[p] = value; source[p + 1] = (byte)(value + 10); source[p + 2] = (byte)(value + 20); source[p + 3] = 255;
            }
        byte[] destination = new byte[width * height * 4];
        DesktopFrameGeometry.CopyRotated(source, 3, 2, 16, destination, width, height, rotation, TestContext.Current.CancellationToken);
        byte[] expected = golden.SelectMany(value => new byte[] { (byte)value, (byte)(value + 10), (byte)(value + 20), 255 }).ToArray();
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void InvalidBoundsAndMismatchedRotationCannotReadBeyondTheRoi()
    {
        Assert.Throws<ArgumentException>(() => DesktopFrameGeometry.SourceBounds(8, 6, -1, 0, 2, 2, DesktopRotation.Identity));
        Assert.Throws<ArgumentException>(() => DesktopFrameGeometry.SourceBounds(8, 6, 7, 0, 2, 2, DesktopRotation.Identity));
        byte[] target = new byte[24];
        Assert.Throws<ArgumentException>(() => DesktopFrameGeometry.CopyRotated(new byte[24], 3, 2, 12, target,
            3, 2, DesktopRotation.Rotate90, TestContext.Current.CancellationToken));
        Assert.Equal(new byte[24], target);
    }
}
