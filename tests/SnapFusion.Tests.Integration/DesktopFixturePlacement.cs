using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SnapFusion.Tests.Integration;

internal static class DesktopFixturePlacement
{
    // GetCursorPos and WindowFromPoint use physical pixels in these PerMonitorV2 fixtures.
    // Window.Left/Top use DIP, so place the HWND itself and preserve the original test dimensions.
    internal static void CenterOnPhysicalPoint(Window window, int x, int y)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        for (int pass = 0; pass < 2; pass++)
        {
            window.UpdateLayout();
            Assert.True(GetWindowRect(handle, out var rectangle));
            Assert.True(SetWindowPos(handle, new nint(-1), x - (rectangle.Right - rectangle.Left) / 2,
                y - (rectangle.Bottom - rectangle.Top) / 2, 0, 0, 0x0011)); // SWP_NOSIZE | SWP_NOACTIVATE
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
