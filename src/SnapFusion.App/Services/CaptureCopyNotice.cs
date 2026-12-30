using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Services;

/// <summary>The foreground window that was active before taking the screenshot.</summary>
internal readonly record struct CaptureReturnFocus(nint Handle, uint ThreadId, uint ProcessId)
{
    internal static CaptureReturnFocus Remember()
    {
        nint handle = GetForegroundWindow();
        uint threadId = GetWindowThreadProcessId(handle, out uint processId);
        return new(handle, threadId, processId);
    }

    internal void TryRestore(nint editorHandle, Window? previousWindow)
    {
        // Do not move focus if the user switched elsewhere while the export was running.
        if (Handle == 0 || ThreadId == 0 || editorHandle == 0 || GetForegroundWindow() != editorHandle ||
            GetWindowThreadProcessId(Handle, out uint processId) != ThreadId || processId != ProcessId ||
            IsIconic(Handle)) return;

        // Windows hidden for the capture need to be shown before they can receive focus.
        if (!IsWindowVisible(Handle) && previousWindow is not null &&
            new WindowInteropHelper(previousWindow).Handle == Handle)
        {
            try { ShowWithoutActivation(previousWindow, previousWindow.Show); }
            catch (InvalidOperationException) { return; }
        }
        if (IsWindowVisible(Handle) && GetForegroundWindow() == editorHandle)
            _ = SetForegroundWindow(Handle);
    }

    internal static void ShowWithoutActivation(Window window, Action show)
    {
        bool original = window.ShowActivated;
        window.ShowActivated = false;
        try { show(); }
        finally { window.ShowActivated = original; }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}

/// <summary>Brief clipboard confirmation that leaves mouse and keyboard input with the current app.</summary>
internal sealed class CaptureCopyNotice : Window
{
    private const int ExtendedStyle = -20;
    private const int NoActivate = 0x08000000;
    private const int TransparentToInput = 0x20;
    private readonly DispatcherTimer dismissal = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private readonly PixelRect workingArea;
    private readonly DisplayGeometryService geometry;

    internal CaptureCopyNotice(DisplayGeometryService geometry, PixelPoint? origin, ClipboardReceipt? receipt = null)
    {
        this.geometry = geometry;
        var displays = geometry.GetDisplays();
        var point = origin ?? geometry.GetCursorPosition();
        workingArea = (displays.FirstOrDefault(display => display.Bounds.Contains(point)) ??
            displays.FirstOrDefault(display => display.IsPrimary) ?? displays[0]).WorkingArea;

        Title = "SnapFusion · 已复制截图";
        Width = 120;
        Height = 36;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        Topmost = true;
        IsHitTestVisible = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Content = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromArgb(242, 25, 36, 53)),
            Child = new TextBlock
            {
                Text = UiText.T("✓  已复制截图"), FontSize = 13, Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(handle, ExtendedStyle, GetWindowLongPtr(handle, ExtendedStyle) |
                new nint(NoActivate | TransparentToInput));
            int disableTransitions = 1;
            _ = DwmSetWindowAttribute(handle, 3, ref disableTransitions, sizeof(int));
            PositionNotice();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(PositionNotice), DispatcherPriority.Loaded);
        var watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        Loaded += (_, _) =>
        {
            dismissal.Start();
            if (receipt is not null) watch.Start();
        };
        watch.Tick += (_, _) =>
        {
            if (!IsVisible || receipt?.Changed != true) return;
            watch.Stop();
            var hwnd = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(hwnd, ExtendedStyle, GetWindowLongPtr(hwnd, ExtendedStyle) & ~new nint(TransparentToInput));
            IsHitTestVisible = true;
            Width = 286; Height = 48;
            var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var info = new TextBlock { Text = UiText.T("剪贴板内容已变化"), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            var retry = new Button { Content = UiText.T("再复制"), Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new(12,0,0,0) };
            retry.Click += async (_, _) =>
            {
                retry.IsEnabled = false;
                try
                {
                    bool copied = await receipt.RetryAsync(Clipboard.SetDataObject);
                    info.Text = copied ? UiText.T("已重新复制") : UiText.T("剪贴板又有变化，未写入");
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error) when (error is not OutOfMemoryException) { info.Text = UiText.T("复制失败，请重新截图"); }
                if (!IsVisible) return;
                retry.Visibility = Visibility.Collapsed;
                dismissal.Stop(); dismissal.Interval = TimeSpan.FromMilliseconds(1100); dismissal.Start();
            };
            content.Children.Add(info); content.Children.Add(retry);
            ((Border)Content).Child = content;
            PositionNotice();
            dismissal.Stop(); dismissal.Interval = TimeSpan.FromSeconds(5); dismissal.Start();
        };
        Closed += (_, _) => { dismissal.Stop(); watch.Stop(); receipt?.Dispose(); };
        dismissal.Tick += (_, _) => Close();
    }

    private void PositionNotice()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        double scale = geometry.GetDpiForWindow(handle) / 96d;
        int width = Math.Min(workingArea.Width, (int)Math.Ceiling(Width * scale));
        int height = Math.Min(workingArea.Height, (int)Math.Ceiling(Height * scale));
        int margin = (int)Math.Ceiling(42 * scale);
        _ = SetWindowPos(handle, 0, workingArea.X + (workingArea.Width - width) / 2,
            Math.Max(workingArea.Y, workingArea.Bottom - margin - height), width, height, 0x0014);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int valueSize);
}
