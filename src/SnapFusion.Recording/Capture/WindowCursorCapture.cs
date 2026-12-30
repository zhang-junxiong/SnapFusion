using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

/// <summary>Preserves the first window image, then hands off to a verified native cursor stream.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public sealed class WindowCursorCapture : IRecordingCapture
{
    internal const long MaximumFirstAnimationObservationTicks = 250 * TimeSpan.TicksPerMillisecond;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly nint window;
    private WgcCapture? content;
    private readonly WgcCapture observer;
    private NativeCursorRaster? raster;
    private AnimatedCursorFrames? animation;
    private readonly List<Captured> cleanFrames = [], observedFrames = [];
    private readonly Dictionary<uint, Bounds?> support = [];
    private Captured? firstContent, pendingNative;
    private CursorSnapshot firstCursor;
    private Bounds firstBounds;
    private bool firstDelivered, promoted, disposed, observerDisabled;
    private int refreshes;
    private long refreshStarted, observerEpoch, unverifiedAnimationStarted, lastTimestamp, emittedContentTime;
    private long pointerGeometryEpoch;
    private long staticRefreshAt;
    private CursorSnapshot? previousPointer;
    private Bounds? previousGeometry;
    private nint promotedCursor;
    private (int Width, int Height, int HotX, int HotY, bool Animated) promotedShape;
    private (int Width, int Height, int HotX, int HotY, bool Animated) resourceShape;
    private long cursorGeneration, emittedGeneration, lastVerifiedObservation;
    private uint emittedPhase;
    private CursorSnapshot? emittedCursor;
    private Bounds? emittedBounds;
    internal long FirstAnimationObservationDelayTicks { get; private set; }
    internal bool HasHandedOff => promoted;
    internal int CursorRefreshCount => refreshes;
    internal bool UsesSoftwareCursorComposition => animation?.RequiresSoftwareComposition == true;
    internal long CursorResourcePixelBytes => animation?.PeakPixelBytes ?? 0;
    internal long BufferedPixelBytes => cleanFrames.Sum(x => (long)x.Pixels.Length) + observedFrames.Sum(x => (long)x.Pixels.Length) +
        (firstContent?.Pixels.Length ?? 0) + (pendingNative?.Pixels.Length ?? 0);
    public int Width { get; }
    public int Height { get; }

    public WindowCursorCapture(nint window)
    {
        this.window = window;
        try
        {
            // Snapshot an owned animation before WGC starts producing frames. Otherwise
            // validating every ANI step consumes the first observation budget and can
            // evict the very first cursor frame from the two-buffer observer.
            var initial = Observe();
            if (initial.Visible && initial.Owned)
            {
                PrepareRaster(initial.Cursor);
                if (animation is not null)
                    for (uint i = 0; i < animation.Count; i++) _ = Support(i);
            }
            content = new WgcCapture(window, captureCursor: false);
            Width = content.Width; Height = content.Height;
            previousGeometry = WindowBounds();
            previousPointer = Observe();
            pointerGeometryEpoch = NowTicks();
            observer = new WgcCapture(window, captureCursor: true);
        }
        catch
        {
            content?.Dispose(); animation?.Dispose(); raster?.Dispose();
            throw;
        }
    }

    private void PrepareRaster(nint cursor)
    {
        animation?.Dispose(); animation = null; raster?.Dispose(); support.Clear();
        raster = new NativeCursorRaster(cursor);
        resourceShape = (raster.Width, raster.Height, raster.HotX, raster.HotY, raster.IsAnimated);
        if (raster.IsAnimated) { animation = AnimatedCursorFrames.Create(cursor, raster); raster.Dispose(); }
        cursorGeneration++; lastVerifiedObservation = 0; unverifiedAnimationStarted = NowTicks();
        staticRefreshAt=0;
    }

    public Captured? TryRead()
    {
        EnsureOwner(); ObjectDisposedException.ThrowIf(disposed, this);
        try { return Read(); }
        catch (Exception error) when (error is not (OutOfMemoryException or DesktopCaptureException) &&
            error.Message is not ("CAPTURE_SIZE_CHANGED" or "CAPTURE_THREAD" or "TARGET_UNAVAILABLE" or "TARGET_CHANGED"))
        { throw new DesktopCaptureException("CURSOR_CAPTURE_LOST", error.HResult, error); }
    }

    private Captured? Read()
    {
        if (promoted)
        {
            CursorSnapshot live = Observe(); Bounds liveBounds = WindowBounds();
            if (!live.Visible || !live.Owned || !liveBounds.Contains(live.X, live.Y) || live.Cursor != promotedCursor ||
                NativeCursorRaster.Describe(live.Cursor) != promotedShape)
            {
                ResumeCleanCapture(); return Read();
            }
            Captured? next = pendingNative; pendingNative = null; next ??= observer.TryRead();
            CursorSnapshot after;
            try { after = Observe(); }
            catch { if (next is not null) CryptographicOperations.ZeroMemory(next.Pixels); throw; }
            if (!after.Visible || !after.Owned || !liveBounds.Contains(after.X, after.Y) || after.Cursor != promotedCursor)
            {
                if (next is not null) CryptographicOperations.ZeroMemory(next.Pixels);
                ResumeCleanCapture(); return Read();
            }
            return next is null ? null : Timestamp(next, first: false);
        }
        Bounds bounds = WindowBounds(); CursorSnapshot current = Observe();
        if (previousPointer != current || previousGeometry != bounds)
        {
            pointerGeometryEpoch = NowTicks(); previousPointer = current; previousGeometry = bounds;
        }
        Captured? clean = content!.TryRead();
        if (clean is not null)
        {
            if (!firstDelivered && firstContent is null)
            {
                firstContent = new Captured(Width, Height, clean.Timestamp, clean.Pixels.ToArray());
                firstCursor = current; firstBounds = bounds;
            }
            Add(cleanFrames, clean);
        }
        if (cleanFrames.Count == 0) return null;
        CursorSnapshot snapshot = firstContent is null ? current : firstCursor;
        Bounds geometry = firstContent is null ? bounds : firstBounds;
        bool draw = snapshot.Visible && snapshot.Owned && geometry.Contains(snapshot.X, snapshot.Y);
        bool observationUpdated = (draw || observerDisabled) && ReadObserver();
        Captured source = firstContent ?? cleanFrames[^1];
        if (draw && (raster?.Cursor != snapshot.Cursor || NativeCursorRaster.Describe(snapshot.Cursor) != resourceShape))
        {
            PrepareRaster(snapshot.Cursor);
        }

        // Rechecking two unchanged full-resolution frames cannot supply new evidence.
        // A fresh WGC frame, pointer change or geometry change still takes the full path.
        if (animation is null && firstDelivered && clean is null && !observationUpdated &&
            emittedContentTime == source.Timestamp && emittedCursor == snapshot && emittedBounds == geometry &&
            emittedGeneration == cursorGeneration)
        {
            if (draw && lastVerifiedObservation == 0) RequestCursorRefresh();
            return null;
        }

        Captured? verified = FindVerified(draw, snapshot, geometry, current, bounds, out uint step, out Captured? paired);
        bool software = animation?.RequiresSoftwareComposition == true;
        if (verified is not null && firstDelivered && !software)
        {
            Promote(verified, snapshot.Cursor); Captured result = pendingNative!; pendingNative = null;
            return Timestamp(result, first: false);
        }
        if (draw && animation is not null && verified is null)
        {
            if (unverifiedAnimationStarted == 0 && (clean is not null || observationUpdated || emittedCursor != snapshot || emittedBounds != geometry))
                unverifiedAnimationStarted = NowTicks();
            long started = firstContent?.Timestamp ?? unverifiedAnimationStarted;
            long limit = firstContent is not null ? MaximumFirstAnimationObservationTicks : 2 * TimeSpan.TicksPerSecond;
            if (started != 0 && NowTicks() - started > limit)
                throw new DesktopCaptureException("CURSOR_CAPTURE_LOST");
            if (lastVerifiedObservation == 0) RequestCursorRefresh(); return null;
        }
        if (verified is not null)
        {
            unverifiedAnimationStarted = 0; lastVerifiedObservation = verified.Timestamp;
            if (software && firstContent is null) source = paired!;
        }
        if (current != Observe() || bounds != WindowBounds()) return null;
        if (firstDelivered && emittedContentTime == source.Timestamp && emittedCursor == snapshot && emittedBounds == geometry &&
            emittedGeneration == cursorGeneration && emittedPhase == step)
        { if (draw && lastVerifiedObservation == 0) RequestCursorRefresh(); return null; }

        byte[] pixels = source.Pixels.ToArray();
        try
        {
            if (draw)
            {
                NativeCursorRaster renderer = Renderer(step);
                int left = checked(snapshot.X - geometry.Left - renderer.HotX), top = checked(snapshot.Y - geometry.Top - renderer.HotY);
                byte[] patch = renderer.Render(source.Pixels, Width, Height, left, top, 0);
                try
                {
                    if (animation is null && lastVerifiedObservation==0)
                    {
                        // A matching background cannot prove a cursor is present. Keep the native
                        // stream enabled so it can observe the first contrasting background.
                        // Deliver this software-composed frame immediately in either case.
                        staticRefreshAt = PatchMatches(source.Pixels,patch,left,top,renderer)
                            ? 0 : NowTicks()+50*TimeSpan.TicksPerMillisecond;
                    }
                    renderer.Apply(pixels, Width, Height, left, top, patch);
                }
                finally { CryptographicOperations.ZeroMemory(patch); }
            }
            if (current != Observe() || bounds != WindowBounds()) { CryptographicOperations.ZeroMemory(pixels); return null; }
            bool first = !firstDelivered;
            long timestamp = first ? source.Timestamp : verified?.Timestamp ?? NowTicks();
            emittedContentTime = source.Timestamp; emittedCursor = snapshot; emittedBounds = geometry;
            emittedGeneration = cursorGeneration; emittedPhase = step;
            if (verified is not null) lastVerifiedObservation = verified.Timestamp;
            firstDelivered = true; ClearFirst();
            if (verified is not null && !software) Promote(verified, snapshot.Cursor); else if (draw && lastVerifiedObservation == 0) RequestCursorRefresh();
            return Timestamp(new Captured(Width, Height, timestamp, pixels), first);
        }
        catch { CryptographicOperations.ZeroMemory(pixels); throw; }
    }

    private Captured? FindVerified(bool draw, CursorSnapshot snapshot, Bounds geometry, CursorSnapshot current, Bounds currentBounds,
        out uint step, out Captured? paired)
    {
        step = 0; paired = null;
        if (observerDisabled || !draw) return null;
        for (int oi = observedFrames.Count - 1; oi >= 0; oi--)
        {
            Captured observed = observedFrames[oi];
            long minimum = firstContent?.Timestamp ?? (UsesSoftwareCursorComposition ? lastVerifiedObservation + 1 : lastTimestamp);
            if (observed.Timestamp < minimum || animation is not null && observed.Timestamp < pointerGeometryEpoch) continue;
            if (firstContent is not null && animation is not null && observed.Timestamp - firstContent.Timestamp > MaximumFirstAnimationObservationTicks) continue;
            var matches = new Dictionary<uint, Captured>();
            for (int ci = cleanFrames.Count - 1; ci >= 0; ci--)
            {
                Captured clean = cleanFrames[ci];
                if (firstDelivered && UsesSoftwareCursorComposition && clean.Timestamp < emittedContentTime) continue;
                Bounds? differences = DifferenceBounds(clean.Pixels, observed.Pixels);
                // A pointer identical to its background cannot prove native capture readiness.
                if (differences is not Bounds diff) continue;
                for (uint candidate = 0; candidate < (animation?.Count ?? 1); candidate++)
                {
                    uint canonical = animation?[candidate].CanonicalStep ?? 0;
                    if (canonical != candidate) continue;
                    NativeCursorRaster renderer = Renderer(candidate);
                    if (diff.Width > renderer.Width || diff.Height > renderer.Height) continue;
                    int initialX = checked(snapshot.X - geometry.Left - renderer.HotX), initialY = checked(snapshot.Y - geometry.Top - renderer.HotY);
                    int currentX = checked(current.X - currentBounds.Left - renderer.HotX), currentY = checked(current.Y - currentBounds.Top - renderer.HotY);
                    var origins = new HashSet<(int X, int Y)> { (initialX, initialY), (currentX, currentY) };
                    if (Support(candidate) is Bounds shape)
                    {
                        origins.Add((diff.Left - shape.Left, diff.Top - shape.Top));
                        origins.Add((diff.Right - shape.Right, diff.Top - shape.Top));
                        origins.Add((diff.Left - shape.Left, diff.Bottom - shape.Bottom));
                        origins.Add((diff.Right - shape.Right, diff.Bottom - shape.Bottom));
                    }
                    foreach (var origin in origins)
                    {
                        if (diff.Left < origin.X || diff.Top < origin.Y || diff.Right > (long)origin.X + renderer.Width || diff.Bottom > (long)origin.Y + renderer.Height) continue;
                        byte[] patch = renderer.Render(clean.Pixels, Width, Height, origin.X, origin.Y, 0);
                        try
                        {
                            if (!PatchMatches(observed.Pixels, patch, origin.X, origin.Y, renderer)) continue;
                            matches.TryAdd(canonical, clean); break;
                        }
                        finally { CryptographicOperations.ZeroMemory(patch); }
                    }
                }
            }
            // Equivalent image/hotspot steps were merged during resource validation. A
            // remaining ambiguity has no reliable phase; wait within the existing deadline.
            if (matches.Count != 1 || current != Observe() || currentBounds != WindowBounds()) continue;
            var selected = matches.Single(); step = selected.Key; paired = selected.Value;
            if (firstContent is not null && animation is not null) FirstAnimationObservationDelayTicks = observed.Timestamp - firstContent.Timestamp;
            return observed;
        }
        return null;
    }

    private NativeCursorRaster Renderer(uint step) => animation?[step].Raster ?? raster!;

    private Bounds? Support(uint step)
    {
        if (support.TryGetValue(step, out Bounds? cached)) return cached;
        NativeCursorRaster renderer = Renderer(step);
        byte[] black = new byte[renderer.Width * renderer.Height * 4], white = new byte[black.Length]; Array.Fill(white, (byte)255);
        for (int p = 3; p < black.Length; p += 4) black[p] = 255;
        byte[]? onBlack = null, onWhite = null;
        try
        {
            onBlack = renderer.Render(black, renderer.Width, renderer.Height, 0, 0, 0);
            onWhite = renderer.Render(white, renderer.Width, renderer.Height, 0, 0, 0);
            int left = renderer.Width, top = renderer.Height, right = 0, bottom = 0;
            for (int y = 0; y < renderer.Height; y++) for (int x = 0; x < renderer.Width; x++)
            {
                int p = (y * renderer.Width + x) * 4;
                if (onBlack[p] == 0 && onBlack[p + 1] == 0 && onBlack[p + 2] == 0 &&
                    onWhite[p] == 255 && onWhite[p + 1] == 255 && onWhite[p + 2] == 255) continue;
                left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
            }
            Bounds? result = right > left && bottom > top ? new Bounds(left, top, right, bottom) : null;
            support[step] = result; return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(black); CryptographicOperations.ZeroMemory(white);
            if (onBlack is not null) CryptographicOperations.ZeroMemory(onBlack); if (onWhite is not null) CryptographicOperations.ZeroMemory(onWhite);
        }
    }

    private Bounds? DifferenceBounds(byte[] clean, byte[] observed)
    {
        if (clean.Length != observed.Length) throw new InvalidOperationException("TARGET_CHANGED");
        if (clean.AsSpan().SequenceEqual(observed)) return null;
        int left = Width, top = Height, right = 0, bottom = 0;
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
        {
            int p = (y * Width + x) * 4;
            if (Math.Abs(clean[p] - observed[p]) <= 1 && Math.Abs(clean[p + 1] - observed[p + 1]) <= 1 && Math.Abs(clean[p + 2] - observed[p + 2]) <= 1) continue;
            left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
        }
        return right > left && bottom > top ? new Bounds(left, top, right, bottom) : null;
    }

    private bool PatchMatches(byte[] observed, byte[] patch, int left, int top, NativeCursorRaster renderer)
    {
        int x0 = (int)Math.Clamp(-(long)left, 0, renderer.Width), y0 = (int)Math.Clamp(-(long)top, 0, renderer.Height);
        int x1 = (int)Math.Clamp((long)Width - left, 0, renderer.Width), y1 = (int)Math.Clamp((long)Height - top, 0, renderer.Height);
        if (x1 <= x0 || y1 <= y0) return false;
        for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
        {
            int a = (y * renderer.Width + x) * 4, b = ((top + y) * Width + left + x) * 4;
            for (int c = 0; c < 3; c++) if (Math.Abs(patch[a + c] - observed[b + c]) > 1) return false;
        }
        return true;
    }

    private bool ReadObserver()
    {
        Captured? frame = observer.TryRead();
        if (observerDisabled)
        {
            if (frame is not null) CryptographicOperations.ZeroMemory(frame.Pixels);
            if (frame is not null && frame.Timestamp >= refreshStarted || NowTicks() - refreshStarted >= 20 * TimeSpan.TicksPerMillisecond)
            {
                // Older queued ON/OFF frames are not evidence that this configuration is ready.
                // Only a subsequent, actually matching cursor image can permit handoff.
                observerEpoch = NowTicks(); observer.SetCursorCapture(true); observerDisabled = false;
            }
            return frame is not null;
        }
        if (frame is not null)
        {
            if (frame.Timestamp < observerEpoch) CryptographicOperations.ZeroMemory(frame.Pixels);
            else Add(observedFrames, frame);
        }
        return frame is not null;
    }

    private void RequestCursorRefresh()
    {
        // Request a cursor configuration update, never a global input/window update.
        if (observerDisabled || refreshes >= 2 || cleanFrames.Count == 0) return;
        if (animation is null)
        {
            // The two WGC streams are asynchronous. A new clean frame can arrive just
            // before its cursor-bearing peer. Toggling immediately would drop that peer.
            // WGC can also go quiet after the toggle on a static desktop. Permit the
            // second bounded refresh even when the observer queue then remains empty.
            if (staticRefreshAt==0 || NowTicks()<staticRefreshAt)return;
            staticRefreshAt=NowTicks()+150*TimeSpan.TicksPerMillisecond;
        }
        else if (observedFrames.Count == 0 || observedFrames[^1].Timestamp > cleanFrames[^1].Timestamp ||
            observedFrames[^1].Timestamp < unverifiedAnimationStarted - 50 * TimeSpan.TicksPerMillisecond) return;
        observer.SetCursorCapture(false); observerDisabled = true; refreshStarted = NowTicks(); refreshes++;
        Clear(observedFrames);
    }

    private void Add(List<Captured> frames, Captured value)
    {
        frames.Add(value);
        int limit = Math.Clamp((128 * 1024 * 1024) / checked(value.Pixels.Length * 2), 1, 3);
        if (raster?.IsAnimated != true) limit = 1;
        while (frames.Count > limit) { CryptographicOperations.ZeroMemory(frames[0].Pixels); frames.RemoveAt(0); }
    }

    private void Promote(Captured verified, nint cursor)
    {
        promotedCursor = cursor; promotedShape = NativeCursorRaster.Describe(cursor);
        observedFrames.Remove(verified); pendingNative = verified; promoted = true; content?.Dispose(); content = null;
        animation?.Dispose(); animation = null; raster?.Dispose(); raster = null; support.Clear(); Clear(cleanFrames); Clear(observedFrames); ClearFirst();
    }

    private void ResumeCleanCapture()
    {
        // A window's native cursor stream may retain the pointer while another window
        // owns it. Read a cursor-free stream until ownership and pixels are verified again.
        content = new WgcCapture(window, captureCursor: false); promoted = false;
        if (pendingNative is not null) CryptographicOperations.ZeroMemory(pendingNative.Pixels);
        pendingNative = null; observerEpoch = NowTicks(); refreshes = 0;
        promotedCursor = 0; lastVerifiedObservation = 0; unverifiedAnimationStarted = 0; staticRefreshAt=0;
        previousPointer = null; previousGeometry = null; pointerGeometryEpoch = 0;
        emittedContentTime = 0; emittedCursor = null; emittedBounds = null;
    }

    private Captured Timestamp(Captured frame, bool first)
    {
        long time = first ? frame.Timestamp : Math.Max(frame.Timestamp, lastTimestamp + 1); lastTimestamp = time;
        return time == frame.Timestamp ? frame : new Captured(frame.Width, frame.Height, time, frame.Pixels);
    }

    private CursorSnapshot Observe()
    {
        var state = new CursorInformation { Size = Marshal.SizeOf<CursorInformation>() };
        if (!GetCursorInfo(ref state)) throw new DesktopCaptureException("CURSOR_CAPTURE_LOST", Marshal.GetLastWin32Error());
        nint hit = WindowFromPoint(state.Point);
        return new(state.Flags == 1 && state.Cursor != 0, state.Cursor, state.Point.X, state.Point.Y, hit == window || IsChild(window, hit));
    }

    private Bounds WindowBounds()
    {
        if (DwmGetWindowAttribute(window, 9, out Bounds visible, Marshal.SizeOf<Bounds>()) >= 0 && visible.Width == Width && visible.Height == Height) return visible;
        if (!GetWindowRect(window, out Bounds outer)) throw new InvalidOperationException("TARGET_UNAVAILABLE");
        if (outer.Width != Width || outer.Height != Height) throw new InvalidOperationException("TARGET_CHANGED"); return outer;
    }

    private void ClearFirst() { if (firstContent is not null) CryptographicOperations.ZeroMemory(firstContent.Pixels); firstContent = null; }
    private static void Clear(List<Captured> frames) { foreach (Captured frame in frames) CryptographicOperations.ZeroMemory(frame.Pixels); frames.Clear(); }
    private static long NowTicks() => (long)((decimal)Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
    public void Dispose()
    {
        EnsureOwner(); if (disposed) return; disposed = true;
        content?.Dispose(); content = null; observer.Dispose(); animation?.Dispose(); animation = null; raster?.Dispose(); raster = null;
        Clear(cleanFrames); Clear(observedFrames); ClearFirst(); support.Clear();
        if (pendingNative is not null) CryptographicOperations.ZeroMemory(pendingNative.Pixels); pendingNative = null;
    }
    private void EnsureOwner() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD"); }
    private readonly record struct CursorSnapshot(bool Visible, nint Cursor, int X, int Y, bool Owned);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => checked(Right - Left); internal int Height => checked(Bottom - Top);
        internal bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorInformation { public int Size; public uint Flags; public nint Cursor; public Point Point; }
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GetCursorInfo(ref CursorInformation info);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("dwmapi.dll", ExactSpelling = true)] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out Bounds value, int size);
}
