using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App.Services;

// A third-party UI Automation provider can block inside a cross-process COM
// call. Run on explicit selection or a shell popup, in a disposable helper with a wall-clock deadline.
internal static class FineElementPicker
{
    private static readonly CultureInfo Numbers = CultureInfo.InvariantCulture;
    internal const string Switch = "--pick-element-bounds";

    internal static Task<IReadOnlyList<PixelRect>> FindAsync(WindowCandidate window, PixelPoint point, CancellationToken token) =>
        Task.Run(() => FindCoreAsync(window, point, token), token);

    internal static Task<IReadOnlyList<PixelRect>> PanelAsync(ShellPanelSnapshot panel, CancellationToken token) =>
        Task.Run(() => FindCoreAsync(new WindowCandidate(panel.Handle,panel.Envelope,false),panel.Envelope.Origin,token,true),token);

    private static async Task<IReadOnlyList<PixelRect>> FindCoreAsync(WindowCandidate window, PixelPoint point, CancellationToken token, bool all = false)
    {
        token.ThrowIfCancellationRequested();
        GetWindowThreadProcessId(window.Handle, out uint owner);
        if (owner == 0 || owner == Environment.ProcessId) return [];
        var spec = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        foreach (string argument in new[] { Switch, ((long)window.Handle).ToString(Numbers), owner.ToString(Numbers),
            point.X.ToString(Numbers), point.Y.ToString(Numbers) }) spec.ArgumentList.Add(argument);
        if (all) spec.ArgumentList.Add("--panel");
        using var process = Process.Start(spec) ?? throw new InvalidOperationException("无法启动控件识别。");
        try
        {
            var lines = new List<PixelRect>();
            while (lines.Count < (all ? 192 : 12) && await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length != 4 || !int.TryParse(parts[0], Numbers, out int left) ||
                    !int.TryParse(parts[1], Numbers, out int top) || !int.TryParse(parts[2], Numbers, out int right) ||
                    !int.TryParse(parts[3], Numbers, out int bottom) || right <= left || bottom <= top) continue;
                var rect = PixelRect.FromEdges(left, top, right, bottom).Intersect(window.Bounds);
                if (!rect.IsEmpty && (all || rect.Contains(point))) lines.Add(rect);
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            GetWindowThreadProcessId(window.Handle, out uint currentOwner);
            return process.ExitCode == 0 && owner == currentOwner ? lines : [];
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
            }
        }
    }

    internal static int Run(string[] args)
    {
        bool all = args.Length == 6 && args[5] == "--panel";
        if ((!all && args.Length != 5) || !long.TryParse(args[1], Numbers, out long handle) || handle == 0 ||
            !uint.TryParse(args[2], Numbers, out uint owner) || owner == 0 ||
            !int.TryParse(args[3], Numbers, out int x) || !int.TryParse(args[4], Numbers, out int y)) return 2;
        // Main is STA; use an MTA worker for UIA, without starting WPF or showing
        // a helper window. If our parent goes away, terminate even a hung provider.
        var work = Task.Run(() =>
        {
            try
            {
                var hwnd = (nint)handle;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (owner != pid || owner == Environment.ProcessId) return 1;
                // FromPoint would hit our own topmost selection overlay. Walk only
                // the actual window under it; request geometry, never names/text.
                var root = AutomationElement.FromHandle(hwnd);
                var rootBounds = root.Current.BoundingRectangle;
                var point = new Point(x, y);
                if (rootBounds.IsEmpty || !all && !rootBounds.Contains(point)) return 0;
                var walker = TreeWalker.RawViewWalker;
                var search = new Stack<(AutomationElement Parent, Rect Clip, int Depth)>();
                search.Push((root, rootBounds, 0));
                var results = new HashSet<PixelRect>();
                int budget = 384;
                var elapsed = Stopwatch.StartNew();
                while (search.Count > 0 && budget > 0 && elapsed.ElapsedMilliseconds < 850)
                {
                    var (parent, clip, depth) = search.Pop();
                    if (depth == 18) continue;
                    for (var child = walker.GetFirstChild(parent); child is not null && budget-- > 0 && elapsed.ElapsedMilliseconds < 850;
                        child = walker.GetNextSibling(child))
                    {
                        var visible = child.Current.BoundingRectangle;
                        // Some browser hosts group accessible children using a
                        // virtual element with no bounds. Descend with parent's clip.
                        if (visible.IsEmpty || visible.Width == 0 || visible.Height == 0)
                        {
                            if (child.Current.IsOffscreen) continue;
                            search.Push((child, clip, depth + 1)); continue;
                        }
                        visible.Intersect(clip);
                        if (visible.IsEmpty || !all && !visible.Contains(point)) continue;
                        if (visible.Left < int.MinValue || visible.Top < int.MinValue ||
                            visible.Right > int.MaxValue || visible.Bottom > int.MaxValue) continue;
                        var rect = PixelRect.FromEdges((int)Math.Floor(visible.Left), (int)Math.Floor(visible.Top),
                            (int)Math.Ceiling(visible.Right), (int)Math.Ceiling(visible.Bottom));
                        if (!rect.IsEmpty && !child.Current.IsOffscreen)
                        {
                            results.Add(rect);
                            search.Push((child, visible, depth + 1));
                        }
                    }
                }
                foreach (var r in results.OrderBy(r => (all ? -1L : 1L) * r.Width * r.Height).Take(all ? 192 : 12))
                    Console.WriteLine(FormattableString.Invariant($"{r.X},{r.Y},{r.Right},{r.Bottom}"));
                return 0;
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OverflowException or ElementNotAvailableException or NotSupportedException)
            { return 1; }
        });
        return work.Wait(TimeSpan.FromMilliseconds(1600)) ? work.Result : 3;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
