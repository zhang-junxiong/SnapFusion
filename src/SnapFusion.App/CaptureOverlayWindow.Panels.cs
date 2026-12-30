using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

public sealed partial class CaptureOverlayWindow
{
    private ShellPanelSnapshot? shell;
    private CancellationTokenSource? panelQuery;
    private bool helpAtBottom;
    internal void ObserveSystemPanel()
    {
        if (closed || closing || started || shell is not null || locator is not Win32WindowLocator) return;
        shell = ShellPanelSnapshot.Observe(captureBounds,monitors.Select(d=>d.Bounds));
        if (shell is null || pickColor) return;
        panelQuery = new CancellationTokenSource(TimeSpan.FromMilliseconds(850));
        _ = ReadPanelAsync(shell,panelQuery);
    }

    private async Task ReadPanelAsync(ShellPanelSnapshot snapshot,CancellationTokenSource request)
    {
        try
        {
            var rects = await FineElementPicker.PanelAsync(snapshot,request.Token);
            if (request.IsCancellationRequested || closed || closing || regionHandoffPending || !ReferenceEquals(snapshot,shell)) return;
            snapshot.SetElements(rects);
            if (started && IsFrameBound && selection.Selection is null && !selection.IsDragging &&
                temporaryDetection != WindowDetection.Manual && snapshot.Contains(cursor))
            {
                lastQueriedPoint = null;
                boundaryLookupNeeded = true;
                RefreshPointer();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { /* Native panel bounds and manual selection remain available. */ }
        finally
        {
            if (ReferenceEquals(panelQuery,request)) panelQuery=null;
            request.Dispose();
        }
    }

    internal static bool ShouldMoveHelp(Rect monitor, Point point, double panelWidth, double panelHeight, bool below)
    {
        if (monitor.Height < 2 * panelHeight + 56) return false;
        double dx = Math.Abs(point.X - monitor.Left - monitor.Width / 2);
        return dx < panelWidth / 2 + (below ? 42 : 12) &&
            point.Y < monitor.Top + panelHeight + (below ? 64 : 28);
    }

    private bool PlaceHelpBelow(PixelRect physical)
    {
        if (selection.Selection is not null || selection.IsDragging || pickColor) return false;
        if (toolbar.IsMouseOver && PointerOverActions) return helpAtBottom;
        var point = DisplayGeometryService.PhysicalToLocalDip(cursor,captureBounds.Origin,dpi,dpi);
        var size = ToDip(physical);
        return ShouldMoveHelp(size,new Point(point.X,point.Y),Math.Min(760,size.Width-32),Math.Max(136,toolbar.ActualHeight),helpAtBottom);
    }
}
