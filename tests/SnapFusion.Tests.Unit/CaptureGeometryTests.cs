using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using Xunit;

namespace SnapFusion.Tests.Unit;

public sealed class CaptureGeometryTests
{
    [Fact]
    public void NegativeCoordinateDesktopUsesExclusiveEdges()
    {
        var desktop = new PixelRect(-1920, -200, 4480, 1640);
        Assert.True(desktop.Contains(new PixelPoint(-1920, -200)));
        Assert.True(desktop.Contains(new PixelPoint(2559, 1439)));
        Assert.False(desktop.Contains(new PixelPoint(2560, 1440)));
        Assert.Equal(2560, desktop.Right);
        Assert.Equal(1440, desktop.Bottom);
    }

    [Fact]
    public void IntersectClipsAcrossZeroAndHandlesDisjointRegions()
    {
        var left = new PixelRect(-1920, 0, 1920, 1080);
        var crossMonitor = new PixelRect(-100, 100, 200, 300);
        Assert.Equal(new PixelRect(-100, 100, 100, 300), left.Intersect(crossMonitor));
        Assert.True(left.Intersect(new PixelRect(100, 100, 30, 30)).IsEmpty);
        Assert.True(left.Intersect(new PixelRect(0, 0, 100, 100)).IsEmpty);
    }

    [Fact]
    public void ClampMovesDisconnectedPinBackToVisibleDesktop()
    {
        var visible = new PixelRect(0, 0, 1920, 1040);
        Assert.Equal(new PixelRect(0, 20, 400, 300), new PixelRect(-1900, 20, 400, 300).ClampInside(visible));
        Assert.Equal(new PixelRect(1520, 740, 400, 300), new PixelRect(2500, 1800, 400, 300).ClampInside(visible));
        Assert.Equal(visible, new PixelRect(-200, -200, 8000, 4000).ClampInside(visible));
    }

    [Fact]
    public void ReverseDraggingNormalizesRectangle()
    {
        Assert.Equal(new PixelRect(-30, -40, 150, 240),
            PixelRect.FromPoints(new PixelPoint(120, 200), new PixelPoint(-30, -40)));
    }

    [Fact]
    public void InvalidGeometryCannotOverflowOrCreateNegativeDimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelRect(0, 0, -1, 1));
        Assert.Throws<OverflowException>(() => new PixelRect(int.MaxValue, 0, 1, 1));
        Assert.Throws<OverflowException>(() => PixelRect.FromEdges(int.MinValue, 0, int.MaxValue, 1));
    }

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    public void WindowLocalDpiRoundTripPreservesNegativePhysicalPixels(double dpi)
    {
        var origin = new PixelPoint(-2560, -200);
        var physical = new PixelPoint(-1923, 417);
        var dip = DpiTransform.PhysicalToLocalDip(physical, origin, dpi, dpi);
        Assert.Equal(physical, DpiTransform.LocalDipToPhysical(dip.X, dip.Y, origin, dpi, dpi));
    }

    [Fact]
    public void DpiCoordinatesUseWindowOriginAndIndependentAxes()
    {
        var origin = new PixelPoint(-3840, -500);
        var dip = DpiTransform.PhysicalToLocalDip(new PixelPoint(-3640, -200), origin, 192, 144);
        Assert.Equal((100d, 200d), dip);
        Assert.Throws<ArgumentOutOfRangeException>(() => DpiTransform.PhysicalToLocalDip(origin, origin, 0, 96));
        Assert.Throws<ArgumentOutOfRangeException>(() => DpiTransform.LocalDipToPhysical(double.NaN, 0, origin, 96, 96));
    }

    [Fact]
    public void PixelSamplingPreservesBgraOrderAndPhysicalOrigin()
    {
        var frame = new CaptureFrame(new PixelPoint(-2, -1), 2, 1, 8,
            [0x30, 0x20, 0x10, 0xFF, 0xC0, 0xB0, 0xA0, 0xFF]);
        Assert.Equal("#102030", frame.GetPixel(new PixelPoint(-2, -1)).Hex);
        Assert.Equal(new PixelColor(0xA0, 0xB0, 0xC0, 0xFF), frame.GetPixel(new PixelPoint(-1, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.GetPixel(new PixelPoint(0, -1)));
    }

    [Fact]
    public void CropCopiesCorrectRowsAndDoesNotAliasSource()
    {
        var frame = new CaptureFrame(new PixelPoint(-2, -2), 2, 2, 12,
            [1, 2, 3, 255, 4, 5, 6, 255, 99, 99, 99, 99,
             7, 8, 9, 255, 10, 11, 12, 255, 99, 99, 99, 99]);
        var crop = frame.Crop(new PixelRect(-1, -2, 1, 2));
        Assert.Equal(new byte[] { 4, 5, 6, 255, 10, 11, 12, 255 }, crop.Bgra32);
        Assert.Equal(4, crop.Stride);
        Assert.Equal(new PixelPoint(-1, -2), crop.Origin);
        crop.Bgra32[0] = 200;
        Assert.Equal(4, frame.Bgra32[4]);
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.Crop(new PixelRect(-3, -2, 1, 1)));
    }

    [Theory]
    [InlineData(0, 0, 640, 480, 0)]
    [InlineData(0, 15, 640, 300, 0)]
    [InlineData(0, 15, 640, 300, 12)]
    [InlineData(30, 40, 600, 400, 16)]
    public void LargeCropsCopyEveryChannelWithoutIncludingAdjacentRowsOrPadding(int x,int y,int width,int height,int padding)
    {
        int stride=640*4+padding;
        var data=new byte[480*stride];
        new Random(712).NextBytes(data);
        var frame=new CaptureFrame(new(-640,-90),640,480,stride,data);
        var crop=frame.Crop(new(-640+x,-90+y,width,height));
        Assert.NotSame(data,crop.Bgra32);
        Assert.Equal(width*height*4,crop.Bgra32.Length);
        for(int row=0;row<height;row++)
            Assert.True(data.AsSpan(stride*(row+y)+x*4,width*4).SequenceEqual(crop.Bgra32.AsSpan(row*width*4,width*4)));
    }

    [Fact]
    public void FrameRejectsMalformedBuffersAndStrides()
    {
        Assert.Throws<ArgumentException>(() => new CaptureFrame(default, 2, 2, 8, new byte[15]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureFrame(default, 2, 1, 4, new byte[4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureFrame(default, 1, 1, 5, new byte[5]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureFrame(default, 0, 1, 0, []));
    }
}
