using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SnapFusion.App.Services;

/// <summary>Suppress only our windows' DWM transitions while hiding them for capture.</summary>
internal sealed partial class CaptureWindowTransitions : IDisposable
{
    private const uint TransitionsForceDisabled = 3; // DWMWA_TRANSITIONS_FORCEDISABLED (BOOL).
    private readonly List<(nint Handle, int? Restore)> handles = [];
    private readonly System.Windows.Threading.Dispatcher dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private bool disposed;
    private CaptureWindowTransitions() { }

    internal static CaptureWindowTransitions Disable(params Window?[] windows)
    {
        var scope = new CaptureWindowTransitions();
        try
        {
            foreach (var window in windows.OfType<Window>().Distinct())
            {
                nint handle = new WindowInteropHelper(window).Handle;
                if (handle == 0) continue;
                int disabled = 1;
                int result = DwmSetWindowAttribute(handle, TransitionsForceDisabled, ref disabled, sizeof(int));
                if (result < 0)
                    throw new CapturePreparationException("无法停用截图窗口的过渡动画，本次截图已取消。请检查桌面会话后重试。",
                        new COMException("DWM_TRANSITIONS_FAILED", result));
                scope.handles.Add((handle, 0));
            }
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }

    // Recording and scroll controls permanently suppress their own transitions. Observe their
    // visibility without resetting that policy when this short capture scope ends.
    internal void ObserveAlreadyNonAnimating(params Window?[] windows)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        foreach (var window in windows.OfType<Window>())
        {
            nint handle = new WindowInteropHelper(window).Handle;
            if (handle != 0 && handles.All(entry => entry.Handle != handle)) handles.Add((handle, null));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var entry in handles)
        {
            if (entry.Restore is not int disabled) continue;
            // The window can already have closed during cancellation or application exit.
            if (IsWindow(entry.Handle)) _ = DwmSetWindowAttribute(entry.Handle, TransitionsForceDisabled, ref disabled, sizeof(int));
        }
        handles.Clear();
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
}
