using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public void LastRegionRejectsChangedMonitorLayoutEvenWithTheSameVirtualBounds()
    {
        var left = new DisplayInfo(1, "LEFT", new(-300, 0, 300, 200), new(-300, 0, 300, 180), false);
        var right = new DisplayInfo(2, "RIGHT", new(0, 0, 300, 200), new(0, 0, 300, 180), true);
        var layout = CaptureDisplayLayout.From([left, right]);
        var area = new PixelRect(-18, 25, 40, 60);
        var bookmark = new LastCaptureRegion(layout, area);
        // Enumeration order and changes to the taskbar don't invalidate physical screen geometry.
        Assert.Equal(area, bookmark.Resolve(CaptureDisplayLayout.From([right, left with { WorkingArea = left.Bounds }]), layout.Bounds));
        var swapped = CaptureDisplayLayout.From([left with { Bounds = right.Bounds }, right with { Bounds = left.Bounds }]);
        Assert.Equal(layout.Bounds, swapped.Bounds);
        Assert.Null(bookmark.Resolve(swapped, layout.Bounds));
        Assert.Null(bookmark.Resolve(layout, right.Bounds));
    }

    [Fact]
    public Task LastRegionFromAdvancedEditorUsesSourceCropAndIgnoresCancelledSave() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory);
        try
        {
            var layout = CaptureDisplayLayout.From([new DisplayInfo(1, "primary", new(0, 0, 900, 700), new(0, 0, 900, 650), true)]);
            var source = InlineOutputSession();
            window.SetImage(ImageTransfer.ToBitmap(source.Region), source.Selection.Origin, captureLayout: layout);
            window.Editor!.Document.Crop(new ImageCrop(5, 7, 16, 8));
            window.Editor.Document.SetPresentation(window.Editor.Document.Presentation with { Padding = 3, BorderWidth = 2 });
            await window.SaveCurrentAsync(_ => false);
            Assert.Null(window.LastSuccessfulRegion);
            await window.CopyCurrentAsync(_ => Task.CompletedTask);
            Assert.Equal(new PixelRect(source.Selection.X + 5, source.Selection.Y + 7, 16, 8), window.LastSuccessfulRegion!.Area);
        }
        finally
        {
            window.SetImage(Fixture());
            await window.CloseSessionAsync();
        }
    });

    [Fact]
    public Task LastRegionRemembersOnlySuccessfulOutputsAndReusesNewPixelsAfterHiding() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new PreparedOverlayCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        Task? recapture = null;
        try
        {
            await ShowReadyAsync(window);
            var monitors = new DisplayGeometryService().GetDisplays();
            var layout = CaptureDisplayLayout.From(monitors);
            var monitor = monitors.First(d => d.IsPrimary).Bounds;
            var origin = new PixelPoint(monitor.X + 24, monitor.Y + 40);
            CaptureFrame Frame(byte b) => new(origin, 100, 80, 400, Enumerable.Repeat(b, 100 * 80 * 4).ToArray());
            var original = Frame(21);
            var session = new CaptureSession(original, original.Bounds);
            session.Document.Crop(new ImageCrop(15, 12, 56, 40));
            var expected = session.OutputBounds;
            var snapshot = ImageTransfer.ToBitmap(original.Crop(expected));
            var services = window.CreateQuickEditServices(session, () => window,
                copy: (_, _) => Task.CompletedTask, captureLayout: layout);
            await services.CopyAsync(snapshot, CancellationToken.None);
            Assert.Equal(expected, window.LastSuccessfulRegion!.Area);

            session.Document.Undo();
            var interrupted = window.CreateQuickEditServices(session, () => window,
                copy: (_, _) => throw new InvalidOperationException("failed"),
                chooseFile: _ => null, captureLayout: layout);
            Assert.NotNull(await interrupted.SaveAsync(snapshot, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.CopyAsync(snapshot, CancellationToken.None));
            Assert.Equal(expected, window.LastSuccessfulRegion!.Area);

            recapture = window.RepeatLastRegionAsync();
            await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.True(window.CaptureBarriersCompletedQpc != 0);
            var fresh = Frame(193);
            provider.Release.TrySetResult(fresh);
            await WaitForExitUiAsync(() => ExitField<QuickEditWindow?>(window, "activeQuickEdit") is not null);
            var quick = ExitField<QuickEditWindow>(window, "activeQuickEdit");
            Assert.Equal(expected, quick.Session.OutputBounds);
            Assert.Same(fresh, quick.Session.Source);
            Assert.Equal((byte)193, quick.Session.Region.Bgra32[0]);
            Assert.Null(ExitField<CaptureOverlayWindow?>(window, "overlay"));
            quick.CancelSession();
            await recapture;
            Assert.Equal(expected, window.LastSuccessfulRegion!.Area);
        }
        finally
        {
            provider.Release.TrySetCanceled();
            ExitField<CancellationTokenSource?>(window, "captureCancellation")?.Cancel();
            if (recapture is not null) await recapture;
            await window.CloseSessionAsync();
        }
    });
}

