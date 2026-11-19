using System.ComponentModel;
using System.Runtime.InteropServices;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Capture.Windows;

/// <summary>Reads public window geometry only; no title/content inspection or cross-process injection.</summary>
public sealed class Win32WindowLocator : IWindowLocator
{
    public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint physicalPixel, bool includeInvisibleBorders = false)
    {
        using var dpiContext = new DpiAwarenessScope();
        WindowCandidate? topWindow = null;
        Exception? callbackError = null;
        bool TopCallback(nint window, nint data)
        {
            try
            {
                var candidate = GetCandidate(window, false, includeInvisibleBorders);
                if (candidate is null || !candidate.Bounds.Contains(physicalPixel)) return true;
                topWindow = candidate;
                return false; // Enumerated in Z order: do not offer windows hidden behind this one.
            }
            catch (Exception error) { callbackError = error; return false; }
        }

        var enumerated = NativeMethods.EnumWindows(TopCallback, 0);
        if (callbackError is not null) throw new InvalidOperationException("读取窗口边界失败。", callbackError);
        if (!enumerated && topWindow is null)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法枚举桌面窗口。");
        if (topWindow is null) return [];

        var children = new List<WindowCandidate>();
        bool ChildCallback(nint window, nint data)
        {
            try
            {
                var candidate = GetCandidate(window, true, includeInvisibleBorders);
                if (candidate is not null)
                {
                    var visibleBounds = ClipToAncestors(candidate, topWindow, physicalPixel);
                    if (visibleBounds.Contains(physicalPixel))
                        children.Add(candidate with { Bounds = visibleBounds });
                }
                return true;
            }
            catch (Exception error) { callbackError = error; return false; }
        }
        NativeMethods.EnumChildWindows(topWindow.Handle, ChildCallback, 0);
        if (callbackError is not null) throw new InvalidOperationException("读取子窗口边界失败。", callbackError);
        // Small controls first, then containing window. Tab can cycle stable candidates.
        return children.OrderBy(x => (long)x.Bounds.Width * x.Bounds.Height)
            .Append(topWindow).DistinctBy(x => x.Bounds).ToArray();
    }

    private static PixelRect ClipToAncestors(WindowCandidate candidate, WindowCandidate topWindow, PixelPoint physicalPixel)
    {
        var visible = candidate.Bounds.Intersect(topWindow.Bounds);
        var visited = new HashSet<nint> { candidate.Handle };
        var current = candidate.Handle;
        // Enumeration races with reparenting and destruction. Omit an unstable chain rather than hang or guess.
        for (var depth = 0; depth < 256 && !visible.IsEmpty; depth++)
        {
            var parent = NativeMethods.GetParent(current);
            if (parent == 0 || !visited.Add(parent) || !NativeMethods.IsWindowVisible(parent) ||
                !NativeMethods.GetClientRect(parent, out var client)) return default;
            // Only offer the foreground sibling branch at this point. Disabled controls remain visible.
            var clientPoint = new NativeMethods.Point { X = physicalPixel.X, Y = physicalPixel.Y };
            Marshal.SetLastPInvokeError(0);
            if ((NativeMethods.MapWindowPoints(0, parent, ref clientPoint, 1) == 0 && Marshal.GetLastPInvokeError() != 0) ||
                NativeMethods.ChildWindowFromPointEx(parent, clientPoint, 1) != current) return default;
            var upperLeft = new NativeMethods.Point { X = client.Left, Y = client.Top };
            var lowerRight = new NativeMethods.Point { X = client.Right, Y = client.Bottom };
            if (!NativeMethods.ClientToScreen(parent, ref upperLeft) ||
                !NativeMethods.ClientToScreen(parent, ref lowerRight) ||
                NativeMethods.GetParent(current) != parent) return default;
            // Normalize for mirrored/RTL client coordinates before intersecting physical bounds.
            var parentClient = PixelRect.FromPoints(new PixelPoint(upperLeft.X, upperLeft.Y),
                new PixelPoint(lowerRight.X, lowerRight.Y));
            visible = visible.Intersect(parentClient);
            if (parent == topWindow.Handle) return visible;
            current = parent;
        }
        return default;
    }

    private static WindowCandidate? GetCandidate(nint window, bool child, bool includeInvisibleBorders)
    {
        if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)) return null;
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == (uint)Environment.ProcessId) return null;
        // A known fully transparent top-level window must not hide visible candidates below it.
        // Failure (including UpdateLayeredWindow) and color-key-only windows retain rectangle semantics.
        if (!child && NativeMethods.GetLayeredWindowAttributes(window, out _, out var alpha, out var flags) &&
            (flags & 0x2) != 0 && alpha == 0) return null;
        if (NativeMethods.GetWindowCloaked(window, 14, out var cloaked, sizeof(uint)) == 0 && cloaked != 0) return null;
        NativeMethods.Rect bounds;
        if (child || includeInvisibleBorders ||
            NativeMethods.GetWindowFrame(window, 9, out bounds, (uint)Marshal.SizeOf<NativeMethods.Rect>()) != 0)
        {
            if (!NativeMethods.GetWindowRect(window, out bounds)) return null; // Window may close during enumeration.
        }
        if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return null;
        return new WindowCandidate(window, bounds.ToPixelRect(), child);
    }
}
