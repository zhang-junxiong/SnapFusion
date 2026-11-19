using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SnapFusion.App.Services;

public readonly record struct Hotkey(uint Modifiers, uint VirtualKey);

/// <summary>Register the replacement before releasing the original binding.</summary>
public sealed class HotkeyService : IDisposable
{
    private readonly HwndSource source;
    private int currentId;
    private int nextId = 10;
    public Hotkey? Current { get; private set; }
    public event EventHandler? Pressed;

    public HotkeyService()
    {
        source = new HwndSource(new HwndSourceParameters("SnapFusion hotkeys") { ParentWindow = new nint(-3) });
        source.AddHook(Hook);
    }

    public bool TrySet(Hotkey? value)
    {
        if (Current == value) return true;
        if (value is { } hotkey)
        {
            // F12 is reserved for Windows debuggers even when modifiers are present.
            if (hotkey.VirtualKey is 0 or 0x7B or > 254 || (hotkey.Modifiers & ~15u) != 0) return false;
            int candidate = nextId++;
            if (!RegisterHotKey(source.Handle, candidate, hotkey.Modifiers | 0x4000, hotkey.VirtualKey)) return false;
            if (currentId != 0) UnregisterHotKey(source.Handle, currentId);
            currentId = candidate;
        }
        else
        {
            if (currentId != 0) UnregisterHotKey(source.Handle, currentId);
            currentId = 0;
        }
        Current = value;
        return true;
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam.ToInt32() == currentId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return 0;
    }

    public void Dispose()
    {
        if (currentId != 0) UnregisterHotKey(source.Handle, currentId);
        currentId = 0;
        Current = null;
        source.RemoveHook(Hook);
        source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
