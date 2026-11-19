using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

/// <summary>Explicit setup followed by observation-only manual input. No user profile or clipboard access.</summary>
internal static class ManualPinRecoveryProbe
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(20);
    private const string Scope = "One diagnostic-prepared production pin starts in pass-through mode. Only actual target-window mouse down/up/click events and production recover-hotkey notifications can satisfy interaction checks. No injected input, direct recovery invocation, user profile or clipboard access. This is not menu-based enabling, tray-menu recovery, or human physical-input acceptance.";

    internal static async Task<int> RunAsync(string directory)
    {
        FreshDirectory(directory);
        string data = Path.Combine(directory, "local-data"), targetDirectory = Path.Combine(directory, "target");
        string nonce = Guid.NewGuid().ToString("N");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = true, PinRecoverModifiers = 7, PinRecoverKey = 0x78,
            HistoryEnabled = false, SensitiveMode = true, SourceAppEnabled = false, RestorePins = false, StartupEnabled = false
        });
        var clock = Stopwatch.StartNew();
        var source = new[] { Evidence(typeof(App).Assembly), Evidence(typeof(PinWindow).Assembly) };
        var workbench = new WorkbenchWindow(false, data);
        HotkeyService recovery = (HotkeyService)(typeof(WorkbenchWindow).GetField("recoverHotkeys", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(workbench)
            ?? throw new InvalidOperationException("PRODUCTION_RECOVERY_SERVICE_MISSING"));
        Process? child = null; PinWindow? pin = null; TargetReady? target = null; TargetState? targetState = null;
        nint mainHandle = 0, pinHandle = 0;
        int recoveryPresses = 0; bool ready = false, stopped = false, mainClosed = false, forcedChildStop = false;
        bool released = false, markerRemoved = false, targetExited = false, sourcesUnchanged = false;
        string? failure = null, cleanupFailure = null;
        var recoveries = new List<RecoveryObservation>();
        var transitions = new List<object>();
        MouseClick? recoveryClick = null; long recoveryTick = 0; bool recoveryConfirmed = false;
        workbench.Closed += (_, _) => mainClosed = true;
        recovery.Pressed += RecoveryPressed;
        try
        {
            if (recovery.Current != new Hotkey(7, 0x78)) throw new InvalidOperationException("PRODUCTION_RECOVERY_HOTKEY_CONFLICT");
            workbench.Show(); await workbench.PersistenceReady; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            mainHandle = new WindowInteropHelper(workbench).Handle;
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("APPHOST_PATH_MISSING");
            if (!string.Equals(Path.GetFileName(executable), "SnapFusion.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("RUN_WITH_REAL_APPHOST");
            var start = new ProcessStartInfo(executable)
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("--manual-pin-target"); start.ArgumentList.Add(targetDirectory);
            start.ArgumentList.Add(nonce); start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            child = Process.Start(start) ?? throw new InvalidOperationException("TARGET_PROCESS_START_FAILED");
            var startup = Stopwatch.StartNew(); string targetReady = Path.Combine(targetDirectory, "ready.json");
            while (!File.Exists(targetReady))
            {
                if (child.HasExited || startup.Elapsed > TimeSpan.FromSeconds(10)) throw new InvalidOperationException("TARGET_READY_TIMEOUT");
                await Task.Delay(50);
            }
            target = Read<TargetReady>(targetReady);
            if (target.Nonce != nonce || target.ProcessId != child.Id || target.ParentProcessId != Environment.ProcessId ||
                Owner((nint)target.Handle) != child.Id || !IsWindowVisible((nint)target.Handle) || target.Topmost)
                throw new InvalidOperationException("TARGET_OWNERSHIP_OR_STYLE_INVALID");
            if (RootAt(target.X, target.Y) != (nint)target.Handle) throw new InvalidOperationException("TARGET_POINT_OCCLUDED_BEFORE_SETUP");
            byte[] pixels = new byte[480 * 160 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 210; pixels[i + 1] = 155; pixels[i + 2] = 40; pixels[i + 3] = 255; }
            var image = BitmapSource.Create(480, 160, 96, 96, PixelFormats.Bgra32, null, pixels, 480 * 4); image.Freeze();
            pin = workbench.Pins.Create(image, new PixelPoint(target.X - 240, target.Y - 80));
            pin.SetOpacity(.55); pin.SetPassThrough(true); // Explicit fixture setup, not a user menu action.
            pinHandle = pin.WindowHandle;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100);
            var initial = Observe(pinHandle, (nint)target.Handle, target.X, target.Y, Environment.ProcessId, child.Id);
            if (!initial.PassesThrough || !pin.IsPassThrough) throw new InvalidOperationException("PREPARED_PIN_NOT_OVER_OWNED_TARGET");
            Write(targetDirectory, "armed.json", new Armed(nonce, Environment.ProcessId, child.Id, pinHandle.ToInt64(), target.Handle));
            transitions.Add(new { stage = "diagnostic-setup", utc = DateTimeOffset.UtcNow, pin = pin.GetSnapshot(), initial });
            ready = true;
            Write(directory, "ready.json", new
            {
                ready, processId = Environment.ProcessId, mainHandle = mainHandle.ToInt64(), target, pinHandle = pinHandle.ToInt64(),
                initial, source, setup = "Diagnostic created one pin and enabled pass-through before ready. This does not test the pin menu.",
                recoverHotkey = "Ctrl+Alt+Shift+F9", stopFile = Path.Combine(directory, "STOP"), timeoutSeconds = Budget.TotalSeconds,
                instructions = "Address only the titled target window. Click the button center at target.X/Y, wait for target/state.json acceptedClicks>0, then press Ctrl+Alt+Shift+F9 in that window. Wait for state.json recoveryConfirmed=true, then create STOP. Keep the target position unchanged."
            });
            while (true)
            {
                if (File.Exists(Path.Combine(directory, "STOP"))) { stopped = true; break; }
                if (clock.Elapsed > Budget) throw new TimeoutException("MANUAL_PIN_BUDGET_EXCEEDED");
                if (mainClosed || child.HasExited) throw new InvalidOperationException("OWNED_WINDOW_CLOSED_BEFORE_STOP");
                if (failure is not null) break;
                if (!IsWindow(pinHandle) || Owner(pinHandle) != Environment.ProcessId) throw new InvalidOperationException("PREPARED_PIN_DISAPPEARED");
                targetState = ReadTargetState();
                if (targetState?.Failure is not null) throw new InvalidOperationException("TARGET_INPUT_OBSERVATION_FAILED");
                if (recoveryClick is not null && !recoveryConfirmed)
                {
                    var after = Observe(pinHandle, (nint)target.Handle, recoveryClick.Up.X, recoveryClick.Up.Y, Environment.ProcessId, child.Id);
                    if (after.Recovered && !pin.IsPassThrough && recovery.Current == new Hotkey(7, 0x78))
                    {
                        recoveryConfirmed = true;
                        transitions.Add(new { stage = "production-hotkey-recovered", utc = DateTimeOffset.UtcNow, after, pin = pin.GetSnapshot(), clickId = recoveryClick.Id });
                    }
                    else if (Stopwatch.GetElapsedTime(recoveryTick) > TimeSpan.FromSeconds(2))
                        throw new InvalidOperationException("PRODUCTION_HOTKEY_DID_NOT_RESTORE_PIN_HIT");
                }
                Write(directory, "state.json", new
                {
                    ready, targetAcceptedClicks = targetState?.AcceptedClicks ?? 0, recoveryPresses, recoveryConfirmed,
                    pin = pin.GetSnapshot(), targetState, recoveries, transitions
                });
                await Task.Delay(150);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = SafeFailure(error); }
        finally
        {
            recovery.Pressed -= RecoveryPressed;
            try { if (Directory.Exists(targetDirectory)) Write(targetDirectory, "STOP", new { reason = "parent-cleanup" }); }
            catch (Exception error) when (error is not OutOfMemoryException) { cleanupFailure = SafeFailure(error); }
            try { await workbench.CloseSessionAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { cleanupFailure = SafeFailure(error); try { workbench.Pins.CloseAll(); workbench.Close(); } catch (Exception) { } }
            if (child is not null)
            {
                try
                {
                    if (!child.HasExited)
                    {
                        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                        catch (TimeoutException) { forcedChildStop = true; child.Kill(entireProcessTree: true); await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                    }
                    targetExited = child.HasExited && child.ExitCode == 0;
                    if (File.Exists(Path.Combine(targetDirectory, "state.json"))) targetState = ReadTargetState();
                }
                catch (Exception error) when (error is not OutOfMemoryException) { cleanupFailure ??= SafeFailure(error); }
                finally { child.Dispose(); }
            }
            released = mainClosed && !IsWindow(mainHandle) && !IsWindow(pinHandle) && (target is null || !IsWindow((nint)target.Handle));
            markerRemoved = !File.Exists(Path.Combine(data, "session.running"));
            try { sourcesUnchanged = source.All(item => Hash(item.Path) == item.Sha256); }
            catch (Exception error) when (error is not OutOfMemoryException) { cleanupFailure ??= SafeFailure(error); }
            bool passed = ready && stopped && recoveryConfirmed && (targetState?.AcceptedClicks ?? 0) > 0 && recoveryPresses > 0
                && targetExited && released && markerRemoved && !forcedChildStop && sourcesUnchanged && failure is null && cleanupFailure is null;
            Write(directory, "report.json", new
            {
                passed, ready, stopped, recoveryPresses, recoveryConfirmed, targetState, recoveries, transitions, source, sourcesUnchanged,
                cleanup = new { targetExited, forcedChildStop, allWindowsReleased = released, markerRemoved }, failure, cleanupFailure, scope = Scope
            });
        }
        return ready && stopped && recoveryConfirmed && (targetState?.AcceptedClicks ?? 0) > 0 && recoveryPresses > 0 && targetExited
            && released && markerRemoved && !forcedChildStop && sourcesUnchanged && failure is null && cleanupFailure is null ? 0 : 1;

        TargetState? ReadTargetState()
        {
            string path = Path.Combine(targetDirectory, "state.json");
            if (!File.Exists(path)) return null;
            var value = Read<TargetState>(path);
            if (value.Nonce != nonce || value.ProcessId != target?.ProcessId) throw new InvalidOperationException("TARGET_STATE_IDENTITY_MISMATCH");
            return value;
        }
        void RecoveryPressed(object? sender, EventArgs args)
        {
            try
            {
                recoveryPresses++;
                var state = ReadTargetState();
                var click = state?.LastAcceptedClick;
                bool ordered = ready && click is not null && click.Down.PassesThrough && click.Up.PassesThrough && click.Accepted
                    && click.AtUtc <= DateTimeOffset.UtcNow && recovery.Current == new Hotkey(7, 0x78);
                recoveries.Add(new RecoveryObservation(recoveryPresses, DateTimeOffset.UtcNow, ordered, click?.Id,
                    GetForegroundWindow().ToInt64(), target?.Handle ?? 0));
                if (!ordered) { failure ??= "RECOVERY_HOTKEY_PRECEDED_ACCEPTED_TARGET_CLICK"; return; }
                recoveryClick = click; recoveryTick = Stopwatch.GetTimestamp();
            }
            catch (Exception error) when (error is not OutOfMemoryException) { failure ??= SafeFailure(error); }
        }
    }

    internal static async Task<int> RunTargetAsync(string directory, string nonce, int parentPid)
    {
        if (nonce.Length != 32 || !Guid.TryParseExact(nonce, "N", out _) || parentPid <= 0 || parentPid == Environment.ProcessId)
            throw new InvalidOperationException("TARGET_ARGUMENTS_INVALID");
        FreshDirectory(directory);
        using var parent = Process.GetProcessById(parentPid);
        var button = new Button { Content = "点击此处验证穿透", Width = 320, Height = 110, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var message = new TextBlock { Text = "等待贴图准备完成", TextAlignment = TextAlignment.Center, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
        var panel = new Grid { Background = Brushes.WhiteSmoke };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); panel.RowDefinitions.Add(new RowDefinition()); panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = "自有下层窗口 · 穿透验收", FontSize = 22, Margin = new Thickness(20) };
        panel.Children.Add(title); panel.Children.Add(button); Grid.SetRow(button, 1); panel.Children.Add(message); Grid.SetRow(message, 2);
        var window = new Window { Title = "SnapFusion · 穿透点击目标 · " + nonce[..8], Content = panel, Left = 80, Top = 80,
            Width = 520, Height = 380, Topmost = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual };
        bool closed = false, stopped = false; string? failure = null;
        nint handle = 0; int acceptedClicks = 0, observedClicks = 0;
        HitEvidence? down = null, up = null; long mouseDownTick = 0; MouseClick? last = null;
        var clock = Stopwatch.StartNew();
        using var events = new StreamWriter(new FileStream(Path.Combine(directory, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        window.Closed += (_, _) => closed = true;
        button.PreviewMouseDown += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Left) return;
            down = ReadInput(args); up = null; mouseDownTick = Stopwatch.GetTimestamp();
            Log("mouse-down", down);
        };
        button.PreviewMouseUp += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Left) return;
            up = ReadInput(args); Log("mouse-up", up);
        };
        button.Click += (_, _) =>
        {
            observedClicks++;
            bool accepted = down?.PassesThrough == true && up?.PassesThrough == true && Stopwatch.GetElapsedTime(mouseDownTick) < TimeSpan.FromSeconds(2);
            if (accepted)
            {
                acceptedClicks++; last = new MouseClick(acceptedClicks, DateTimeOffset.UtcNow, down!, up!, true);
                message.Text = "已收到穿透点击。现在按 Ctrl+Alt+Shift+F9。";
            }
            Log("button-click", new { observedClicks, accepted, last }); down = up = null;
            SaveState();
        };
        try
        {
            window.Show(); window.Activate(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            handle = new WindowInteropHelper(window).Handle;
            Point center = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var ready = new TargetReady(nonce, Environment.ProcessId, parentPid, handle.ToInt64(), window.Title,
                (int)Math.Round(center.X), (int)Math.Round(center.Y), (Style(handle) & 8) != 0);
            Write(directory, "ready.json", ready); SaveState();
            bool armedMessage = false;
            while (!closed)
            {
                if (File.Exists(Path.Combine(directory, "STOP"))) { stopped = true; break; }
                if (parent.HasExited || clock.Elapsed > Budget + TimeSpan.FromSeconds(20)) throw new TimeoutException("TARGET_PARENT_EXITED_OR_TIMEOUT");
                if (!armedMessage && File.Exists(Path.Combine(directory, "armed.json")))
                { message.Text = "点击上方按钮中心，再按 Ctrl+Alt+Shift+F9。"; armedMessage = true; }
                await Task.Delay(100);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = SafeFailure(error); }
        finally
        {
            window.Close(); SaveState();
            Write(directory, "report.json", new { stopped, closed, acceptedClicks, observedClicks, last, failure,
                released = !IsWindow(handle), scope = "Own ordinary non-topmost window only. No input injection or feature invocation; mouse events are observed on its button." });
        }
        return stopped && closed && failure is null && !IsWindow(handle) ? 0 : 1;

        HitEvidence? ReadInput(MouseButtonEventArgs args)
        {
            try
            {
                string path = Path.Combine(directory, "armed.json"); if (!File.Exists(path)) return null;
                Armed armed = Read<Armed>(path);
                if (armed.Nonce != nonce || armed.ParentProcessId != parentPid || armed.TargetProcessId != Environment.ProcessId || armed.TargetHandle != handle.ToInt64())
                    throw new InvalidOperationException("ARMED_IDENTITY_MISMATCH");
                Point point = button.PointToScreen(args.GetPosition(button));
                return Observe((nint)armed.PinHandle, handle, (int)Math.Round(point.X), (int)Math.Round(point.Y), parentPid, Environment.ProcessId);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { failure ??= SafeFailure(error); return null; }
        }
        void Log(string kind, object? value) => events.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, kind, value }));
        void SaveState() => Write(directory, "state.json", new TargetState(nonce, Environment.ProcessId, acceptedClicks, observedClicks, last, closed, failure));
    }

    private static HitEvidence Observe(nint pin, nint target, int x, int y, int parentPid, int targetPid)
    {
        GetWindowRect(pin, out Bounds bounds); nint hit = RootAt(x, y); long pinStyle = Style(pin), targetStyle = Style(target);
        bool owned = IsWindow(pin) && IsWindow(target) && Owner(pin) == parentPid && Owner(target) == targetPid;
        return new HitEvidence(x, y, pin.ToInt64(), target.ToInt64(), Owner(pin), Owner(target), bounds,
            IsWindowVisible(pin), IsWindowVisible(target), (pinStyle & 8) != 0, (targetStyle & 8) != 0, (pinStyle & 0x20) != 0,
            hit.ToInt64(), Owner(hit), owned, GetForegroundWindow().ToInt64());
    }
    private static uint Owner(nint window) { GetWindowThreadProcessId(window, out uint process); return process; }
    private static nint RootAt(int x, int y) => GetAncestor(WindowFromPoint(new NativePoint(x, y)), 2);
    private static long Style(nint window) => GetWindowLongPtr(window, -20).ToInt64();
    private static void FreshDirectory(string directory)
    {
        if (File.Exists(directory) || Directory.Exists(directory)) throw new IOException("MANUAL_PIN_REQUIRES_FRESH_DIRECTORY");
        Directory.CreateDirectory(directory);
    }
    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("MANUAL_PIN_JSON_INVALID");
    private static void Write(string directory, string file, object value)
    {
        string temporary = Path.Combine(directory, file + ".tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json)); File.Move(temporary, Path.Combine(directory, file), true);
    }
    private static SourceEvidence Evidence(Assembly assembly) => new(assembly.GetName().Name!, assembly.Location, Hash(assembly.Location));
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string SafeFailure(Exception error) => error is InvalidOperationException or TimeoutException ? error.Message : error.GetType().Name;
    private sealed record SourceEvidence(string Name, string Path, string Sha256);
    private sealed record TargetReady(string Nonce, int ProcessId, int ParentProcessId, long Handle, string Title, int X, int Y, bool Topmost);
    private sealed record Armed(string Nonce, int ParentProcessId, int TargetProcessId, long PinHandle, long TargetHandle);
    private sealed record TargetState(string Nonce, int ProcessId, int AcceptedClicks, int ObservedClicks, MouseClick? LastAcceptedClick, bool Closed, string? Failure);
    private sealed record MouseClick(int Id, DateTimeOffset AtUtc, HitEvidence Down, HitEvidence Up, bool Accepted);
    private sealed record RecoveryObservation(int Id, DateTimeOffset AtUtc, bool FollowsAcceptedClick, int? ClickId, long Foreground, long TargetHandle);
    private sealed record HitEvidence(int X, int Y, long PinHandle, long TargetHandle, uint PinOwner, uint TargetOwner, Bounds PinBounds,
        bool PinVisible, bool TargetVisible, bool PinTopmost, bool TargetTopmost, bool PassThroughStyle,
        long HitRoot, uint HitOwner, bool OwnedScopes, long Foreground)
    {
        public bool Covered => X >= PinBounds.Left && X < PinBounds.Right && Y >= PinBounds.Top && Y < PinBounds.Bottom;
        public bool PassesThrough => OwnedScopes && Covered && PinVisible && TargetVisible && PinTopmost && !TargetTopmost && PassThroughStyle && HitRoot == TargetHandle && HitOwner == TargetOwner;
        public bool Recovered => OwnedScopes && Covered && PinVisible && TargetVisible && PinTopmost && !TargetTopmost && !PassThroughStyle && HitRoot == PinHandle && HitOwner == PinOwner;
    }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
}
