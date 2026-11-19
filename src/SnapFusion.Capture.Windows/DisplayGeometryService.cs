using System.ComponentModel;
using System.Runtime.InteropServices;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Capture.Windows;

public sealed record DisplayInfo(nint Handle, string DeviceName, PixelRect Bounds, PixelRect WorkingArea, bool IsPrimary);

public sealed class DisplayGeometryService
{
    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        using var dpiContext = new DpiAwarenessScope();
        var displays = new List<DisplayInfo>();
        Exception? callbackError = null;
        bool Callback(nint monitor, nint dc, ref NativeMethods.Rect bounds, nint data)
        {
            // Exceptions must not cross an unmanaged callback boundary.
            try
            {
                var info = new NativeMethods.MonitorInfo
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), Device = string.Empty
                };
                if (!NativeMethods.GetMonitorInfo(monitor, ref info))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var rectangle = info.Monitor.ToPixelRect();
                if (!rectangle.IsEmpty)
                    displays.Add(new DisplayInfo(monitor, info.Device, rectangle, info.Work.ToPixelRect(), (info.Flags & 1) != 0));
                return true;
            }
            catch (Exception error)
            {
                callbackError = error;
                return false;
            }
        }

        var succeeded = NativeMethods.EnumDisplayMonitors(0, 0, Callback, 0);
        if (callbackError is not null)
            throw new InvalidOperationException("无法读取显示器几何信息。", callbackError);
        if (!succeeded)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法枚举显示器。");
        if (displays.Count == 0)
            throw new InvalidOperationException("未检测到可截图的显示器；请检查交互式桌面或远程桌面连接。");
        return displays;
    }

    public PixelRect GetVirtualBounds()
    {
        var displays = GetDisplays();
        return PixelRect.FromEdges(displays.Min(x => x.Bounds.X), displays.Min(x => x.Bounds.Y),
            displays.Max(x => x.Bounds.Right), displays.Max(x => x.Bounds.Bottom));
    }

    public PixelPoint GetCursorPosition()
    {
        using var dpiContext = new DpiAwarenessScope();
        if (!NativeMethods.GetCursorPos(out var point))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取桌面光标位置。");
        return new PixelPoint(point.X, point.Y);
    }

    public uint GetDpiForWindow(nint window)
    {
        var dpi = NativeMethods.GetDpiForWindow(window);
        return dpi == 0 ? throw new ArgumentException("窗口句柄无效。", nameof(window)) : dpi;
    }

    public static (double X, double Y) PhysicalToLocalDip(PixelPoint point, PixelPoint origin, double dpiX, double dpiY) =>
        DpiTransform.PhysicalToLocalDip(point, origin, dpiX, dpiY);

    public static PixelPoint LocalDipToPhysical(double x, double y, PixelPoint origin, double dpiX, double dpiY) =>
        DpiTransform.LocalDipToPhysical(x, y, origin, dpiX, dpiY);
}
