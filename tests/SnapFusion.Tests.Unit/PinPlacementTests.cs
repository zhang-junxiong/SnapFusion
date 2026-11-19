using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Unit;

public sealed class PinPlacementTests
{
    [Theory]
    [InlineData(8000, 4000, 7680, 4280, 16000000)]
    [InlineData(4000, 8000, 4280, 7680, 16000000)]
    [InlineData(4001, 4000, 8000, 8000, 16000000)]
    [InlineData(100, 320000, 7680, 4280, 16000000)]
    [InlineData(320000, 100, 4280, 7680, 16000000)]
    [InlineData(1, 32000000, 100, 100000, 16000000)]
    [InlineData(32000000, 1, 100000, 100, 16000000)]
    [InlineData(7, 11, 100, 100, 1)]
    public void InitialPlacementFitsScreenNativeAxesAndRoundedArea(int width, int height, int workWidth, int workHeight, long budget)
    {
        var work = new PixelRect(-workWidth, -workHeight, workWidth, workHeight);
        var result = PinPlacement.Fit(width, height, new(int.MaxValue, int.MinValue), work, budget);
        Assert.True(work.Contains(result.Bounds)); Assert.InRange(result.Zoom, double.Epsilon, 1);
        Assert.InRange(result.Bounds.Width, 1, 32767); Assert.InRange(result.Bounds.Height, 1, 32767);
        Assert.InRange((long)result.Bounds.Width * result.Bounds.Height, 1, budget);
        Assert.Equal(Math.Max(1, (int)Math.Round(width * result.Zoom)), result.Bounds.Width);
        Assert.Equal(Math.Max(1, (int)Math.Round(height * result.Zoom)), result.Bounds.Height);
    }

    [Fact]
    public void OrdinaryPinsKeepOriginalScaleAndRequestedOrigin()
    {
        var expected = new PixelRect(-1700, 40, 640, 360);
        var placement = PinPlacement.Fit(640, 360, expected.Origin, new(-1920, 0, 1920, 1040), 16000000);
        Assert.Equal(1, placement.Zoom); Assert.Equal(expected, placement.Bounds);
    }

    [Fact]
    public void RoundedAreaNeverExceedsBudgetAcrossSmallAndLargeAspectRatios()
    {
        var random = new Random(3521);
        for (int index = 0; index < 2000; index++)
        {
            int width = random.Next(1, 100000), height = random.Next(1, 100000);
            long budget = random.Next(1, 16000001); var work = new PixelRect(-50000, -50000, 100000, 100000);
            var fit = PinPlacement.Fit(width, height, new(0, 0), work, budget);
            Assert.InRange((long)fit.Bounds.Width * fit.Bounds.Height, 1, budget);
            Assert.InRange(fit.Bounds.Width, 1, 32767); Assert.InRange(fit.Bounds.Height, 1, 32767);
            Assert.True(work.Contains(fit.Bounds)); Assert.InRange(fit.Zoom, double.Epsilon, 1);
        }
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void InvalidSourceOrBudgetIsRejected(int width, int height, long budget) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PinPlacement.Fit(width, height, new(0, 0), new(0, 0, 100, 100), budget));

    [Fact]
    public void EmptyWorkAreaIsRejected() => Assert.Throws<ArgumentException>(() =>
        PinPlacement.Fit(100, 100, new(0, 0), new(0, 0, 0, 100), 16000000));
}
