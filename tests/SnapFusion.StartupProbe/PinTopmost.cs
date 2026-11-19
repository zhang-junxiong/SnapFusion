using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private static async Task VerifyPinTopmostAsync(Process process, string output, Action<string, bool> check)
    {
        nint pin = PinWindows(process).Single();
        var bounds = ReadRectangle(pin);
        var menuBounds = bounds;
        var monitor = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(pin, 2), ref monitor)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        int x = Math.Max(monitor.Work.Left, monitor.Work.Right - (bounds.Right - bounds.Left) - 20);
        int y = Math.Max(monitor.Work.Top, monitor.Work.Bottom - (bounds.Bottom - bounds.Top) - 20);
        if (!SetWindowPos(pin, 0, x, y, 0, 0, 0x15)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        await Until(() => { bounds = ReadRectangle(pin); return bounds.Left == x && bounds.Top == y; }, "PIN_LAYER_PLACEMENT");
        check("normal-pin-layer-fixture-uses-owned-workarea-corner", bounds.Left >= monitor.Work.Left && bounds.Top >= monitor.Work.Top && bounds.Right <= monitor.Work.Right && bounds.Bottom <= monitor.Work.Bottom);
        var point = new HitPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
        var observations = new List<object>();
        bool Observe(string phase, nint expected, bool verify = true)
        {
            nint actual = WindowFromPoint(point);
            GetWindowThreadProcessId(actual, out uint owner);
            var rectangle = ReadRectangle(expected);
            int rank = 0, pinRank = -1, expectedRank = -1;
            EnumWindows((handle, _) => { if (handle == pin) pinRank = rank; if (handle == expected) expectedRank = rank; rank++; return true; }, 0);
            observations.Add(new { phase, expectedHandle = expected.ToInt64(), actualHandle = actual.ToInt64(), owner, pinStyle = GetWindowLongPtr(pin, -20).ToInt64(),
                expectedStyle = GetWindowLongPtr(expected, -20).ToInt64(), expectedWindowStyle = GetWindowLongPtr(expected, -16).ToInt64(),
                expectedHitTest = SendMessage(expected, 0x0084, 0, point.X | (point.Y << 16)).ToInt64(), pinRank, expectedRank,
                left = rectangle.Left, top = rectangle.Top, right = rectangle.Right, bottom = rectangle.Bottom });
            File.WriteAllText(Path.Combine(output, "pin-topmost-observations.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
            if (verify) check("normal-pin-" + phase + "-hit-target", actual == expected);
            return actual == expected;
        }
        check("normal-pin-initial-native-topmost", (GetWindowLongPtr(pin, -20).ToInt64() & 8) != 0);
        await using (var other = await LayerFixture.CreateAsync(bounds))
        {
            observations.Add(new { phase = "first-fixture-show", nativeVisibleAfterWpfShow = other.NativeVisibleAfterWpfShow });
            check("normal-pin-first-other-window-visible", IsWindowVisible(other.Handle));
            await other.RaiseWithoutActivationAsync();
            bool foreground = await other.ActivateForLayerTestAsync(process.Id);
            File.WriteAllText(Path.Combine(output, "pin-layer-foreground-first.json"), JsonSerializer.Serialize(other.ActivationEvidence));
            check("normal-pin-first-other-window-can-be-foreground", foreground);
            check("normal-pin-first-other-window-is-not-topmost", (GetWindowLongPtr(other.Handle, -20).ToInt64() & 8) == 0);
            Observe("above-new-normal-window", pin);
        }
        await TogglePinTopmostAsync(process, pin, menuBounds, bounds);
        check("normal-pin-menu-clears-native-topmost", (GetWindowLongPtr(pin, -20).ToInt64() & 8) == 0);
        bool belowTarget;
        await using (var other = await LayerFixture.CreateAsync(bounds))
        {
            observations.Add(new { phase = "second-fixture-show", nativeVisibleAfterWpfShow = other.NativeVisibleAfterWpfShow });
            check("normal-pin-second-other-window-visible", IsWindowVisible(other.Handle));
            await other.RaiseWithoutActivationAsync();
            bool foreground = await other.ActivateForLayerTestAsync(process.Id);
            File.WriteAllText(Path.Combine(output, "pin-layer-foreground-second.json"), JsonSerializer.Serialize(other.ActivationEvidence));
            check("normal-pin-second-other-window-can-be-foreground", foreground);
            check("normal-pin-second-other-window-is-not-topmost", (GetWindowLongPtr(other.Handle, -20).ToInt64() & 8) == 0);
            belowTarget = Observe("below-new-normal-window", other.Handle, verify: false);
            await TogglePinTopmostAsync(process, pin, menuBounds, bounds);
            check("normal-pin-menu-restores-native-topmost", (GetWindowLongPtr(pin, -20).ToInt64() & 8) != 0);
            Observe("above-existing-normal-window", pin);
            await Until(() => GetForegroundWindow() == other.Handle, "PIN_TOPMOST_FOCUS_RETURN");
            check("normal-pin-topmost-menu-keeps-other-window-foreground", true);
        }
        check("normal-pin-topmost-keeps-no-activate-style", (GetWindowLongPtr(pin, -20).ToInt64() & 0x08000000) != 0);
        check("normal-pin-topmost-keeps-original-window", PinWindows(process).SequenceEqual(new[] { pin }));
        check("normal-pin-below-new-normal-window-hit-target", belowTarget);
    }

    private static async Task TogglePinTopmostAsync(Process process, nint pin, NativeRectangle menuBounds, NativeRectangle layerBounds)
    {
        bool before = (GetWindowLongPtr(pin, -20).ToInt64() & 8) != 0;
        await InvokePinMenuAsync(process, pin, menuBounds, "切换置顶");
        await Until(() => ((GetWindowLongPtr(pin, -20).ToInt64() & 8) != 0) != before, "PIN_TOPMOST_STYLE_CHANGED");
        await MovePinAsync(pin, layerBounds);
    }

    private static int menuObservationIndex;

    private static async Task InvokePinMenuAsync(Process process, nint pin, NativeRectangle menuBounds, string name)
    {
        // WPF routes native mouse messages through the actual pointer. Keep that pointer
        // unchanged and put an opaque point of our generated pin beneath it. After the pin
        // is made non-topmost, NOZORDER alone can leave it behind the Workbench/fixture.
        if (!GetCursorPos(out var pointer)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        var target = new NativeRectangle { Left = pointer.X - 8, Top = pointer.Y - 8,
            Right = pointer.X - 8 + menuBounds.Right - menuBounds.Left, Bottom = pointer.Y - 8 + menuBounds.Bottom - menuBounds.Top };
        await MovePinAsync(pin, target);
        if (!SetWindowPos(pin, 0, 0, 0, 0, 0, 0x0013)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        int observation = Interlocked.Increment(ref menuObservationIndex);
        string stage = "target";
        try
        {
            await Until(() => WindowFromPoint(new HitPoint(pointer.X, pointer.Y)) == pin, "PIN_MENU_TARGET_VISIBLE");
            if (!GetCursorPos(out var unchanged) || unchanged.X != pointer.X || unchanged.Y != pointer.Y)
                throw new InvalidOperationException("PIN_MENU_POINTER_CHANGED");
            var client = pointer;
            if (!ScreenToClient(pin, ref client) || !GetClientRect(pin, out var clientBounds))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            if (client.X < 0 || client.Y < 0 || client.X >= clientBounds.Right || client.Y >= clientBounds.Bottom ||
                client.X > short.MaxValue || client.Y > short.MaxValue)
                throw new InvalidOperationException("PIN_MENU_CLIENT_POINT");
            int position = (client.X & 0xffff) | (client.Y << 16);
            stage = "right-button";
            SendMessage(pin, 0x0200, 0, position);
            SendMessage(pin, 0x0204, 2, position);
            SendMessage(pin, 0x0205, 0, position);
            AutomationElement? command = null;
            await Until(() =>
            {
                foreach (nint window in OwnedWindows(process).Where(IsWindowVisible))
                {
                    command = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                        new PropertyCondition(AutomationElement.NameProperty, name)));
                    if (command is not null && command.Current.ProcessId == process.Id && command.Current.IsEnabled) return true;
                }
                return false;
            }, "PIN_MENU_" + name);
            stage = "invoke";
            ((InvokePattern)command!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            stage = "invoked";
        }
        finally
        {
            if (probeEvidenceDirectory is { } output)
            {
                var pinRectangle = ReadRectangle(pin);
                File.WriteAllText(Path.Combine(output, $"pin-menu-{observation:D2}.json"), JsonSerializer.Serialize(new
                {
                    command = name, stage, pointer, pinBounds = new { pinRectangle.Left, pinRectangle.Top, pinRectangle.Right, pinRectangle.Bottom },
                    pinStyle = GetWindowLongPtr(pin, -20).ToInt64(),
                    foreground = GetForegroundWindow().ToInt64(), pointerHit = WindowFromPoint(new HitPoint(pointer.X, pointer.Y)).ToInt64(),
                    ownedWindows = OwnedWindows(process).Where(IsWindowVisible).Select(window =>
                    {
                        bool boundsAvailable = GetWindowRect(window, out var rectangle);
                        return new { handle = window.ToInt64(), nativeClass = WindowClass(window), boundsAvailable,
                            bounds = new { rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom } };
                    }).ToArray()
                }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
            }
        }
    }

    private static async Task MovePinAsync(nint pin, NativeRectangle target)
    {
        if (!SetWindowPos(pin, 0, target.Left, target.Top, 0, 0, 0x15)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        await Until(() => { var actual = ReadRectangle(pin); return actual.Left == target.Left && actual.Top == target.Top; }, "PIN_LAYER_MOVED");
    }

    private sealed class LayerFixture : IAsyncDisposable
    {
        private readonly TaskCompletionSource<LayerFixture> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Window? window;
        private Dispatcher? dispatcher;
        public nint Handle { get; private set; }
        public bool NativeVisibleAfterWpfShow { get; private set; }
        public object? ActivationEvidence { get; private set; }
        public static Task<LayerFixture> CreateAsync(NativeRectangle bounds)
        {
            var result = new LayerFixture();
            var thread = new Thread(() =>
            {
                try
                {
                    SetThreadDpiAwarenessContext(new nint(-4));
                    result.dispatcher = Dispatcher.CurrentDispatcher;
                    result.window = new Window { Title = "SnapFusion owned layer fixture", Left = bounds.Left, Top = bounds.Top,
                        Width = bounds.Right - bounds.Left, Height = bounds.Bottom - bounds.Top, WindowStyle = WindowStyle.None,
                        ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = false,
                        Background = Brushes.DarkBlue, WindowStartupLocation = WindowStartupLocation.Manual };
                    result.window.SourceInitialized += (_, _) =>
                        ((HwndSource)PresentationSource.FromVisual(result.window!)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                    result.window.Show();
                    result.Handle = new WindowInteropHelper(result.window).Handle;
                    result.NativeVisibleAfterWpfShow = IsWindowVisible(result.Handle);
                    ShowWindow(result.Handle, 4); // Explicit SW_SHOWNOACTIVATE after the helper's hidden startup hint.
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var dpi = VisualTreeHelper.GetDpi(result.window);
                        result.window.Width = (bounds.Right - bounds.Left) / dpi.DpiScaleX;
                        result.window.Height = (bounds.Bottom - bounds.Top) / dpi.DpiScaleY;
                        result.window.UpdateLayout();
                        if (!SetWindowPos(result.Handle, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0014))
                            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
                    }
                    var actual = ReadRectangle(result.Handle);
                    if (actual.Left != bounds.Left || actual.Top != bounds.Top || actual.Right != bounds.Right || actual.Bottom != bounds.Bottom)
                        throw new InvalidOperationException("LAYER_FIXTURE_PHYSICAL_BOUNDS");
                    result.ready.TrySetResult(result);
                    Dispatcher.Run();
                }
                catch (Exception error) { result.ready.TrySetException(error); result.closed.TrySetException(error); }
                finally { result.window?.Close(); result.closed.TrySetResult(); }
            }) { IsBackground = true, Name = "SnapFusion probe layer fixture" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            return result.ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        public async ValueTask DisposeAsync()
        {
            _ = dispatcher!.BeginInvoke(new Action(() => { window!.Close(); dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }));
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        public async Task RaiseWithoutActivationAsync()
        {
            await dispatcher!.InvokeAsync(() =>
            {
                if (!SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x13)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            }, DispatcherPriority.ApplicationIdle);
        }
        public async Task<bool> ActivateForLayerTestAsync(int ownedApplicationProcess)
        {
            bool accepted = await dispatcher!.InvokeAsync(() =>
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint currentOwner);
                return (currentOwner == ownedApplicationProcess || currentOwner == Environment.ProcessId || currentOwner == 0) && window!.Activate();
            });
            nint foreground = GetForegroundWindow();
            GetWindowThreadProcessId(foreground, out uint foregroundProcess);
            bool uiaRequested = false;
            string? uiaError = null;
            // Only request focus while this probe's own application still owns the foreground.
            if (foreground != Handle && foregroundProcess == ownedApplicationProcess)
            {
                uiaRequested = true;
                try { AutomationElement.FromHandle(Handle).SetFocus(); }
                catch (Exception error) when (error is InvalidOperationException or COMException) { uiaError = error.GetType().Name; }
                foreground = GetForegroundWindow();
                GetWindowThreadProcessId(foreground, out foregroundProcess);
            }
            ActivationEvidence = new { activateReturned = accepted, foregroundIsFixture = foreground == Handle,
                foregroundProcess, fixtureProcess = Environment.ProcessId, nativeVisible = IsWindowVisible(Handle), uiaRequested, uiaError };
            return foreground == Handle;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct HitPoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct NativeCursorPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeMonitorInfo { public uint Size; public NativeRectangle Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(HitPoint point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out NativeCursorPoint point);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ScreenToClient(nint window, ref NativeCursorPoint point);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint window, out NativeRectangle rectangle);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)] private static extern bool GetMonitorInfo(nint monitor, ref NativeMonitorInfo info);
}
