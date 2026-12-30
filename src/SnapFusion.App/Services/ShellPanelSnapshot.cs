using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App.Services;

// Capture only geometry while the shell still owns its popup. No names, input synthesis or window dismissal.
internal sealed class ShellPanelSnapshot(nint handle, PixelRect envelope, PixelRect[] panels)
{
    private PixelRect[] controls = [];
    internal nint Handle => handle;
    internal PixelRect Envelope => envelope;

    internal static ShellPanelSnapshot? Observe(PixelRect desktop, IEnumerable<PixelRect> monitors)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return null;
        var name = new StringBuilder(96);
        if (GetClassName(hwnd,name,name.Capacity) == 0) return null;
        string kind = name.ToString();
        if (kind is not ("Windows.UI.Core.CoreWindow" or "Windows.UI.Composition.DesktopWindowContentBridge" or
            "XamlExplorerHostIslandWindow" or "ControlCenterWindow" or "TopLevelWindowForOverflowXamlIsland" or "#32768")) return null;
        try
        {
            GetWindowThreadProcessId(hwnd,out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return null;
            using var process=Process.GetProcessById(checked((int)pid));
            if (process.ProcessName is not ("StartMenuExperienceHost" or "ShellExperienceHost" or "SearchHost" or
                "SearchApp" or "ShellHost" or "explorer" or "TextInputHost")) return null;
            if (!GetWindowRect(hwnd,out var bounds) || hwnd != GetForegroundWindow() || !IsWindowVisible(hwnd)) return null;
            var box = PixelRect.FromEdges(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom).Intersect(desktop);
            if (box.Width < 8 || box.Height < 8) return null;
            // A transparent shell host may cover the monitor. Never claim its entire backdrop.
            bool coversDisplay = monitors.Any(m => box.Intersect(m) is var part &&
                (long)part.Width * part.Height >= (long)m.Width * m.Height * .90);
            return new(hwnd,box,coversDisplay ? [] : [box]);
        }
        catch (Exception e) when (e is Win32Exception or ArgumentException or InvalidOperationException or OverflowException)
        { return null; }
    }

    internal void SetElements(IReadOnlyList<PixelRect> elements)
    {
        var list = elements.Select(x=>x.Intersect(envelope))
            .Where(x=>x.Width >= 4 && x.Height >= 4 && x != envelope)
            .Distinct().OrderByDescending(x=>(long)x.Width*x.Height).Take(192).ToArray();
        if (panels.Length == 0)
        {
            panels = list.Where(x=>x.Width >= 110 && x.Height >= 68 &&
                (long)x.Width*x.Height < (long)envelope.Width*envelope.Height*.85)
                .Where(x=>!list.Any(y=>x!=y && y.Contains(x) && (long)y.Width*y.Height < (long)envelope.Width*envelope.Height*.85))
                .Take(16).ToArray();
        }
        controls = list;
    }

    internal IReadOnlyList<WindowCandidate> At(PixelPoint point, bool includeControls)
    {
        var panel = panels.Where(p=>p.Contains(point)).OrderBy(p=>(long)p.Width*p.Height).FirstOrDefault();
        if (panel.IsEmpty) return [];
        var hits = new List<WindowCandidate> { new(handle,panel,false) };
        if (includeControls) hits.AddRange(controls.Where(r=>r!=panel && r.Contains(point) && panel.Contains(r))
            .OrderBy(r=>(long)r.Width*r.Height).Take(12).Select(r=>new WindowCandidate(handle,r,true)));
        return hits;
    }

    internal bool Contains(PixelPoint point) => panels.Any(p=>p.Contains(point));

    internal void RaiseIfStillForeground(nint overlay)
    {
        if (overlay!=0 && GetForegroundWindow()==handle && IsWindowVisible(handle))
            _=SetForegroundWindow(overlay);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint process);
}
