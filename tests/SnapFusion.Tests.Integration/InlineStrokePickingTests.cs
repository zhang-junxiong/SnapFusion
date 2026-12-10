using System.Windows;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public void StrokePickingLetsWhitespaceFallThroughWithoutLosingStrokeWidthOrArrowhead()
    {
        var doc = new AnnotationDocument(220, 150);
        var mask = new AnnotationObject { Kind = AnnotationKind.Mosaic, Bounds = new(20, 20, 120, 85) };
        var pen = new AnnotationObject { Kind = AnnotationKind.Pen, Bounds = new(20, 20, 120, 85),
            StrokeWidth = 12, Points = [new(0, 1), new(0, 0), new(0, 0), new(1, 0)] };
        doc.Add(mask);
        doc.Add(pen);
        Assert.Equal(mask.Id, doc.HitTest(new Point(75, 65), 3)?.Id);
        Assert.Equal(pen.Id, doc.HitTest(new Point(50, 28), 3)?.Id);
        Assert.Equal(mask.Id, doc.HitTest(new Point(50, 32), 3)?.Id);

        var arrow = new AnnotationObject { Kind = AnnotationKind.Arrow, Bounds = new(20, 100, 160, 1),
            StrokeWidth = 10, Points = [new(1, 0), new(0, 0)] };
        doc.Add(arrow);
        // Head base sits at X=60 with wings 18 pixels above/below the horizontal shaft.
        Assert.Equal(arrow.Id, doc.HitTest(new Point(58, 115), 2)?.Id);
        Assert.Null(doc.HitTest(new Point(100, 115), 2));
    }

    [Fact]
    public Task ArrowWhitespaceDragsRangeAndActualShaftDragsOnlyAnnotation() => OnSta(async () =>
    {
        var initial = new PixelRect(20, 30, 100, 60);
        var session = new CaptureSession(BuildCoordinateFrame(), initial);
        var arrow = new AnnotationObject { Kind = AnnotationKind.Arrow, Bounds = new(8, 8, 68, 40),
            Points = [new(0, 0), new(1, 1)], StrokeWidth = 3 };
        session.Document.Add(arrow);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.BeginMove(ImagePoint(window, 20, 42)); // In bounds but well away from the ink.
            window.ContinueMove(ImagePoint(window, 25, 44));
            window.EndMove();
            Assert.Equal(new PixelRect(initial.X + 5, initial.Y + 2, initial.Width, initial.Height), session.OutputBounds);
            Assert.Equal(arrow.Bounds, Assert.Single(session.Document.Items).Bounds);
            window.Undo();
            Assert.Equal(initial, session.OutputBounds);

            window.BeginMove(ImagePoint(window, 42, 28));
            window.ContinueMove(ImagePoint(window, 47, 30));
            window.EndMove();
            Assert.Equal(initial, session.OutputBounds);
            Assert.Equal(arrow.Bounds with { X = 13, Y = 10 }, Assert.Single(session.Document.Items).Bounds);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });
}
