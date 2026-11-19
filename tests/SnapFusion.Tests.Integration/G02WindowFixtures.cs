using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G02 自有进程夹具：大量/深层子窗口成本，以及标准/无边框/工具窗的 DWM 可见框与阴影测量。
/// 只由测试启动，不进入产品入口；窗口全部由本夹具进程创建并自行销毁。
/// </summary>
internal static class G02WindowFixtures
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var arguments = Environment.GetCommandLineArgs();
        int? bulk = ParseValue(arguments, "--g02-bulk=");
        int? deep = ParseValue(arguments, "--g02-deep=");
        bool frames = arguments.Contains("--g02-frames");
        bool transparent = arguments.Contains("--g02-transparent");
        if (bulk is null && deep is null && !frames && !transparent) return;
        // The fixture reports Win32 and DWM rectangles in the same physical-pixel coordinate space.
        nint previousDpi = G02TestSupport.SetThreadDpiAwarenessContext(-4);
        if (previousDpi == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (transparent) RunTransparent(ParseValue(arguments, "--g02-alpha=") ?? 0, arguments.Contains("--g02-colorkey-only"));
            else if (frames) RunFrames();
            else if (bulk is { } count) RunBulk(count);
            else RunDeep(deep!.Value);
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name + ":" + error.HResult.ToString("X8") + ":" + error.Message);
            Environment.Exit(2);
        }
    }

    private static int? ParseValue(string[] arguments, string prefix)
    {
        foreach (string argument in arguments)
        {
            if (!argument.StartsWith(prefix, StringComparison.Ordinal)) continue;
            return int.TryParse(argument[prefix.Length..], out int value) ? value : throw new ArgumentException("Invalid fixture count: " + argument);
        }
        return null;
    }

    // ------------------------------------------------------------------
    // 框架 / 阴影模式
    // ------------------------------------------------------------------

    private static void RunFrames()
    {
        var context = WindowContext.Create();
        try
        {
            var virtualScreen = GetVirtualScreen();
            nint backdrop = context.Create("backdrop", WsPopup, 0,
                virtualScreen.Left, virtualScreen.Top, virtualScreen.Width, virtualScreen.Height, Rgb(32, 64, 96));
            context.MakeTopmost(backdrop);
            int left = virtualScreen.Left + 120, top = virtualScreen.Top + 100;
            nint standard = context.Create("standard", WsOverlappedWindow, 0, left, top, 420, 300, Rgb(240, 240, 240));
            nint borderless = context.Create("borderless", WsPopup, 0, left + 640, top, 400, 280, Rgb(250, 250, 250));
            nint tool = context.Create("tool", WsOverlappedWindow, WsExToolWindow, left, top + 520, 380, 260, Rgb(228, 228, 228));
            foreach (nint window in new[] { standard, borderless, tool }) context.MakeTopmost(window);
            context.SetTransitionsDisabled(standard, borderless, tool);
            Settle();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "frames",
                pid = Environment.ProcessId,
                backdrop = context.Describe(backdrop),
                standard = context.Describe(standard),
                borderless = context.Describe(borderless),
                tool = context.Describe(tool),
                backdropRgb = new[] { 32, 64, 96 },
                clientRgb = new
                {
                    standard = new[] { 240, 240, 240 },
                    borderless = new[] { 250, 250, 250 },
                    tool = new[] { 228, 228, 228 }
                }
            }));
            Console.Out.Flush();
            context.RunMessageLoop(backdrop);
        }
        finally { context.Dispose(); }
    }

    // ------------------------------------------------------------------
    // 透明顶层窗口实验：全局 alpha 与仅颜色键模式。
    // ------------------------------------------------------------------

    private static void RunTransparent(int alpha, bool colorKeyOnly)
    {
        var context = WindowContext.Create();
        try
        {
            var virtualScreen = GetVirtualScreen();
            int left = virtualScreen.Left + 60, top = virtualScreen.Top + 60;
            nint backdrop = context.Create("transparent-backdrop", WsPopup, 0, left, top, 640, 420, Rgb(242, 242, 242));
            nint back = context.Create("transparent-back", WsPopup, 0, left + 60, top + 80, 300, 220, Rgb(40, 120, 220));
            nint front = context.Create("transparent-front", WsPopup, WsExLayered, left + 140, top + 140, 300, 220,
                Rgb(220, 60, 40));
            if (!SetLayeredWindowAttributes(front, 0, checked((byte)alpha), colorKeyOnly ? 0x1u : 0x2u)) throw new Win32Exception();
            context.MakeTopmost(backdrop);
            context.MakeTopmost(back);
            context.MakeTopmost(front);
            Settle();
            var point = Center(front);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "transparent",
                pid = Environment.ProcessId,
                parent = context.Describe(front),
                back = context.Describe(back),
                front = context.Describe(front),
                point = new { x = point.X, y = point.Y },
                frontAlpha = alpha,
                colorKeyOnly,
                note = "front 为顶层 WS_EX_LAYERED，覆盖在 back 上方；透明模式由 frontAlpha / colorKeyOnly 指定，点位于重叠矩形内。"
            }));
            Console.Out.Flush();
            context.RunMessageLoop(front);
        }
        finally { context.Dispose(); }
    }

    // ------------------------------------------------------------------
    // 大量子窗口模式：分组容器 + 孙控件，全部可见，目标点只落在末端控件上。
    // ------------------------------------------------------------------

    private static void RunBulk(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        var context = WindowContext.Create();
        try
        {
            var virtualScreen = GetVirtualScreen();
            int parentWidth = Math.Min(900, virtualScreen.Width - 80);
            int parentHeight = Math.Min(700, virtualScreen.Height - 80);
            nint parent = context.Create("bulk-parent", WsPopup, 0,
                virtualScreen.Left + 40, virtualScreen.Top + 40, parentWidth, parentHeight, Rgb(244, 244, 244));
            context.MakeTopmost(parent);
            int groups = Math.Max(1, Math.Min(40, Math.Max(1, count / 10)));
            int perGroup = (count + groups - 1) / groups;
            int columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(groups * (double)parentWidth / parentHeight)));
            int rows = (groups + columns - 1) / columns;
            int cellWidth = Math.Max(40, (parentWidth - 20) / columns);
            int cellHeight = Math.Max(30, (parentHeight - 20) / rows);
            int groupWidth = Math.Max(20, cellWidth - 8), groupHeight = Math.Max(20, cellHeight - 8);
            int childColumns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(perGroup * (double)groupWidth / groupHeight)));
            int childRows = (perGroup + childColumns - 1) / childColumns;
            int childWidth = Math.Max(4, groupWidth / (childColumns + 1));
            int childHeight = Math.Max(4, groupHeight / (childRows + 1));
            nint target = 0, targetGroup = 0;
            int targetGroupIndex = groups / 2, targetChildIndex = perGroup / 2;
            for (int group = 0; group < groups; group++)
            {
                int column = group % columns, row = group / columns;
                nint container = context.Create("bulk-group", WsChild | WsVisible, 0,
                    column * cellWidth + 2, row * cellHeight + 2, groupWidth, groupHeight, Rgb(236, 236, 236), parent);
                for (int child = 0; child < perGroup; child++)
                {
                    int childColumn = child % childColumns, childRow = child / childColumns;
                    nint window = context.Create("bulk-child", WsChild | WsVisible, 0,
                        childColumn * childWidth + 1, childRow * childHeight + 1, childWidth, childHeight,
                        Rgb(220, 220, 220), container);
                    if (group == targetGroupIndex && child == targetChildIndex) { target = window; targetGroup = container; }
                }
            }
            if (target == 0) throw new InvalidOperationException("Bulk fixture target child was not created.");
            Settle();
            var point = Center(target);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "bulk",
                pid = Environment.ProcessId,
                requested = count,
                groups,
                perGroup,
                parent = context.Describe(parent),
                targetGroup = context.Describe(targetGroup),
                target = context.Describe(target),
                point = new { x = point.X, y = point.Y }
            }));
            Console.Out.Flush();
            context.RunMessageLoop(parent);
        }
        finally { context.Dispose(); }
    }

    // ------------------------------------------------------------------
    // 深链模式：每层都是上一层可见子窗口，目标点落在最深窗口内。
    // ------------------------------------------------------------------

    private static void RunDeep(int depth)
    {
        if (depth < 1) throw new ArgumentOutOfRangeException(nameof(depth));
        var context = WindowContext.Create();
        try
        {
            var virtualScreen = GetVirtualScreen();
            nint parent = context.Create("deep-parent", WsPopup, 0,
                virtualScreen.Left + 60, virtualScreen.Top + 60, 600, 500, Rgb(242, 242, 242));
            context.MakeTopmost(parent);
            nint current = parent;
            for (int level = 0; level < depth; level++)
            {
                try { current = context.Create("deep-child", WsChild | WsVisible, 0, 1, 1, 160, 120, Rgb(210, 210, 210), current); }
                catch (Win32Exception error)
                {
                    throw new InvalidOperationException($"Create deep child at level {level} failed: {error.NativeErrorCode}", error);
                }
            }
            Settle();
            var point = Center(current);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "deep",
                pid = Environment.ProcessId,
                depth,
                parent = context.Describe(parent),
                target = context.Describe(current),
                point = new { x = point.X, y = point.Y }
            }));
            Console.Out.Flush();
            context.RunMessageLoop(parent);
        }
        finally { context.Dispose(); }
    }

    // ------------------------------------------------------------------
    // 原生窗口上下文
    // ------------------------------------------------------------------

    private sealed class WindowContext : IDisposable
    {
        private readonly Dictionary<nint, uint> colors = [];
        private readonly List<nint> windows = [];
        private readonly WindowProcedure procedure;
        private readonly nint instance;
        private readonly string className;
        private readonly nint brush;

        private WindowContext()
        {
            procedure = WndProc;
            instance = GetModuleHandle(null);
            className = "SnapFusionG02Fixture" + Guid.NewGuid().ToString("N");
            brush = GetStockObject(18); // DC_BRUSH
            var windowClass = new WindowClass
            {
                Procedure = procedure, Instance = instance, Background = 6, Name = className
            };
            if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
        }

        internal static WindowContext Create() => new();

        internal nint Create(string title, uint style, uint extendedStyle, int x, int y, int width, int height,
            uint color, nint parent = 0)
        {
            nint window = CreateWindowEx(extendedStyle, className, title, style, x, y, width, height, parent, 0, instance, 0);
            if (window == 0) throw new Win32Exception();
            colors[window] = color;
            windows.Add(window);
            return window;
        }

        internal void MakeTopmost(nint window)
        {
            if (!SetWindowPos(window, new nint(-1), 0, 0, 0, 0, SwpNomove | SwpNosize | SwpNoactivate | SwpShowWindow))
                throw new Win32Exception();
        }

        internal void SetTransitionsDisabled(params nint[] handles)
        {
            foreach (nint handle in handles)
            {
                int disabled = 1;
                _ = DwmSetWindowAttribute(handle, 3, ref disabled, sizeof(int));
            }
        }

        internal object Describe(nint window)
        {
            if (!GetWindowRect(window, out var rectangle)) throw new Win32Exception();
            var dwm = new NativeRect();
            bool dwmAvailable = DwmGetWindowAttribute(window, 9, out dwm, (uint)Marshal.SizeOf<NativeRect>()) == 0;
            return new
            {
                handle = window.ToInt64(),
                windowRect = Rect(rectangle),
                dwmFrame = dwmAvailable ? Rect(dwm) : null,
                dwmAvailable,
                style = ((ulong)GetWindowLongPtr(window, -16)).ToString("X16"),
                extendedStyle = ((ulong)GetWindowLongPtr(window, -20)).ToString("X16")
            };
        }

        internal void RunMessageLoop(nint closeWindow)
        {
            if (SetTimer(closeWindow, 1, 30000, 0) == 0) throw new Win32Exception();
            while (true)
            {
                int result = GetMessage(out var message, 0, 0, 0);
                if (result == -1) throw new Win32Exception();
                if (result == 0) return;
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }

        public void Dispose()
        {
            foreach (nint window in windows.AsEnumerable().Reverse())
                if (IsWindow(window)) DestroyWindow(window);
            windows.Clear();
            colors.Clear();
            GC.KeepAlive(procedure);
        }

        private nint WndProc(nint window, uint message, nint wParam, nint lParam)
        {
            if (message == 0x0014 && GetClientRect(window, out var client))
            {
                SetDCBrushColor(wParam, colors.TryGetValue(window, out uint color) ? color : 0x00FFFFFFu);
                return FillRect(wParam, ref client, brush);
            }
            if (message == WmClose || message == 0x0113)
            {
                foreach (nint owned in windows.AsEnumerable().Reverse())
                    if (IsWindow(owned)) DestroyWindow(owned);
                windows.Clear();
                PostQuitMessage(0);
                return 0;
            }
            return DefWindowProc(window, message, wParam, lParam);
        }

        private static object Rect(NativeRect rectangle) => new
        {
            x = rectangle.Left,
            y = rectangle.Top,
            width = rectangle.Right - rectangle.Left,
            height = rectangle.Bottom - rectangle.Top,
            right = rectangle.Right,
            bottom = rectangle.Bottom
        };
    }

    private static uint Rgb(byte red, byte green, byte blue) => (uint)(red | (green << 8) | (blue << 16));

    private static NativePoint Center(nint window)
    {
        if (!GetWindowRect(window, out var rectangle)) throw new Win32Exception();
        return new NativePoint { X = (rectangle.Left + rectangle.Right) / 2, Y = (rectangle.Top + rectangle.Bottom) / 2 };
    }

    private static NativeRect GetVirtualScreen()
    {
        return new NativeRect
        {
            Left = GetSystemMetrics(76), Top = GetSystemMetrics(77),
            Right = GetSystemMetrics(76) + GetSystemMetrics(78),
            Bottom = GetSystemMetrics(77) + GetSystemMetrics(79)
        };
    }

    private static void Settle() { _ = DwmFlush(); Thread.Sleep(350); _ = DwmFlush(); }

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsPopup = 0x80000000;
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint WmClose = 0x0010;

    private delegate nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window; public uint Id; public nuint WParam; public nint LParam;
        public uint Time; public int X, Y; public uint Private;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "RegisterClassW", SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass value);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, ref NativeRect rectangle, nint brush);
    [DllImport("gdi32.dll")] private static extern uint SetDCBrushColor(nint dc, uint color);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int objectType);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint interval, nint callback);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)] private static extern int GetMessage(out Message message, nint window, uint minimum, uint maximum);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out NativeRect bounds, uint size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
