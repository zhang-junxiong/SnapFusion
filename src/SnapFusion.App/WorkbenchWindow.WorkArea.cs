using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private WindowWorkArea? workAreaSizing;
    private void InitializeWorkAreaSizing() => workAreaSizing = new WindowWorkArea(this, error =>
    {
        if (persistenceEnabled) diagnostics.Write(DiagnosticEventCode.WindowPlacementFailed, error);
        status.Text = "显示器工作区暂不可用，请手动调整工作台窗口；当前图片已保留。";
    });
    internal void ApplyWorkAreaSize(PixelRect workArea, double scale) => workAreaSizing!.Apply(workArea, scale);
}
