using System.Runtime.InteropServices;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Services;

internal enum ScrollCaptureErrorCode
{
    InvalidRegion, OwnWindow, TargetUnavailable, TargetChanged, TargetCovered,
    CaptureFailed, AutomaticAccessDenied, AutomaticTimedOut, AutomaticUnavailable, WheelCoordinateLimit
}

/// <summary>Only fixed user-facing messages; no title, executable path or image data.</summary>
internal sealed class ScrollCaptureException(ScrollCaptureErrorCode code) : Exception(MessageFor(code))
{
    public ScrollCaptureErrorCode Code { get; } = code;
    internal static string MessageFor(ScrollCaptureErrorCode code) => code switch
    {
        ScrollCaptureErrorCode.InvalidRegion => "滚动区域必须完整位于一个可见窗口的客户区内，请重新选择。",
        ScrollCaptureErrorCode.OwnWindow => "请选择需要滚动的目标应用，不能选择 SnapFusion 自身窗口。",
        ScrollCaptureErrorCode.TargetUnavailable => "目标窗口已关闭、最小化或不可用，请重新选择。",
        ScrollCaptureErrorCode.TargetChanged => "目标窗口的位置、尺寸或显示缩放已改变，请重新选择区域。",
        ScrollCaptureErrorCode.TargetCovered => "滚动区域被其他窗口遮挡，请移开遮挡后重试。",
        ScrollCaptureErrorCode.AutomaticAccessDenied => "目标窗口的权限阻止自动滚动，请改为手动滚动。",
        ScrollCaptureErrorCode.AutomaticTimedOut => "目标窗口未及时响应滚动，请改为手动滚动。",
        ScrollCaptureErrorCode.AutomaticUnavailable => "无法向目标发送滚动操作，请改为手动滚动。",
        ScrollCaptureErrorCode.WheelCoordinateLimit => "此位置超出滚轮消息的坐标范围，请改为手动滚动。",
        _ => "未能读取滚动区域，请检查桌面会话后重试。"
    };
}

internal sealed record ScrollTarget
{
    private ScrollTarget(nint hwnd, nint inputHwnd, uint processId, PixelRect bounds,
        PixelRect clientBounds, PixelRect windowBounds, uint dpi)
    {
        Hwnd = hwnd; InputHwnd = inputHwnd; ProcessId = processId; Bounds = bounds;
        ClientBounds = clientBounds; WindowBounds = windowBounds; Dpi = dpi;
    }

    public nint Hwnd { get; }
    public nint InputHwnd { get; }
    public uint ProcessId { get; }
    public PixelRect Bounds { get; }
    public PixelRect ClientBounds { get; }
    public PixelRect WindowBounds { get; }
    public uint Dpi { get; }
    public PixelPoint Anchor => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);

    public static ScrollTarget Create(PixelRect bounds, bool allowOwnProcess = false)
    {
        if (bounds.IsEmpty || !new DisplayGeometryService().GetVirtualBounds().Contains(bounds))
            throw new ScrollCaptureException(ScrollCaptureErrorCode.InvalidRegion);
        using var dpi = new ScrollNative.DpiScope();
        var point = new ScrollNative.Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        nint input = ScrollNative.WindowFromPoint(point);
        nint root = ScrollNative.GetAncestor(input, 2);
        if (input == 0 || root == 0 || !ScrollNative.IsWindowVisible(root) || ScrollNative.IsIconic(root) ||
            ScrollNative.GetWindowThreadProcessId(root, out uint processId) == 0)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        if (!allowOwnProcess && processId == (uint)Environment.ProcessId)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.OwnWindow);
        PixelRect client = ScrollNative.ClientBounds(root);
        if (!client.Contains(bounds)) throw new ScrollCaptureException(ScrollCaptureErrorCode.InvalidRegion);
        var result = new ScrollTarget(root, input, processId, bounds, client, ScrollNative.WindowBounds(root), ScrollNative.GetDpiForWindow(root));
        ScrollNative.Validate(result);
        return result;
    }
}

internal static class ScrollNative
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point(int x, int y) { public int X = x; public int Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    internal readonly struct DpiScope : IDisposable
    {
        private readonly nint previous;
        public DpiScope()
        {
            previous = SetThreadDpiAwarenessContext(new nint(-4));
            if (previous == 0) throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        }
        public void Dispose() => SetThreadDpiAwarenessContext(previous);
    }

    internal static void Validate(ScrollTarget target)
    {
        if (!IsWindow(target.Hwnd) || !IsWindowVisible(target.Hwnd) || IsIconic(target.Hwnd) ||
            GetWindowThreadProcessId(target.Hwnd, out uint processId) == 0 || processId != target.ProcessId ||
            !IsWindow(target.InputHwnd) || GetAncestor(target.InputHwnd, 2) != target.Hwnd ||
            GetWindowThreadProcessId(target.InputHwnd, out uint inputProcess) == 0 || inputProcess != target.ProcessId)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        if (GetDpiForWindow(target.Hwnd) != target.Dpi || target.Dpi == 0 ||
            ClientBounds(target.Hwnd) != target.ClientBounds || WindowBounds(target.Hwnd) != target.WindowBounds)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetChanged);
        // A bounded 5×5 grid includes all corners and the center. The caller keeps its toolbar
        // outside this region. This detects sampled occlusion, not arbitrary per-pixel coverage.
        for (int row = 0; row < 5; row++)
            for (int column = 0; column < 5; column++)
            {
                var point = new Point(target.Bounds.X + (int)((long)(target.Bounds.Width - 1) * column / 4),
                    target.Bounds.Y + (int)((long)(target.Bounds.Height - 1) * row / 4));
                nint visible = WindowFromPoint(point);
                if (visible == 0 || GetAncestor(visible, 2) != target.Hwnd)
                    throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetCovered);
            }
    }

    internal static PixelRect ClientBounds(nint hwnd)
    {
        if (!GetClientRect(hwnd, out var rectangle)) throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        var first = new Point(rectangle.Left, rectangle.Top); var last = new Point(rectangle.Right, rectangle.Bottom);
        if (!ClientToScreen(hwnd, ref first) || !ClientToScreen(hwnd, ref last))
            throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        if (last.X <= first.X || last.Y <= first.Y) throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        return PixelRect.FromEdges(first.X, first.Y, last.X, last.Y);
    }

    internal static PixelRect WindowBounds(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var rectangle) || rectangle.Right <= rectangle.Left || rectangle.Bottom <= rectangle.Top)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.TargetUnavailable);
        return PixelRect.FromEdges(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
    }

    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
