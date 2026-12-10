using System.ComponentModel;
using System.Runtime.InteropServices;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Capture.Windows;

/// <summary>Reads public window geometry only; no title/content inspection or cross-process injection.</summary>
public sealed class Win32WindowLocator : IWindowLocator
{
    public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint physicalPixel, bool includeInvisibleBorders = false) =>
        FindCandidates(physicalPixel, includeInvisibleBorders, null, null);

    // Report windows above the selected root so the overlay can prioritize crossing an
    // overlapping window without another native enumeration on the input thread.
    public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint physicalPixel, bool includeInvisibleBorders,
        Func<nint, bool>? includeChildren, List<PixelRect>? aboveRoot)
    {
        using var dpiContext = new DpiAwarenessScope();
        WindowCandidate? topWindow = null;
        Exception? callbackError = null;
        bool TopCallback(nint window, nint data)
        {
            try
            {
                var candidate = GetCandidate(window, false, includeInvisibleBorders);
                if (candidate is null) return true;
                if (!candidate.Bounds.Contains(physicalPixel))
                {
                    aboveRoot?.Add(candidate.Bounds);
                    return true;
                }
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
        if (includeChildren is not null && !includeChildren(topWindow.Handle)) return [topWindow];

        var children = new List<WindowCandidate>();
        var visited = new HashSet<nint> { topWindow.Handle };
        var current = topWindow.Handle;
        var clipped = topWindow.Bounds;
        // Only one foreground child can be eligible at each level. Walk that
        // path once instead of enumerating and rechecking every descendant.
        for (var depth = 0; depth < 256; depth++)
        {
            if (!TryGetForegroundChild(current, physicalPixel, out var child, out var clientBounds) ||
                !visited.Add(child)) break;
            clipped = clipped.Intersect(clientBounds);
            if (!clipped.Contains(physicalPixel)) break;
            var candidate = GetCandidate(child, true, includeInvisibleBorders);
            // A child can be destroyed or reparented between the native calls.
            if (NativeMethods.GetParent(child) != current) break;
            if (candidate is not null)
            {
                var visible = candidate.Bounds.Intersect(clipped);
                if (visible.Contains(physicalPixel)) children.Add(candidate with { Bounds = visible });
            }
            current = child;
        }
        // Small controls first, then containing window. Tab can cycle stable candidates.
        return children.Where(x => x.Bounds != topWindow.Bounds).OrderBy(x => (long)x.Bounds.Width * x.Bounds.Height)
            .Append(topWindow).DistinctBy(x => x.Bounds).ToArray();
    }

    private static bool TryGetForegroundChild(nint parent, PixelPoint point, out nint child, out PixelRect clientBounds)
    {
        child = 0;
        clientBounds = default;
        if (!NativeMethods.IsWindowVisible(parent) || !NativeMethods.GetClientRect(parent, out var client)) return false;
        var clientPoint = new NativeMethods.Point { X = point.X, Y = point.Y };
        Marshal.SetLastPInvokeError(0);
        if (NativeMethods.MapWindowPoints(0, parent, ref clientPoint, 1) == 0 && Marshal.GetLastPInvokeError() != 0)
            return false;
        // Skip invisible children only; disabled controls can still cover another sibling.
        child = NativeMethods.ChildWindowFromPointEx(parent, clientPoint, 1);
        if (child == 0 || child == parent) return false;
        var upperLeft = new NativeMethods.Point { X = client.Left, Y = client.Top };
        var lowerRight = new NativeMethods.Point { X = client.Right, Y = client.Bottom };
        if (!NativeMethods.ClientToScreen(parent, ref upperLeft) || !NativeMethods.ClientToScreen(parent, ref lowerRight))
            return false;
        // Normalize mirrored/RTL coordinates before intersecting physical bounds.
        clientBounds = PixelRect.FromPoints(new PixelPoint(upperLeft.X, upperLeft.Y), new PixelPoint(lowerRight.X, lowerRight.Y));
        return true;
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
