using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App;

/// <summary>A non-activating countdown so the user can open the menu to capture.</summary>
public sealed class CaptureCountdownWindow : Window
{
    private readonly int seconds;
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock remaining = new() { Foreground = Brushes.White, FontSize = 25, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock cancellationHint = new() { Foreground = Brushes.White, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly DisplayGeometryService geometry = new();
    private HotkeyService? escapeHotkey;
    private HwndSource? source;
    private CancellationTokenRegistration cancellation;
    private PixelRect workingArea;
    private bool started;
    private bool closed;
    private bool positioning;
    private bool completedNormally;

    public CaptureCountdownWindow(int seconds)
    {
        if (seconds is not (3 or 5 or 10)) throw new ArgumentOutOfRangeException(nameof(seconds));
        this.seconds = seconds;
        Title = "SnapFusion · 延时截图";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 360; Height = 200; Background = new SolidColorBrush(Color.FromRgb(15, 23, 42));
        UseLayoutRounding = true;
        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 12) };
        panel.Children.Add(remaining);
        panel.Children.Add(new TextBlock
        {
            Text = "现在可以打开目标菜单或弹窗。倒计时结束时冻结当前画面，再选择区域。",
            Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 8)
        });
        panel.Children.Add(cancellationHint);
        var cancel = new Button { Content = "取消截图", MinHeight = 36, Padding = new Thickness(16, 5, 16, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Focusable = false };
        AutomationProperties.SetName(cancel, "取消延时截图");
        cancel.Click += (_, _) => Finish(false);
        panel.Children.Add(cancel); Content = panel;
        UpdateRemaining();
        SourceInitialized += (_, _) => InitializeNativeWindow();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(PositionWindow), DispatcherPriority.Loaded);
        timer.Tick += (_, _) =>
        {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(seconds)) Finish(true);
            else UpdateRemaining();
        };
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop(); elapsed.Stop(); cancellation.Dispose();
            escapeHotkey?.Dispose(); escapeHotkey = null;
            source?.RemoveHook(WindowHook); source = null;
            completion.TrySetResult(completedNormally);
        };
    }

    public Task<bool> WaitAsync(CancellationToken cancellationToken = default)
    {
        Dispatcher.VerifyAccess();
        if (started || closed) return completion.Task;
        started = true;
        if (cancellationToken.IsCancellationRequested)
        {
            Finish(false);
            return completion.Task;
        }
        try
        {
            cancellation = cancellationToken.Register(() =>
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => Finish(false)));
            });
            Show();
            elapsed.Restart(); timer.Start();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
            Close();
        }
        return completion.Task;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape || e.SystemKey == Key.Escape) { e.Handled = true; Finish(false); }
    }

    private void InitializeNativeWindow()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WindowHook);
        // ShowActivated covers initial show; NOACTIVATE + WM_MOUSEACTIVATE also cover clicking the button.
        Marshal.SetLastPInvokeError(0);
        var previous = SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) | new nint(0x08000080));
        if (previous == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var displays = geometry.GetDisplays();
        var cursor = geometry.GetCursorPosition();
        workingArea = (displays.FirstOrDefault(display => display.Bounds.Contains(cursor)) ?? displays.FirstOrDefault(display => display.IsPrimary) ?? displays[0]).WorkingArea;
        PositionWindow();
        escapeHotkey = new HotkeyService();
        escapeHotkey.Pressed += (_, _) => Finish(false);
        cancellationHint.Text = escapeHotkey.TrySet(new Hotkey(0, 0x1B))
            ? "按 Esc 或点击下方按钮取消。"
            : "Esc 已被占用或无法注册；请点击下方按钮取消。";
    }

    private void PositionWindow()
    {
        if (closed || positioning || source is null || workingArea.IsEmpty) return;
        positioning = true;
        try
        {
            double scale = geometry.GetDpiForWindow(source.Handle) / 96d;
            int width = Math.Min(workingArea.Width, (int)Math.Ceiling(Width * scale));
            int height = Math.Min(workingArea.Height, (int)Math.Ceiling(Height * scale));
            int margin = (int)Math.Ceiling(16 * scale);
            if (!SetWindowPos(source.Handle, new nint(-1), Math.Max(workingArea.X, workingArea.Right - width - margin),
                Math.Max(workingArea.Y, workingArea.Bottom - height - margin), width, height, 0x0010))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { positioning = false; }
    }

    private void UpdateRemaining() => remaining.Text = $"{Math.Max(1, (int)Math.Ceiling(seconds - elapsed.Elapsed.TotalSeconds))} 秒后截图";

    private void Finish(bool success)
    {
        if (closed) return;
        // Closed performs native hotkey/hook cleanup before the continuation starts capture.
        timer.Stop();
        completedNormally = success;
        Close();
    }

    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new nint(3); } // MA_NOACTIVATE, retain the button click.
        if (message == 0x007E) Dispatcher.BeginInvoke(new Action(() => Finish(false))); // Display layout changed.
        return 0;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
