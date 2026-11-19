using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Services;

internal sealed class WindowWorkArea
{
    private readonly Window window;
    private readonly Action<Exception> reportFailure;
    private readonly double minimumWidth, minimumHeight;
    private readonly DisplayGeometryService geometry = new();
    private HwndSource? source;
    private bool queued, closed;

    internal WindowWorkArea(Window window, Action<Exception> reportFailure)
    {
        this.window = window; this.reportFailure = reportFailure;
        minimumWidth = window.MinWidth; minimumHeight = window.MinHeight;
        window.SourceInitialized += (_, _) =>
        {
            source = (HwndSource)PresentationSource.FromVisual(window);
            source.AddHook(Hook); QueueUpdate();
        };
        window.IsVisibleChanged += (_, _) => { if (window.IsVisible) QueueUpdate(); };
        window.StateChanged += (_, _) => QueueUpdate();
        // Image also owns this bubbling event and raises it on first measure.
        window.DpiChanged += (_, args) => { if (ReferenceEquals(args.OriginalSource, window)) QueueUpdate(); };
        window.Closed += (_, _) => { closed = true; source?.RemoveHook(Hook); source = null; };
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Leave native processing intact; DPI uses Window.DpiChanged above.
        if (message is 0x007E or 0x001A or 0x0232) QueueUpdate();
        return 0;
    }

    private void QueueUpdate()
    {
        if (source is null || closed || queued) return;
        queued = true;
        window.Dispatcher.BeginInvoke(() =>
        {
            queued = false;
            if (source is null || closed) return;
            try
            {
                nint monitor = MonitorFromWindow(source.Handle, 2);
                var display = geometry.GetDisplays().FirstOrDefault(d => d.Handle == monitor);
                if (display is null || display.WorkingArea.IsEmpty) return;
                Apply(display.WorkingArea, geometry.GetDpiForWindow(source.Handle) / 96d);
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
            { reportFailure(error); }
        }, DispatcherPriority.Loaded);
    }

    internal void Apply(PixelRect workArea, double scale)
    {
        if (workArea.IsEmpty || !double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(workArea));
        double width = workArea.Width / scale, height = workArea.Height / scale;
        window.MinWidth = Math.Min(minimumWidth, width); window.MinHeight = Math.Min(minimumHeight, height);
        if (window.WindowState != WindowState.Normal) return;
        window.Width = Math.Clamp(window.Width, window.MinWidth, width); window.Height = Math.Clamp(window.Height, window.MinHeight, height);
        if (source is null || closed) return;
        if (!GetWindowRect(source.Handle, out var bounds)) throw new Win32Exception(Marshal.GetLastWin32Error());
        int x = Math.Clamp(bounds.Left, workArea.X, Math.Max(workArea.X, workArea.Right - (bounds.Right - bounds.Left)));
        int y = Math.Clamp(bounds.Top, workArea.Y, Math.Max(workArea.Y, workArea.Bottom - (bounds.Bottom - bounds.Top)));
        if ((x != bounds.Left || y != bounds.Top) && !SetWindowPos(source.Handle, 0, x, y, 0, 0, 0x0015))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WindowRect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
