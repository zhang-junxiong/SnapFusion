using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task SpacePanThenContinueCornerResizeCommitsOneFrozenRange() => OnSta(async () =>
    {
        var initial = new PixelRect(20, 30, 100, 60);
        var session = new CaptureSession(BuildCoordinateFrame(), initial);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var revision = session.Revision;
            window.BeginRangeDrag(ImagePoint(window, 0, 0));
            window.ContinueRangeDrag(ImagePoint(window, 10, 6));
            Assert.True(window.SetRangePan(true, ImagePoint(window, 10, 6)));
            window.ContinueRangeDrag(ImagePoint(window, -25, -42)); // Pan saturates at frozen source (0, 0).
            Assert.True(window.SetRangePan(false, ImagePoint(window, -25, -42)));
            window.ContinueRangeDrag(ImagePoint(window, -22, -38)); // +3/+4 on the original corner, no jump.
            Assert.Equal(revision, session.Revision);
            window.EndRangeDrag();
            var final = new PixelRect(3, 4, 87, 50);
            Assert.Equal(final, session.OutputBounds);
            Assert.Equal(revision + 1, session.Revision);
            AssertFrozenRangeExport(window, final);
            session.Document.Undo();
            Assert.Equal(initial, session.OutputBounds);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });
}
