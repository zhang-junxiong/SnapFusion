using System.Runtime.InteropServices;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Recording.Worker;

internal static class TargetValidation
{
    internal static void Validate(RecordingTarget target)
    {
        if (target.Handle == 0 || target.Width < 1 || target.Height < 1 || (long)target.Width * target.Height > 16_777_216)
            throw new InvalidOperationException("TARGET_UNAVAILABLE");
        if (target.Kind == RecordingTargetKind.Window)
        {
            nint hwnd = (nint)target.Handle;
            if (!IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
                GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != target.ProcessId)
                throw new InvalidOperationException("TARGET_UNAVAILABLE");
        }
        else if (target.Kind == RecordingTargetKind.Region)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo((nint)target.Handle, ref info) || info.Monitor.Left != target.MonitorLeft || info.Monitor.Top != target.MonitorTop ||
                target.Left < info.Monitor.Left || target.Top < info.Monitor.Top ||
                (long)target.Left + target.Width > info.Monitor.Right || (long)target.Top + target.Height > info.Monitor.Bottom)
                throw new InvalidOperationException("TARGET_CHANGED");
        }
        else throw new InvalidOperationException("TARGET_UNAVAILABLE");
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
