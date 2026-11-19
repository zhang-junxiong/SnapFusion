using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Diagnostics;

internal sealed record NativePixelReadback(PixelRect Bounds, uint[] ColorRefs,
    long StartedQpc, long BlitStartedQpc, long PixelsReadyQpc, long FinishedQpc);

/// <summary>
/// Diagnostic screen oracle: one native rectangular readback, then exact RGB reads
/// from that same top-down DIB. Independent of the production capture provider.
/// It does not capture a window's offscreen content or change the expected colors.
/// </summary>
internal static class NativeScreenPixelReader
{
    private const long MaximumBytes = 128L * 1024 * 1024;

    internal static PixelRect BoundingRectangle(PixelRect ownedBounds, IReadOnlyList<PixelPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (ownedBounds.IsEmpty || points.Count is < 1 or > 64) throw new ArgumentException("Invalid owned pixel sample bounds/count.");
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var point in points)
        {
            if (!ownedBounds.Contains(point)) throw new ArgumentOutOfRangeException(nameof(points), "Pixel sample is outside the owned scene.");
            left = Math.Min(left, point.X); top = Math.Min(top, point.Y);
            right = Math.Max(right, checked(point.X + 1)); bottom = Math.Max(bottom, checked(point.Y + 1));
        }
        var bounds = PixelRect.FromEdges(left, top, right, bottom);
        if ((long)bounds.Width * bounds.Height > MaximumBytes / 4)
            throw new ArgumentOutOfRangeException(nameof(points), "Diagnostic readback exceeds the pixel memory budget.");
        return bounds;
    }

    internal static int PixelOffset(PixelRect bounds, PixelPoint point)
    {
        if (!bounds.Contains(point)) throw new ArgumentOutOfRangeException(nameof(point));
        return checked(((point.Y - bounds.Y) * bounds.Width + point.X - bounds.X) * 4);
    }

    internal static uint BgrToColorRef(uint pixel) => ((pixel >> 16) & 0xff) | (pixel & 0xff00) | ((pixel & 0xff) << 16);

    internal static void ValidateScreenLayout(int mapMode, uint layout, int rasterCaps)
    {
        if (mapMode != 1 || layout != 0 || (rasterCaps & 1) == 0)
            throw new NotSupportedException("Diagnostic oracle requires an unmirrored MM_TEXT screen DC with BitBlt support.");
    }

    internal static NativePixelReadback Read(PixelRect ownedBounds, IReadOnlyList<PixelPoint> points, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp(), blitStarted = 0, pixelsReady = 0;
        token.ThrowIfCancellationRequested();
        var bounds = BoundingRectangle(ownedBounds, points);
        var colors = new uint[points.Count];
        nint priorDpi = 0, screen = 0, memory = 0, bitmap = 0, oldBitmap = 0;
        try
        {
            priorDpi = SetThreadDpiAwarenessContext(-4); // The supplied coordinates are physical pixels.
            if (priorDpi == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to use physical screen coordinates for the diagnostic oracle.");
            var desktop = new PixelRect(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
            if (desktop.IsEmpty || !desktop.Contains(bounds))
                throw new InvalidOperationException("Diagnostic sample layout is outside the current virtual desktop.");
            screen = GetDC(0); Require(screen, "Unable to read the screen DC.");
            ValidateScreenLayout(GetMapMode(screen), GetLayout(screen), GetDeviceCaps(screen, 38));
            memory = CreateCompatibleDC(screen); Require(memory, "Unable to create the diagnostic memory DC.");
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = bounds.Width, Height = -bounds.Height,
                    Planes = 1, BitCount = 32, SizeImage = checked((uint)(bounds.Width * bounds.Height * 4))
                }
            };
            bitmap = CreateDIBSection(screen, ref info, 0, out nint bits, 0, 0);
            Require(bitmap, "Unable to create the diagnostic DIB."); Require(bits, "Diagnostic DIB has no pixel memory.");
            oldBitmap = SelectObject(memory, bitmap); Require(oldBitmap, "Unable to select the diagnostic DIB.");
            token.ThrowIfCancellationRequested();
            blitStarted = Stopwatch.GetTimestamp();
            // Screen DC, no scaling, layered windows included, no RTL mirroring.
            if (!BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.X, bounds.Y, 0x00CC0020u | 0x40000000u | 0x80000000u))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Native diagnostic screen readback failed.");
            // CreateDIBSection requires synchronization before directly accessing its bits.
            if (!GdiFlush()) throw new InvalidOperationException("Native diagnostic pixel synchronization failed.");
            pixelsReady = Stopwatch.GetTimestamp();
            token.ThrowIfCancellationRequested();
            for (int index = 0; index < points.Count; index++)
                colors[index] = BgrToColorRef(unchecked((uint)Marshal.ReadInt32(bits, PixelOffset(bounds, points[index]))));
        }
        finally
        {
            if (oldBitmap != 0 && oldBitmap != -1) SelectObject(memory, oldBitmap);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            if (screen != 0) ReleaseDC(0, screen);
            if (priorDpi != 0) SetThreadDpiAwarenessContext(priorDpi);
        }
        return new(bounds, colors, started, blitStarted, pixelsReady, Stopwatch.GetTimestamp());
    }

    private static void Require(nint handle, string message)
    {
        if (handle == 0 || handle == -1) throw new Win32Exception(Marshal.GetLastWin32Error(), message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern int GetMapMode(nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetLayout(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
