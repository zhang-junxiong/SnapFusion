using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Unit;

public sealed class WindowCaptureMarginsTests
{
    [Fact]
    public void AsymmetricPhysicalMarginsPreserveNegativeOriginsAndBaseCandidate()
    {
        var candidate = new WindowCandidate(1, new(-80, -30, 60, 40), false);
        var margins = new WindowCaptureMargins(3, 7, 11, 19);
        Assert.Equal(new PixelRect(-83, -37, 74, 66), margins.ApplyTo(candidate, new(-200, -200, 400, 400)));
        Assert.Equal(new PixelRect(-80, -30, 60, 40), candidate.Bounds);
        Assert.Equal(candidate.Bounds, default(WindowCaptureMargins).ApplyTo(candidate, new(-200, -200, 400, 400)));
    }

    [Fact]
    public void ConfiguredEdgesCannotEnlargeTheFrozenSourceOrAChildWindow()
    {
        var source = new PixelRect(-100, -50, 200, 100);
        var candidate = new WindowCandidate(1, new(-95, -48, 190, 96), false);
        var margins = new WindowCaptureMargins(512, 512, 512, 512);
        Assert.Equal(source, margins.ApplyTo(candidate, source));
        Assert.Equal(candidate.Bounds, margins.ApplyTo(candidate with { IsChild = true }, source));
        Assert.True(margins.ApplyTo(new(2, new(110, 0, 5, 5), false), source).IsEmpty);
    }

    [Theory]
    [InlineData(int.MinValue, int.MinValue)]
    [InlineData(int.MaxValue - 100, int.MaxValue - 100)]
    public void ExpansionClampsBeforeConvertingExtremeCoordinatesToInt(int x, int y)
    {
        var source = new PixelRect(x, y, 100, 100);
        Assert.Equal(source, new WindowCaptureMargins(512, 512, 512, 512).ApplyTo(new(1, source, false), source));
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(0, 513, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, int.MaxValue)]
    public void InvalidMarginsAreRejected(int left, int top, int right, int bottom) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowCaptureMargins(left, top, right, bottom));
}
