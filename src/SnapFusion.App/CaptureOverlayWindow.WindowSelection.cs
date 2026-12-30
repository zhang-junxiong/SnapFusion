using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App;

public sealed partial class CaptureOverlayWindow
{
    private enum WindowRequest { Click, Confirm, Fine }
    private PixelPoint? requestPoint, finePoint;
    private WindowRequest windowRequest;
    private long requestedPointerRevision;
    private WindowCandidate? preferredAtClick;
    private PixelRect? tabbedBounds;
    private WindowCandidate? fineRoot;
    private WindowCandidate[] fineCandidates = [], nativeSnapshot = [];
    private CancellationTokenSource? fineLookup;
    private string? fineStatus;
    internal Func<WindowCandidate, PixelPoint, CancellationToken, Task<IReadOnlyList<PixelRect>>> FineLookup { get; set; }
        = FineElementPicker.FindAsync;

    private void InvalidateWindowRequest()
    {
        requestPoint = null;
        if (fineLookup is not null) fineStatus = null;
        fineLookup?.Cancel();
        fineLookup = null;
    }

    private void DropFineCandidates()
    {
        if (finePoint is not null && candidates.Count != 0)
        {
            candidates = nativeSnapshot;
            candidateIndex = Math.Max(0, Array.FindIndex(nativeSnapshot, item => !item.IsChild));
            tabbedBounds = null;
            tabbedCandidate = null;
        }
        finePoint = null;
        fineRoot = null;
        fineCandidates = [];
        fineStatus = null;
    }

    private void RequestWindowSelection(bool confirm)
    {
        if (confirm) RefreshPointer();
        if (temporaryDetection == WindowDetection.Manual ||
            (lastQueriedPoint == cursor && CurrentDetection == WindowDetection.Manual)) return;
        if (!closed && !closing) RequestAtPointer(confirm ? WindowRequest.Confirm : WindowRequest.Click);
    }

    private void RequestFinePick() => RequestControl(false);

    internal void RequestControl(bool pixelsOnly)
    {
        RefreshPointer();
        if (closed || closing || fineLookup is not null || requestPoint is not null) return;
        if (temporaryDetection is WindowDetection.Window or WindowDetection.Manual ||
            (lastQueriedPoint == cursor && CurrentDetection != WindowDetection.Controls))
        {
            fineStatus = "当前模式不检测控件，可按 F3 切换。";
            RefreshSelectionVisuals();
            return;
        }
        pixelRequest = pixelsOnly;
        if (!pixelRequest && shell is { } panel && panel.At(cursor,true) is { Count: > 1 } panelHits)
        {
            var child = panelHits[1];
            tabbedCandidate = child.Handle; tabbedBounds = child.Bounds;
            ApplyCandidates(panelHits,cursor);
            fineStatus = "已定位系统面板控件 · 滚轮 / Tab 切换层级";
            RefreshSelectionVisuals();
            return;
        }
        fineStatus = UiText.T("正在识别指针下的控件…");
        RefreshSelectionVisuals();
        RequestAtPointer(WindowRequest.Fine);
    }

    private void RequestAtPointer(WindowRequest request)
    {
        requestPoint = cursor;
        requestedPointerRevision = pointerRevision;
        windowRequest = request;
        preferredAtClick = tabbedCandidate is not null && candidates.Count > candidateIndex
            ? candidates[candidateIndex] : null;
        // Use only a hit resolved at this point. The enclosing hover highlight can
        // remain painted while crossing siblings, but must not commit a stale hit.
        if (lastQueriedPoint == cursor) FinishWindowRequest();
        else if (!queryPending) _ = QueryCandidatesAsync(cursor);
    }

    private void FinishWindowRequest()
    {
        if (requestPoint is not { } point || point != cursor || closed || closing || regionHandoffPending || selection.IsDragging) return;
        requestPoint = null;
        if (CurrentDetection == WindowDetection.Manual) return;
        if (windowRequest == WindowRequest.Fine)
        {
            if (CurrentDetection == WindowDetection.Controls) _ = QueryFineAsync(point);
            else { fineStatus = "当前程序仅检测窗口。"; RefreshSelectionVisuals(); }
            return;
        }
        CommitWindowBounds(HoverBounds, point);
    }

    private void CompleteNativeSelection(IReadOnlyList<WindowCandidate> found, PixelPoint point)
    {
        requestPoint = null;
        var atPoint = found.Select(c => c with { Bounds = c.Bounds.Intersect(frozenFrame.Bounds) })
            .Where(c => c.Bounds.Contains(point)).ToArray();
        // Tab after a click must cycle the released window's own children, even
        // when its lookup completed after the pointer had already moved elsewhere.
        DropFineCandidates();
        tabbedCandidate = preferredAtClick?.Handle;
        tabbedBounds = preferredAtClick?.Bounds;
        lastQueriedPoint = cursor == point ? point : null;
        SetCandidateSnapshot(IncludeFineCandidates(atPoint, point));
        CommitWindowBounds(candidates.Count == 0 ? null : WindowOutputBounds(candidates[candidateIndex]), point);
    }

    private void CommitWindowBounds(PixelRect? bounds, PixelPoint point)
    {
        if ((copyOnRelease || windowRequest == WindowRequest.Confirm) && bounds is null) return;
        selection.Select(bounds ?? new PixelRect(point.X, point.Y, 1, 1));
        selectionFromWindow = bounds is not null;
        if (regionOnly || windowRequest == WindowRequest.Confirm) Confirm();
        else RefreshSelectionVisuals();
    }

    private WindowCandidate[] IncludeFineCandidates(WindowCandidate[] native, PixelPoint point)
    {
        native = LimitWindowCandidates(native);
        nativeSnapshot = native;
        if (finePoint is null) return native;
        if (finePoint != point || (fineRoot is null ? native.Any(item => !item.IsChild) : !native.Contains(fineRoot)))
        {
            fineCandidates = [];
            finePoint = null; fineRoot = null; fineStatus = null;
            return native;
        }
        return LimitWindowCandidates(fineCandidates.Concat(native).DistinctBy(item => (item.Bounds, item.IsChild)).ToArray());
    }

    private static WindowCandidate[] LimitWindowCandidates(WindowCandidate[] found)
    {
        if (found.Length <= 64) return found;
        var top = Array.FindIndex(found, item => !item.IsChild);
        return top < 64 ? found[..64] : [.. found[..63], found[top]];
    }

    private async Task QueryFineAsync(PixelPoint point)
    {
        var root = nativeSnapshot.FirstOrDefault(item => !item.IsChild);
        if (pixelRequest || root is null) { await QueryPixelsAsync(point,root,pixelRequest); return; }
        bool tryPixels = false;
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int revision = candidateRevision;
        fineLookup = wait;
        try
        {
            var found = await FineLookup(root, point, wait.Token).WaitAsync(wait.Token);
            if (wait.IsCancellationRequested || !ReferenceEquals(fineLookup, wait)) return;
            // A slow accessibility provider may outlive the native window at this
            // point. Recheck the actual foreground branch off the input thread.
            var current = await Task.Run(() => locator.FindCandidates(point, includeWindowBorders), wait.Token).WaitAsync(wait.Token);
            if (point != cursor || !ReferenceEquals(fineLookup, wait) || !CanApplyCandidateResult(revision) ||
                !nativeSnapshot.Any(item => item == root) || !current.Any(item => !item.IsChild && item.Handle == root.Handle &&
                    item.Bounds.Intersect(frozenFrame.Bounds) == root.Bounds))
            {
                if (ReferenceEquals(fineLookup, wait)) fineStatus = null;
                return;
            }
            var controls = found.Select(raw => raw.Intersect(root.Bounds))
                .Where(rect => rect.Contains(point) && rect != root.Bounds)
                .Distinct().OrderBy(rect => (long)rect.Width * rect.Height).Take(12)
                .Select(rect => new WindowCandidate(root.Handle, rect, true)).ToArray();
            if (controls.Length != 0)
            {
                fineRoot = root; finePoint = point; fineCandidates = controls;
                tabbedCandidate = root.Handle; tabbedBounds = controls[0].Bounds;
                ApplyCandidates(nativeSnapshot, point);
                fineStatus = UiText.T("已定位控件 · 滚轮 / Tab 切换层级");
            }
            else tryPixels=true;
        }
        catch (OperationCanceledException) { tryPixels=true; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        { tryPixels=true; }
        finally
        {
            if (ReferenceEquals(fineLookup, wait))
            {
                fineLookup = null;
                if (CanApplyCandidateResult(revision) && tryPixels && point==cursor &&
                    CurrentDetection==WindowDetection.Controls && nativeSnapshot.Contains(root))
                    _ = QueryPixelsAsync(point,root,false);
                else if (CanApplyCandidateResult(revision)) RefreshSelectionVisuals();
            }
        }
    }
}
