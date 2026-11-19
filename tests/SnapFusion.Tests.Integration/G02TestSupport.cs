using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>G02 专项共用的证据目录、STA、自有夹具进程与原生消息辅助。</summary>
internal static class G02TestSupport
{
    internal const string EvidenceVariable = "SNAPFUSION_G02_EVIDENCE_DIR";
    internal const uint SwpNosize = 0x0001;
    internal const uint SwpNomove = 0x0002;
    internal const uint SwpNozorder = 0x0004;
    internal const uint SwpNoactivate = 0x0010;
    internal const uint SwpMoveOwnedWindow = SwpNosize | SwpNozorder | SwpNoactivate;
    internal const uint WmKeydown = 0x0100;
    internal const uint WmKeyup = 0x0101;
    internal const uint WmClose = 0x0010;
    internal const uint WmMousemove = 0x0200;
    internal const uint WmLbuttondown = 0x0201;
    internal const uint WmLbuttonup = 0x0202;
    internal const uint WmHotkey = 0x0312;
    internal const int VkTab = 0x09;
    internal const int VkReturn = 0x0D;
    internal const int VkEscape = 0x1B;
    internal const int VkLeft = 0x25;
    internal const int VkUp = 0x26;
    internal const int VkRight = 0x27;
    internal const int VkDown = 0x28;
    internal const int VkR = 0x52;
    internal const int VkShift = 0x10;
    internal const int VkLshift = 0xA0;

    internal static (string Root, string Directory) CreateEvidenceDirectory(string tag)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx")))
            directory = directory.Parent;
        string root = directory?.FullName ?? throw new DirectoryNotFoundException("未找到 SnapFusion.slnx 所在项目根。");
        string configured = Environment.GetEnvironmentVariable(EvidenceVariable) ?? string.Empty;
        string parent = configured.Length > 0 ? configured : Path.Combine(root, "artifacts", "handoff", "G02");
        string evidence = Path.Combine(parent, $"{DateTime.Now:yyyyMMdd-HHmmss}-{tag}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(evidence);
        return (root, evidence);
    }

    internal static async Task RunOnStaDispatcherAsync(Func<CancellationToken, Action<string>?, Task> body,
        CancellationToken ct, Action<string>? log, int timeoutSeconds = 30)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(-4);
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await body(ct, log); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
            SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion G02 STA test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct); }
        finally { Assert.True(thread.Join(TimeSpan.FromSeconds(3)), "G02 STA dispatcher did not terminate."); }
    }

    internal static Process StartFixture(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("G02 自有夹具进程未启动。");
    }

    internal static async Task<JsonElement> ReadFixtureJsonAsync(Process process, CancellationToken ct)
    {
        string? line = await process.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), ct);
        Assert.NotNull(line);
        using var document = JsonDocument.Parse(line!);
        return document.RootElement.Clone();
    }

    internal static async Task CloseFixtureAsync(Process process, nint closeWindow, CancellationToken ct)
    {
        if (closeWindow != 0 && IsWindow(closeWindow)) PostMessage(closeWindow, WmClose, 0, 0);
        try { await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct); }
        catch (TimeoutException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(ct); }
    }

    internal static void EmergencyCleanup(Process? process, nint closeWindow)
    {
        try
        {
            if (closeWindow != 0 && IsWindow(closeWindow)) PostMessage(closeWindow, WmClose, 0, 0);
            if (process is not null && !process.HasExited)
            {
                process.WaitForExit(3000);
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error) { Console.Error.WriteLine("G02 夹具清理异常：" + error.GetType().Name + ":" + error.Message); }
    }

    internal static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

    internal static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
    }

    internal static async Task Settle(CancellationToken ct)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(200, ct);
        Marshal.ThrowExceptionForHR(DwmFlush());
    }

    internal static async Task SettleNativeAsync(CancellationToken ct)
    {
        await Task.Delay(250, ct);
        Marshal.ThrowExceptionForHR(DwmFlush());
    }

    internal static async Task UntilAsync(Func<bool> ready, CancellationToken ct, int seconds = 5)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(seconds), $"等待条件超时（{seconds}s）。");
            await Task.Delay(10, ct);
        }
    }

    internal static void SendKey(nint hwnd, int key)
    {
        Assert.True(PostMessage(hwnd, WmKeydown, key, 1));
        Assert.True(PostMessage(hwnd, WmKeyup, key, unchecked((nint)0xC0000001)));
    }

    internal static void SendMouse(nint hwnd, uint message, int x, int y)
    {
        Assert.True(PostMessage(hwnd, message, message == WmLbuttondown ? 1 : 0, MakeLParam(x, y)));
    }

    internal static nint MakeLParam(int x, int y) => (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    internal static PixelPoint Cursor()
    {
        Assert.True(GetCursorPos(out var point));
        return new PixelPoint(point.X, point.Y);
    }

    internal static PixelRect WindowRect(nint window)
    {
        Assert.True(GetWindowRect(window, out var rectangle));
        return PixelRect.FromEdges(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
    }

    internal static void MoveOwnedWindowUnderCursor(nint parent, nint target, PixelPoint pointer)
    {
        var before = WindowRect(target);
        var parentBefore = WindowRect(parent);
        int dx = pointer.X - (before.X + before.Width / 2);
        int dy = pointer.Y - (before.Y + before.Height / 2);
        Assert.True(SetWindowPos(parent, 0, parentBefore.X + dx, parentBefore.Y + dy, 0, 0, SwpMoveOwnedWindow));
        var moved = WindowRect(target);
        Assert.True(Math.Abs(moved.X + moved.Width / 2 - pointer.X) <= 1);
        Assert.True(Math.Abs(moved.Y + moved.Height / 2 - pointer.Y) <= 1);
    }

    internal static void MoveWindow(nint window, PixelPoint position)
    {
        var current = WindowRect(window);
        Assert.True(SetWindowPos(window, 0, position.X, position.Y, 0, 0, SwpMoveOwnedWindow));
        var moved = WindowRect(window);
        Assert.True(Math.Abs(moved.X - position.X) <= 1 && Math.Abs(moved.Y - position.Y) <= 1);
        _ = current;
    }

    internal static void RaiseTopmost(nint window) =>
        Assert.True(SetWindowPos(window, new nint(-1), 0, 0, 0, 0, SwpNosize | SwpNomove | SwpNoactivate));

    internal static async Task<nint> EnsureOwnedTopWindowAsync(nint window, PixelPoint point, int processId, CancellationToken ct)
    {
        nint top = 0;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            RaiseTopmost(window);
            await Task.Delay(50, ct);
            top = WindowFromPoint(new NativePoint { X = point.X, Y = point.Y });
            GetWindowThreadProcessId(top, out uint owner);
            if (owner == (uint)processId) return top;
        }
        GetWindowThreadProcessId(top, out uint finalOwner);
        Assert.Fail($"自有夹具未能置于指针 ({point.X},{point.Y}) 顶层：topWindow={top} ownerPid={finalOwner} expectedPid={processId}");
        return top;
    }

    internal static void SetShiftState(bool pressed, out byte[] previous)
    {
        previous = new byte[256];
        Assert.True(GetKeyboardState(previous));
        var modified = (byte[])previous.Clone();
        if (pressed) { modified[VkShift] |= 0x80; modified[VkLshift] |= 0x80; }
        else { modified[VkShift] &= 0x7F; modified[VkLshift] &= 0x7F; }
        Assert.True(SetKeyboardState(modified));
    }

    internal static void RestoreKeyboardState(byte[] state)
    {
        Assert.True(SetKeyboardState(state));
        byte[] restored = new byte[256];
        Assert.True(GetKeyboardState(restored));
        Assert.Equal(state[VkShift], restored[VkShift]);
        Assert.Equal(state[VkLshift], restored[VkLshift]);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint { public int X, Y; }

    // Async tests resume on arbitrary pool threads; scope each synchronous native coordinate query.
    internal static bool GetCursorPos(out NativePoint point)
    {
        nint previous = SetThreadDpiAwarenessContext(-4);
        try { return NativeGetCursorPos(out point); }
        finally { SetThreadDpiAwarenessContext(previous); }
    }
    internal static nint WindowFromPoint(NativePoint point)
    {
        nint previous = SetThreadDpiAwarenessContext(-4);
        try { return NativeWindowFromPoint(point); }
        finally { SetThreadDpiAwarenessContext(previous); }
    }
    internal static bool GetWindowRect(nint hwnd, out NativeRect rectangle)
    {
        nint previous = SetThreadDpiAwarenessContext(-4);
        try { return NativeGetWindowRect(hwnd, out rectangle); }
        finally { SetThreadDpiAwarenessContext(previous); }
    }
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeGetCursorPos(out NativePoint point);
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")] private static extern nint NativeWindowFromPoint(NativePoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeGetWindowRect(nint hwnd, out NativeRect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    internal static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
}
