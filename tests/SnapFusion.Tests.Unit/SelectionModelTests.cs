using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using Xunit;

namespace SnapFusion.Tests.Unit;

public sealed class SelectionModelTests
{
    [Fact]
    public void SpacePanKeepsReverseDragOrientationAndReanchorsAtDesktopEdge()
    {
        var model = new SelectionModel(new PixelRect(-100, -80, 200, 160));
        model.BeginDrag(new(60, 40));
        model.UpdateDrag(new(10, 10));
        model.SetDragPan(true, new(10, 10));
        model.UpdateDrag(new(95, 75)); // The anchored corner reaches the right and bottom edges first.
        Assert.Equal(new PixelRect(50, 50, 50, 30), model.Selection);
        model.SetDragPan(false, new(95, 75));
        model.UpdateDrag(new(95, 75));
        Assert.Equal(new PixelRect(50, 50, 50, 30), model.Selection);
        model.UpdateDrag(new(90, 71));
        model.EndDrag();
        Assert.Equal(new PixelRect(45, 46, 55, 34), model.Selection);
    }

    [Fact]
    public void SpacePanFreezesAspectConstrainedSizeAndNewDragDropsOldOffsets()
    {
        var model = new SelectionModel(new PixelRect(-100, -80, 200, 160), 2, 1);
        model.BeginDrag(new(-70, -60));
        model.UpdateDrag(new(-30, -58), true);
        model.SetDragPan(true, new(-30, -58));
        model.UpdateDrag(new(-10, -43), true);
        Assert.Equal(new PixelRect(-50, -45, 40, 20), model.Selection);
        model.SetDragPan(false, new(-10, -43));
        model.UpdateDrag(new(-10, -43), true);
        Assert.Equal(new PixelRect(-50, -45, 40, 20), model.Selection);
        model.UpdateDrag(new(0, -43), true);
        Assert.Equal(new PixelRect(-50, -45, 50, 25), model.Selection);
        model.EndDrag();
        model.BeginDrag(new(5, 6));
        model.UpdateDrag(new(15, 19));
        Assert.Equal(new PixelRect(5, 6, 10, 13), model.Selection);
    }

    [Fact]
    public void ReverseDragAcrossNegativeDesktopCoordinatesIsNormalized()
    {
        var model = new SelectionModel(new PixelRect(-1920, -200, 4480, 1640));
        model.BeginDrag(new PixelPoint(40, 30));
        model.UpdateDrag(new PixelPoint(-300, -70));
        model.EndDrag();
        Assert.Equal(new PixelRect(-300, -70, 340, 100), model.Selection);
        Assert.False(model.IsDragging);
    }

    [Fact]
    public void SpacePanReleaseDoesNotRoundAnAspectLockedTipTwice()
    {
        var model = new SelectionModel(new PixelRect(0, 0, 100, 100), 16, 9);
        model.BeginDrag(new(10, 10));
        model.UpdateDrag(new(11, 10), true);
        model.SetDragPan(true, new(11, 10));
        model.UpdateDrag(new(21, 20), true);
        model.SetDragPan(false, new(21, 20));
        model.UpdateDrag(new(21, 20), true);
        model.EndDrag();
        Assert.Equal(new PixelRect(20, 20, 1, 1), model.Selection);
    }

    [Fact]
    public void DragOutsideDesktopStopsAtPhysicalEdges()
    {
        var model = new SelectionModel(new PixelRect(-100, -50, 300, 150));
        model.BeginDrag(new PixelPoint(-1000, -1000));
        model.UpdateDrag(new PixelPoint(1000, 1000));
        model.EndDrag();
        Assert.Equal(model.Bounds, model.Selection);
    }

    [Theory]
    [InlineData(50, 20, 0, 0, 50)]
    [InlineData(-50, -20, -50, -50, 50)]
    [InlineData(-20, 50, -50, 0, 50)]
    [InlineData(20, -50, 0, -50, 50)]
    public void ShiftDragKeepsSquareInAllQuadrants(int x, int y, int expectedX, int expectedY, int size)
    {
        var model = new SelectionModel(new PixelRect(-100, -100, 200, 200));
        model.BeginDrag(default);
        model.UpdateDrag(new PixelPoint(x, y), constrainAspectRatio: true);
        model.EndDrag();
        Assert.Equal(new PixelRect(expectedX, expectedY, size, size), model.Selection);
    }

    [Fact]
    public void SquareDragShrinksBothAxesAtDesktopBoundary()
    {
        var model = new SelectionModel(new PixelRect(0, 0, 100, 100));
        model.BeginDrag(new PixelPoint(90, 40));
        model.UpdateDrag(new PixelPoint(99, 95), constrainAspectRatio: true);
        model.EndDrag();
        Assert.Equal(new PixelRect(90, 40, 10, 10), model.Selection);
    }

    [Theory]
    [InlineData(80, 30, -10, -20)]
    [InlineData(-80, 30, -90, -20)]
    [InlineData(80, -30, -10, -80)]
    [InlineData(-80, -30, -90, -80)]
    public void ConfiguredRatioKeepsEveryDragDirectionAcrossNegativeCoordinates(int dx, int dy, int x, int y)
    {
        var model = new SelectionModel(new PixelRect(-100, -100, 300, 300), 4, 3);
        model.BeginDrag(new PixelPoint(-10, -20));
        model.UpdateDrag(new PixelPoint(-10 + dx, -20 + dy), constrainAspectRatio: true);
        model.EndDrag();
        Assert.Equal(new PixelRect(x, y, 80, 60), model.Selection);
    }

    [Fact]
    public void ReleasingShiftRestoresFreeSelectionFromTheSameAnchor()
    {
        var model = new SelectionModel(new PixelRect(0, 0, 300, 200), 16, 9);
        model.BeginDrag(new PixelPoint(10, 10));
        model.UpdateDrag(new PixelPoint(170, 50), constrainAspectRatio: true);
        Assert.Equal(new PixelRect(10, 10, 160, 90), model.Selection);
        model.UpdateDrag(new PixelPoint(170, 50));
        Assert.Equal(new PixelRect(10, 10, 160, 40), model.Selection);
        model.UpdateDrag(new PixelPoint(170, 50), constrainAspectRatio: true);
        Assert.Equal(new PixelRect(10, 10, 160, 90), model.Selection);
    }

    [Fact]
    public void RatioAtTheDesktopBoundaryUsesTheNearestWholePixelWithoutLeavingTheFrozenFrame()
    {
        var model = new SelectionModel(new PixelRect(-100, -100, 200, 200), 4, 3);
        model.BeginDrag(new PixelPoint(90, 40));
        model.UpdateDrag(new PixelPoint(99, 95), constrainAspectRatio: true);
        Assert.Equal(new PixelRect(90, 40, 10, 8), model.Selection);
        Assert.True(model.Bounds.Contains(model.Selection!.Value));
        model.BeginDrag(new PixelPoint(-90, -40));
        model.UpdateDrag(new PixelPoint(-99, -95), constrainAspectRatio: true);
        Assert.Equal(new PixelRect(-100, -48, 10, 8), model.Selection);
    }

    [Fact]
    public void CustomRatioSupportsSmallDragsWithoutRequiringAnEntireRatioUnit()
    {
        var model = new SelectionModel(new PixelRect(0, 0, 200, 200), 101, 100);
        model.BeginDrag(new PixelPoint(10, 10));
        model.UpdateDrag(new PixelPoint(12, 11), constrainAspectRatio: true);
        Assert.Equal(new PixelRect(10, 10, 2, 2), model.Selection);
        model.BeginDrag(new PixelPoint(10, 10));
        model.UpdateDrag(new PixelPoint(10, 10), constrainAspectRatio: true);
        model.EndDrag();
        Assert.Null(model.Selection);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1001, 1)]
    [InlineData(1, 1001)]
    public void InvalidRatioComponentsAreRejected(int width, int height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SelectionModel(new PixelRect(0, 0, 100, 100), width, height));

    [Fact]
    public void ArrowMovementUsesOnePhysicalPixelAndPreservesSize()
    {
        var model = new SelectionModel(new PixelRect(-200, 0, 400, 300));
        model.Select(new PixelRect(-20, 20, 40, 30));
        model.Move(1, -1);
        Assert.Equal(new PixelRect(-19, 19, 40, 30), model.Selection);
        model.Move(int.MinValue, int.MaxValue);
        Assert.Equal(new PixelRect(-200, 270, 40, 30), model.Selection);
    }

    [Fact]
    public void ShiftArrowResizesAtBottomRightAndNeverBecomesEmpty()
    {
        var model = new SelectionModel(new PixelRect(-100, -100, 200, 200));
        model.Select(new PixelRect(-20, -10, 40, 30));
        model.Resize(1, -1);
        Assert.Equal(new PixelRect(-20, -10, 41, 29), model.Selection);
        model.Resize(int.MinValue, int.MinValue);
        Assert.Equal(new PixelRect(-20, -10, 1, 1), model.Selection);
        model.Resize(int.MaxValue, int.MaxValue);
        Assert.Equal(new PixelRect(-20, -10, 120, 110), model.Selection);
    }

    [Fact]
    public void WindowSelectionIsClippedToFrozenFrame()
    {
        var model = new SelectionModel(new PixelRect(-100, 0, 200, 100));
        model.Select(new PixelRect(-200, -10, 150, 60));
        Assert.Equal(new PixelRect(-100, 0, 50, 50), model.Selection);
        model.Select(new PixelRect(200, 200, 10, 10));
        Assert.Null(model.Selection);
    }

    [Fact]
    public void EmptyDragAndClearCannotProduceConfirmableSelection()
    {
        var model = new SelectionModel(new PixelRect(0, 0, 100, 100));
        model.BeginDrag(new PixelPoint(20, 20));
        model.EndDrag();
        Assert.Null(model.Selection);
        model.Select(new PixelRect(10, 10, 40, 40));
        model.Clear();
        Assert.Null(model.Selection);
        Assert.False(model.IsDragging);
    }

    [Fact]
    public void EmptyDesktopIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SelectionModel(default));
    }
}
