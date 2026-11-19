using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SnapFusion.Capture.Windows;

/// <summary>Restore the original worker-thread context before it returns to the thread pool.</summary>
internal readonly struct DpiAwarenessScope : IDisposable
{
    private readonly nint previous;

    public DpiAwarenessScope()
    {
        previous = NativeMethods.SetThreadDpiAwarenessContext(new nint(-4)); // PER_MONITOR_AWARE_V2
        if (previous == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法启用物理像素坐标；请检查 Windows 版本。");
    }

    public void Dispose() => NativeMethods.SetThreadDpiAwarenessContext(previous);
}
