using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private readonly record struct OverlayPlan(PixelRect Bounds, bool WindowBorders, int MagnifierScale,
        bool PickColor, int AspectWidth, int AspectHeight, WindowCaptureMargins Margins, WindowDetectionRules? Rules)
    {
        internal CaptureOverlayWindow Create(Func<PixelPoint>? readCursor) => new(Bounds, WindowBorders, MagnifierScale, PickColor,
            regionOnly: !PickColor, aspectWidth: AspectWidth, aspectHeight: AspectHeight, windowMargins: Margins, readCursor: readCursor) { DetectionRules = Rules };
    }

    private DispatcherOperation? idleCapturePreparation;
    private CaptureOverlayWindow? idleCaptureOverlay;
    private OverlayPlan idleCapturePlan;
    private WindowDetectionRules? detectionRules;

    private OverlayPlan CaptureOverlayPlan(PixelRect bounds, bool pickColor) => new(
        bounds, settings.IncludeWindowBorders, settings.MagnifierScale, pickColor,
        settings.CaptureAspectWidth, settings.CaptureAspectHeight,
        new(settings.WindowShadowLeft, settings.WindowShadowTop, settings.WindowShadowRight, settings.WindowShadowBottom),
        pickColor || settings.SensitiveMode || settingsStore.IsReadOnly ? null :
            detectionRules ??= new WindowDetectionRules(persistenceEnabled ? dataDirectory : null));

    private void ScheduleCapturePreparation()
    {
        if (idleCaptureOverlay is not null || idleCapturePreparation is not null ||
            exiting || lifetime.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        // One idle operation, no screen readback or polling. Do not steal time from an
        // early capture; it can use the ordinary on-demand path without waiting here.
        idleCapturePreparation = Dispatcher.BeginInvoke(DispatcherPriority.SystemIdle, new Action(() =>
        {
            idleCapturePreparation = null;
            if (capturing || exiting || lifetime.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
            try
            {
                idleCapturePlan = CaptureOverlayPlan(geometry.GetVirtualBounds(), false);
                var candidate = idleCapturePlan.Create(captureCursor);
                idleCaptureOverlay = candidate;
                candidate.Closed += IdleOverlayClosed;
                candidate.PrepareNativeSurface();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A locked/changing desktop can be retried on the real capture.
                ReleaseIdleCaptureOverlay();
            }
        }));
    }

    private void IdleOverlayClosed(object? sender, EventArgs args)
    {
        if (ReferenceEquals(idleCaptureOverlay, sender)) idleCaptureOverlay = null;
    }

    private CaptureOverlayWindow? TakeIdleCaptureOverlay(OverlayPlan plan)
    {
        idleCapturePreparation?.Abort();
        idleCapturePreparation = null;
        var candidate = idleCaptureOverlay;
        if (candidate is null) return null;
        idleCaptureOverlay = null;
        candidate.Closed -= IdleOverlayClosed;
        if (plan == idleCapturePlan) return candidate;
        candidate.ReleasePreparedSurface();
        return null;
    }

    private void ReleaseIdleCaptureOverlay()
    {
        idleCapturePreparation?.Abort();
        idleCapturePreparation = null;
        var candidate = idleCaptureOverlay;
        idleCaptureOverlay = null;
        if (candidate is null) return;
        candidate.Closed -= IdleOverlayClosed;
        candidate.ReleasePreparedSurface();
    }
}
