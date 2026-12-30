using System.Windows.Input;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App;

public sealed partial class CaptureOverlayWindow
{
    private bool pixelRequest;
    private PixelRect? snapTarget;
    internal bool SnapToEdges { get; set; }
    internal Func<CaptureFrame,PixelRect,PixelPoint,CancellationToken,bool,IReadOnlyList<PixelRect>> PixelLookup { get; set; }
        = PixelRegionFinder.Find;

    private async Task QueryPixelsAsync(PixelPoint point, WindowCandidate? root, bool explicitPick)
    {
        int revision = candidateRevision;
        long pointer = pointerRevision;
        using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(450));
        fineLookup = wait;
        var frame = frozenFrame;
        var limit = root?.Bounds ?? frame.Bounds;
        var lookup = PixelLookup;
        var token = wait.Token;
        bool Current() => ReferenceEquals(fineLookup,wait) && pointer==pointerRevision && point==cursor &&
            CanApplyCandidateResult(revision) && CurrentDetection==WindowDetection.Controls &&
            ReferenceEquals(frozenFrame,frame) && nativeSnapshot.FirstOrDefault(c=>!c.IsChild)==root;
        try
        {
            var hits = await Task.Run(() => lookup(frame,limit,point,token,explicitPick),token).WaitAsync(token);
            if (token.IsCancellationRequested || !Current()) return;
            var controls = hits.Where(rect => rect!=limit && limit.Contains(rect) && rect.Contains(point))
                .Take(12).Select(rect => new WindowCandidate(root?.Handle ?? 0,rect,true)).ToArray();
            if (controls.Length == 0)
            {
                fineStatus = explicitPick ? "未找到清晰边界，保留原选区。" : "未找到更小的控件，可按 Ctrl+F2 细选文字或直接拖选。";
                return;
            }
            fineRoot = root; finePoint = point; fineCandidates = controls;
            tabbedCandidate = controls[0].Handle; tabbedBounds = controls[0].Bounds;
            ApplyCandidates(nativeSnapshot,point);
            fineStatus = UiText.T("已按画面边缘定位 · 滚轮 / Tab 切换层级");
        }
        catch (OperationCanceledException) { if (Current()) fineStatus="画面识别超时，可直接拖选。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (Current()) fineStatus="无法细选此处，可直接拖选。"; }
        finally
        {
            if (ReferenceEquals(fineLookup,wait))
            {
                fineLookup=null;
                if (CanApplyCandidateResult(revision)) RefreshSelectionVisuals();
            }
        }
    }

    // Cache only the geometry that was visible at mouse-down. Never search for a
    // different candidate, query UIA or scan pixels while the mouse is captured.
    private PixelPoint BeginSnappedDrag()
    {
        snapTarget = SnapToEdges && CurrentDetection != WindowDetection.Manual && selection.Selection is null &&
            candidateIndex < candidates.Count && candidates[candidateIndex].Bounds.Contains(cursor) &&
            !Keyboard.IsKeyDown(Key.Space) ? candidates[candidateIndex].Bounds : null;
        if (snapTarget is null) return cursor;
        if ((Keyboard.Modifiers & (ModifierKeys.Alt|ModifierKeys.Shift)) != 0) { snapTarget=null; return cursor; }
        return SnapPoint(snapTarget.Value,cursor,Math.Max(3,(int)Math.Round(4*dpi/96d)));
    }

    private void UpdateDragPoint()
    {
        var keys=Keyboard.Modifiers;
        var point=cursor;
        if (snapTarget is { } box && (keys & (ModifierKeys.Alt|ModifierKeys.Shift)) == 0)
            point=SnapPoint(box,cursor,Math.Max(3,(int)Math.Round(4*dpi/96d)));
        selection.UpdateDrag(point,(keys & ModifierKeys.Shift)!=0);
    }

    internal static PixelPoint SnapPoint(PixelRect box, PixelPoint p, int distance)
    {
        static int Align(int value,int a,int b,int d)
        {
            long low=Math.Abs((long)value-a), high=Math.Abs((long)value-b);
            if (low<=d && low<=high)return a;
            return high<=d?b:value;
        }
        if (p.X<(long)box.X-distance || p.X>(long)box.Right+distance ||
            p.Y<(long)box.Y-distance || p.Y>(long)box.Bottom+distance) return p;
        return new(Align(p.X,box.X,box.Right,distance),Align(p.Y,box.Y,box.Bottom,distance));
    }
}
