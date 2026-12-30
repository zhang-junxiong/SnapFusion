using System.IO;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App;

public sealed partial class CaptureOverlayWindow
{
    internal WindowDetectionRules? DetectionRules { get; init; }
    private WindowDetection? temporaryDetection;
    private WindowDetection hoveredDetection;
    private WindowDetection CurrentDetection => temporaryDetection ?? hoveredDetection;
    private PixelRect? hoveredRoot;
    private IReadOnlyList<PixelRect> windowsAboveRoot = [];
    private (uint Id, string? Name) queryOwner;
    private bool boundaryLookupNeeded;
    private bool savingDetection;
    private string? detectionNotice;

    private sealed record WindowHit(IReadOnlyList<WindowCandidate> Candidates, WindowDetection Mode,
        PixelRect? Root, IReadOnlyList<PixelRect> WindowsAbove);

    private static string DetectionLabel(WindowDetection mode) => mode switch
    {
        WindowDetection.Window => UiText.T("仅窗口"),
        WindowDetection.Manual => UiText.T("手动框选"),
        _ => UiText.T("窗口与控件")
    };

    internal string? PointerHint
    {
        get
        {
            if (pickColor) return null;
            if (selection.IsDragging) return regionOnly ? UiText.T("空格平移 · 松手完成 · Esc 取消") : UiText.T("空格平移 · Enter 确认 · Esc 取消");
            return selection.Selection is null ? $"{DetectionLabel(CurrentDetection)} · F3 切换模式" : null;
        }
    }

    private void CycleDetection()
    {
        temporaryDetection = CurrentDetection switch
        {
            WindowDetection.Controls => WindowDetection.Window,
            WindowDetection.Window => WindowDetection.Manual,
            _ => WindowDetection.Controls
        };
        detectionNotice = null;
        RestartDetection();
    }

    private void RestartDetection()
    {
        candidateRevision++;
        InvalidateWindowRequest();
        DropFineCandidates();
        candidates = nativeSnapshot = [];
        tabbedCandidate = null;
        tabbedBounds = null;
        hoveredRoot = null;
        windowsAboveRoot = [];
        candidateIndex = 0;
        candidateError = null;
        lastQueriedPoint = null;
        boundaryLookupNeeded = temporaryDetection != WindowDetection.Manual;
        RefreshSelectionVisuals();
        RefreshPointer();
    }

    private bool IsInsideHoveredRoot(PixelRect root, PixelPoint point) =>
        root.Contains(point) && !windowsAboveRoot.Any(bounds => bounds.Contains(point));

    private WindowHit DetectWindow(PixelPoint point, WindowDetection? temporary)
    {
        var mode = temporary ?? WindowDetection.Controls;
        List<PixelRect> above = [];
        if (temporary == WindowDetection.Manual) return new([], mode, null, above);
        if (shell is { } panel && panel.Contains(point))
        {
            var hits = panel.At(point,mode == WindowDetection.Controls);
            if (hits.Count > 0) return new(hits,mode,hits[0].Bounds,[]);
        }
        IReadOnlyList<WindowCandidate> found;
        if (locator is Win32WindowLocator native)
        {
            found = native.FindCandidates(point, includeWindowBorders, root =>
            {
                if (temporary is null && DetectionRules?.HasRules == true)
                {
                    queryOwner = WindowDetectionRules.GetApplication(root, queryOwner);
                    mode = DetectionRules.For(queryOwner.Name);
                }
                return mode == WindowDetection.Controls;
            }, above);
        }
        else found = locator.FindCandidates(point, includeWindowBorders);
        var top = found.FirstOrDefault(candidate => !candidate.IsChild);
        IReadOnlyList<WindowCandidate> visible = mode switch
        {
            WindowDetection.Manual => [],
            WindowDetection.Window => top is null ? [] : [top],
            _ => found
        };
        return new(visible, mode, top?.Bounds, above);
    }

    private void ApplyWindowHit(WindowHit hit, PixelPoint point)
    {
        bool changedMode = hoveredDetection != hit.Mode;
        hoveredDetection = hit.Mode;
        hoveredRoot = hit.Root;
        windowsAboveRoot = hit.WindowsAbove;
        if (changedMode) DropFineCandidates();
        ApplyCandidates(hit.Candidates, point);
        if (changedMode) RefreshSelectionVisuals();
    }

    private async Task RememberDetectionAsync()
    {
        if (savingDetection) return;
        if (DetectionRules is not { } rules || locator is not Win32WindowLocator native)
        {
            detectionNotice = "当前会话不能保存程序偏好。";
            RefreshSelectionVisuals();
            return;
        }
        RefreshPointer();
        var point = cursor;
        var mode = CurrentDetection;
        savingDetection = true;
        try
        {
            var name = await Task.Run(() =>
            {
                var target = native.FindCandidates(point, includeWindowBorders, _ => false, null).FirstOrDefault();
                return target is null ? null : WindowDetectionRules.GetApplication(target.Handle).Name;
            });
            if (closed || closing || regionHandoffPending || cursor != point || selection.IsDragging ||
                selection.Selection is not null || CurrentDetection != mode) return;
            if (name is null) { detectionNotice = "未识别到程序，无法保存偏好。"; return; }
            await Task.Run(() => rules.Remember(name, mode));
            if (closed || closing || regionHandoffPending) return;
            detectionNotice = mode == WindowDetection.Controls ? $"已清除 {name} 的专属偏好。" :
                $"已记住 {name}：{DetectionLabel(mode)}。";
            // Return to per-program selection; the saved rule follows its app, not the pointer.
            if (temporaryDetection == mode && !selection.IsDragging && selection.Selection is null)
            {
                temporaryDetection = null;
                RestartDetection();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        { detectionNotice = "无法保存此程序的识别偏好；本次仍可继续框选。"; }
        finally
        {
            savingDetection = false;
            if (!closed && !closing && !regionHandoffPending) RefreshSelectionVisuals();
        }
    }
}
