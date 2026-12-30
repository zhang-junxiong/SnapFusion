using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SnapFusion.App.Services;

/// <summary>A UI-thread-owned native tray icon with an independent hidden top-level window.</summary>
public sealed class TrayService : IDisposable
{
    private const uint IconId = 1;
    private const int CallbackMessage = 0x8001;
    private const int ContextMenuMessage = 0x007B;
    private const int LeftDoubleClickMessage = 0x0203;
    private const int RightButtonUpMessage = 0x0205;
    private const int KeySelectNotification = 0x0401;
    private readonly HwndSource source;
    private readonly int taskbarCreatedMessage;
    private readonly Action show;
    private readonly List<MenuAction> menuActions;
    private Native.NotifyIconData icon;
    private bool version4;
    private bool menuOpen;
    private bool disposed;
    private readonly nint ownedIcon;

    public bool IsRegistered { get; private set; }
    public nint WindowHandle => disposed ? 0 : source.Handle;

    public TrayService(Action capture, Action show, Action exit)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(exit);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("TrayService requires an STA UI thread.");

        this.show = show;
        menuActions = [new(UiText.T("截图"), capture), new(UiText.T("打开工作台"), show), new(UiText.T("退出"), exit)];
        taskbarCreatedMessage = (int)Native.RegisterWindowMessage("TaskbarCreated");
        if (taskbarCreatedMessage == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());

        // HWND_MESSAGE windows cannot receive TaskbarCreated broadcasts. This top-level
        // tool window remains hidden because its style deliberately omits WS_VISIBLE.
        source = new HwndSource(new HwndSourceParameters("SnapFusion tray")
        {
            ParentWindow = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x00000080, // WS_EX_TOOLWINDOW
            Width = 1,
            Height = 1
        });
        source.AddHook(Hook);
        ownedIcon = Native.LoadImage(0, System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SnapFusion.ico"),
            1, 32, 32, 0x0010); // IMAGE_ICON, LR_LOADFROMFILE; owned and released on Dispose.
        icon = new Native.NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<Native.NotifyIconData>(),
            Window = source.Handle,
            Id = IconId,
            Flags = 0x87, // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
            Callback = CallbackMessage,
            Icon = ownedIcon != 0 ? ownedIcon : Native.LoadIcon(0, new nint(32512)),
            Tip = "SnapFusion — 双击打开工作台",
            Info = string.Empty,
            InfoTitle = string.Empty
        };
        AddIcon();
    }

    /// <summary>Adds an action before Exit. Call only on the service's owning UI thread.</summary>
    public void AddMenuAction(string label, Action action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        source.Dispatcher.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(action);
        menuActions.Insert(menuActions.Count - 1, new MenuAction(label, action));
    }

    private void AddIcon()
    {
        IsRegistered = Native.ShellNotifyIcon(0, ref icon); // NIM_ADD
        version4 = false;
        if (IsRegistered)
        {
            icon.Version = 4;
            version4 = Native.ShellNotifyIcon(4, ref icon); // NIM_SETVERSION after every add
        }
        // Explorer can be absent temporarily. Keep the listener alive and retry when
        // the shell broadcasts TaskbarCreated; capture and the workbench stay usable.
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (disposed) return 0;
        if (message == taskbarCreatedMessage)
        {
            AddIcon();
            handled = true;
        }
        else if (message == CallbackMessage)
        {
            int notification = (int)(lParam.ToInt64() & 0xFFFF);
            uint id = version4 ? (uint)((lParam.ToInt64() >> 16) & 0xFFFF) : (uint)wParam.ToInt64();
            if (id != IconId) return 0;
            handled = true;
            if (notification is LeftDoubleClickMessage or KeySelectNotification)
                source.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) show(); }));
            else if (notification == ContextMenuMessage || (!version4 && notification == RightButtonUpMessage))
                ShowMenu();
        }
        else if (message == ContextMenuMessage)
        {
            handled = true;
            ShowMenu();
        }
        return 0;
    }

    private void ShowMenu()
    {
        if (menuOpen || disposed) return;
        menuOpen = true;
        nint menu = Native.CreatePopupMenu();
        if (menu == 0) { menuOpen = false; return; }
        var actions = menuActions.ToArray();
        uint selected = 0;
        try
        {
            for (int index = 0; index < actions.Length; index++)
            {
                if (index == actions.Length - 1 && !Native.AppendMenu(menu, 0x0800, 0, null)) return;
                if (!Native.AppendMenu(menu, 0, (nuint)(index + 1), actions[index].Label.Replace("&", "&&"))) return;
            }
            var identifier = new Native.NotifyIconIdentifier
            {
                Size = (uint)Marshal.SizeOf<Native.NotifyIconIdentifier>(),
                Window = source.Handle,
                Id = IconId
            };
            Native.Point anchor;
            if (Native.ShellNotifyIconGetRect(ref identifier, out var bounds) == 0)
                anchor = new Native.Point { X = bounds.Right, Y = bounds.Bottom };
            else if (!Native.GetCursorPos(out anchor)) return;

            // The foreground owner and a trailing WM_NULL are required for reliable
            // dismissal of notification-area menus; menu selection is returned directly.
            Native.SetForegroundWindow(source.Handle);
            selected = Native.TrackPopupMenuEx(menu, 0x01AA, anchor.X, anchor.Y, source.Handle, 0);
            Native.PostMessage(source.Handle, 0, 0, 0);
            if (selected == 0) Native.ShellNotifyIcon(3, ref icon); // NIM_SETFOCUS on cancellation
        }
        finally
        {
            Native.DestroyMenu(menu);
            menuOpen = false;
        }
        if (selected > 0 && selected <= actions.Length && !disposed)
            source.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) actions[selected - 1].Action(); }));
    }

    public void Dispose()
    {
        if (disposed) return;
        source.Dispatcher.VerifyAccess();
        disposed = true;
        Native.ShellNotifyIcon(2, ref icon); // NIM_DELETE only our (HWND, ID)
        IsRegistered = false;
        source.RemoveHook(Hook);
        source.Dispose();
        if (ownedIcon != 0) Native.DestroyIcon(ownedIcon);
    }

    private sealed record MenuAction(string Label, Action Action);

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NotifyIconData
        {
            internal uint Size;
            internal nint Window;
            internal uint Id;
            internal uint Flags;
            internal uint Callback;
            internal nint Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
            internal uint State;
            internal uint StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
            internal uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string InfoTitle;
            internal uint InfoFlags;
            internal Guid Guid;
            internal nint BalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NotifyIconIdentifier
        {
            internal uint Size;
            internal nint Window;
            internal uint Id;
            internal Guid Guid;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Point { internal int X; internal int Y; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { internal int Left; internal int Top; internal int Right; internal int Bottom; }

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconGetRect")]
        internal static extern int ShellNotifyIconGetRect(ref NotifyIconIdentifier identifier, out Rect bounds);
        [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint RegisterWindowMessage(string message);
        [DllImport("user32.dll", EntryPoint = "LoadIconW", SetLastError = true)]
        internal static extern nint LoadIcon(nint instance, nint name);
        [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(nint icon);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern nint CreatePopupMenu();
        [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
        [DllImport("user32.dll")]
        internal static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyMenu(nint menu);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetCursorPos(out Point point);
    }
}
