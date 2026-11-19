using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal static class RecordingTargetFactory
{
    public static RecordingTarget Create(PixelRect bounds, bool window)
    {
        if (bounds.IsEmpty || (long)bounds.Width * bounds.Height > 16_777_216) throw new InvalidOperationException("请选择不超过 1600 万像素的录制区域。");
        if (!window)
        {
            var monitor = new DisplayGeometryService().GetDisplays().FirstOrDefault(x => x.Bounds.Contains(bounds))
                ?? throw new InvalidOperationException("当前录制选区需完整位于一块屏幕内，请重新选择。");
            return new(RecordingTargetKind.Region, monitor.Handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, monitor.Bounds.X, monitor.Bounds.Y);
        }
        using var dpi = new ScrollNative.DpiScope();
        nint hwnd = ScrollNative.GetAncestor(ScrollNative.WindowFromPoint(new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)), 2);
        if (hwnd == 0 || !ScrollNative.IsWindowVisible(hwnd) || ScrollNative.IsIconic(hwnd) || ScrollNative.GetWindowThreadProcessId(hwnd, out uint pid) == 0)
            throw new InvalidOperationException("请选择一个可见的目标窗口。");
        if (pid == (uint)Environment.ProcessId) throw new InvalidOperationException("请选择其他应用窗口；SnapFusion 自身窗口不能作为录制目标。");
        var actual = ScrollNative.WindowBounds(hwnd);
        return new(RecordingTargetKind.Window, hwnd, pid, actual.X, actual.Y, actual.Width, actual.Height);
    }
}
