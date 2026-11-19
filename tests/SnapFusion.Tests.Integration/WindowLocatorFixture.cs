using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

/// <summary>Separate owned process with real native child HWNDs; never runs in the normal test host.</summary>
internal static class WindowLocatorFixture
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (!Environment.GetCommandLineArgs().Contains("--owned-window-locator-fixture")) return;
        try { Run(); Environment.Exit(0); }
        catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ":" + error.HResult.ToString("X8")); Environment.Exit(2); }
    }

    private static void Run()
    {
        SetThreadDpiAwarenessContext(-4);
        bool overlap = Environment.GetCommandLineArgs().Contains("--overlap");
        bool rtl = Environment.GetCommandLineArgs().Contains("--rtl");
        bool paintFixture = Environment.GetCommandLineArgs().Contains("--paint-fixture");
        bool changedColor = false; var ownedWindows = new List<nint>();
        nint parent = 0;
        WindowProcedure callback = (window, message, wParam, lParam) =>
        {
            if (paintFixture && message == 0x0014 && GetClientRect(window, out var client))
            {
                SetDCBrushColor(wParam, changedColor ? 0x0000FF00u : 0x000000FFu);
                return FillRect(wParam, ref client, GetStockObject(18));
            }
            if (paintFixture && message == 0x8001 && window == parent)
            {
                changedColor = true;
                foreach (nint owned in ownedWindows) { InvalidateRect(owned, 0, true); UpdateWindow(owned); }
                return 1;
            }
            if (message == 0x0113 && window == parent) { DestroyWindow(window); return 0; }
            if (message == 0x0002 && window == parent) PostQuitMessage(0);
            return DefWindowProc(window, message, wParam, lParam);
        };
        string className = "SnapFusionOwnedLocator" + Guid.NewGuid().ToString("N");
        var windowClass = new WindowClass { Procedure = callback, Instance = GetModuleHandle(null), Background = 6, Name = className };
        if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
        parent = CreateWindowEx(0x08000008u | (rtl ? 0x00400000u : 0), className, "Owned locator fixture", 0x90000000, 100, 100, 400, 300, 0, 0, windowClass.Instance, 0);
        if (parent == 0) throw new Win32Exception();
        try
        {
            nint child = CreateWindowEx(0, className, "Owned child", 0x50000000, 250, 150, 200, 200, parent, 0, windowClass.Instance, 0);
            nint nested = CreateWindowEx(0, className, "Owned nested child", 0x50000000, 20, 20, 200, 200, child, 0, windowClass.Instance, 0);
            if (child == 0 || nested == 0) throw new Win32Exception();
            nint front = 0, frontNested = 0;
            if (overlap)
            {
                front = CreateWindowEx(0, className, "Owned foreground sibling", 0x50000000, 260, 160, 100, 100, parent, 0, windowClass.Instance, 0);
                frontNested = CreateWindowEx(0, className, "Owned foreground nested child", 0x50000000, 10, 10, 20, 20, front, 0, windowClass.Instance, 0);
                if (front == 0 || frontNested == 0 || !SetWindowPos(front, 0, 0, 0, 0, 0, 0x13)) throw new Win32Exception();
            }
            ownedWindows.AddRange(new[] { parent, child, nested, front, frontNested }.Where(handle => handle != 0));
            if (SetTimer(parent, 1, 20000, 0) == 0) throw new Win32Exception();
            Console.WriteLine(JsonSerializer.Serialize(new { parent = parent.ToInt64(), child = child.ToInt64(), nested = nested.ToInt64(), front = front.ToInt64(), frontNested = frontNested.ToInt64(), pid = Environment.ProcessId }));
            Console.Out.Flush();
            while (true)
            {
                int result = GetMessage(out var message, 0, 0, 0);
                if (result == -1) throw new Win32Exception();
                if (result == 0) break;
                TranslateMessage(ref message); DispatchMessage(ref message);
            }
        }
        finally { if (IsWindow(parent)) DestroyWindow(parent); GC.KeepAlive(callback); }
    }

    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)] private struct FixtureRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out FixtureRect rectangle);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rectangle, bool erase);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(nint window);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, ref FixtureRect rectangle, nint brush);
    [DllImport("gdi32.dll")] private static extern uint SetDCBrushColor(nint dc, uint color);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int objectType);

    private delegate nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style; public WindowProcedure Procedure; public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Message
    { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "RegisterClassW", SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass value);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint hwnd, nuint id, uint interval, nint callback);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)] private static extern int GetMessage(out Message message, nint hwnd, uint minimum, uint maximum);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref Message message);
}
