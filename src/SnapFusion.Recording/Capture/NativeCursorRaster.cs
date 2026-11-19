using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SnapFusion.Recording.Capture;

/// <summary>Renders a borrowed cursor resource without CopyIcon, which removes ANI frames.</summary>
internal sealed class NativeCursorRaster : IDisposable
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly byte[] cleared = [];
    private nint dc, bitmap, previous, bits;
    internal nint Cursor { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal int HotX { get; }
    internal int HotY { get; }
    internal int FrameCount { get; }
    internal bool IsAnimated { get; }

    internal static (int Width, int Height, int HotX, int HotY, bool Animated) Describe(nint cursor)
    {
        IconInformation icon = default;
        try
        {
            Check(GetIconInfo(cursor, out icon));
            Check(GetObject(icon.Color != 0 ? icon.Color : icon.Mask, Marshal.SizeOf<BitmapDescription>(), out BitmapDescription shape) != 0);
            int height = icon.Color != 0 ? shape.Height : shape.Height / 2;
            if (shape.Width is < 1 or > 1024 || height is < 1 or > 1024 || icon.HotX >= shape.Width || icon.HotY >= height)
                throw new InvalidOperationException("CURSOR_SHAPE_INVALID");
            nint probe = CreateCompatibleDC(0); Check(probe != 0); nint selected = 0;
            try
            {
                selected = SelectObject(probe, icon.Color != 0 ? icon.Color : icon.Mask); Check(selected != 0 && selected != -1);
                bool animated = !DrawIconEx(probe, 0, 0, cursor, 1, 1, uint.MaxValue, 0, 3); Check(GdiFlush());
                return (shape.Width, height, checked((int)icon.HotX), checked((int)icon.HotY), animated);
            }
            finally { if (selected != 0 && selected != -1) SelectObject(probe, selected); DeleteDC(probe); }
        }
        finally { if (icon.Mask != 0) DeleteObject(icon.Mask); if (icon.Color != 0) DeleteObject(icon.Color); }
    }

    internal NativeCursorRaster(nint cursor)
    {
        Cursor = cursor; IconInformation icon = default;
        try
        {
            Check(GetIconInfo(cursor, out icon));
            nint image = icon.Color != 0 ? icon.Color : icon.Mask;
            Check(GetObject(image, Marshal.SizeOf<BitmapDescription>(), out BitmapDescription description) != 0);
            Width = description.Width; Height = icon.Color != 0 ? description.Height : description.Height / 2;
            if (Width is < 1 or > 1024 || Height is < 1 or > 1024 || icon.HotX >= Width || icon.HotY >= Height)
                throw new InvalidOperationException("CURSOR_SHAPE_INVALID");
            HotX = (int)icon.HotX; HotY = (int)icon.HotY; cleared = new byte[checked(Width * Height * 4)];
            dc = CreateCompatibleDC(0); Check(dc != 0);
            var info = new BitmapInformation { Size = 40, Width = Width, Height = -Height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out bits, 0, 0); Check(bitmap != 0 && bits != 0);
            previous = SelectObject(dc, bitmap); Check(previous != 0 && previous != -1);
            // For static resources the public API ignores this parameter. An ANI resource
            // rejects an index outside its sequence; do not infer static from duplicate frames.
            IsAnimated = !DrawIconEx(dc, 0, 0, Cursor, 0, 0, uint.MaxValue, 0, 3);
            if (!IsAnimated) FrameCount = 1;
            else
            {
                for (uint step = 0; step < 256; step++)
                {
                    if (!DrawIconEx(dc, 0, 0, Cursor, 0, 0, step, 0, 3)) break;
                    FrameCount++;
                }
                if (FrameCount is < 1 or >= 256) throw new InvalidOperationException("CURSOR_SHAPE_INVALID");
            }
            Check(GdiFlush()); Marshal.Copy(cleared, 0, bits, cleared.Length);
        }
        catch { Dispose(); throw; }
        finally { if (icon.Mask != 0) DeleteObject(icon.Mask); if (icon.Color != 0) DeleteObject(icon.Color); }
    }

    internal byte[] Render(ReadOnlySpan<byte> frame, int frameWidth, int frameHeight, int left, int top, uint step)
        => RenderCore(Cursor, frame, frameWidth, frameHeight, left, top, step, validateStep: true);

    internal byte[] RenderResource(nint resource, ReadOnlySpan<byte> frame, int frameWidth, int frameHeight, uint step)
        => RenderCore(resource, frame, frameWidth, frameHeight, 0, 0, step, validateStep: false);

    private byte[] RenderCore(nint resource, ReadOnlySpan<byte> frame, int frameWidth, int frameHeight, int left, int top, uint step, bool validateStep)
    {
        EnsureOwner(); ObjectDisposedException.ThrowIf(dc == 0, this);
        if (frameWidth < 1 || frameHeight < 1 || (long)frameWidth * frameHeight * 4 != frame.Length || validateStep && step >= FrameCount)
            throw new ArgumentException("CURSOR_RASTER_BOUNDS");
        byte[] patch = new byte[cleared.Length];
        int x0 = (int)Math.Clamp(-(long)left, 0, Width), y0 = (int)Math.Clamp(-(long)top, 0, Height);
        int x1 = (int)Math.Clamp((long)frameWidth - left, 0, Width), y1 = (int)Math.Clamp((long)frameHeight - top, 0, Height);
        if (x1 <= x0 || y1 <= y0) return patch;
        try
        {
            for (int y = y0; y < y1; y++)
                frame.Slice(((top + y) * frameWidth + left + x0) * 4, (x1 - x0) * 4)
                    .CopyTo(patch.AsSpan((y * Width + x0) * 4));
            Marshal.Copy(patch, 0, bits, patch.Length);
            Check(DrawIconEx(dc, 0, 0, resource, 0, 0, step, 0, 3)); Check(GdiFlush());
            Marshal.Copy(bits, patch, 0, patch.Length);
            for (int p = 3; p < patch.Length; p += 4) patch[p] = 255;
            return patch;
        }
        catch { CryptographicOperations.ZeroMemory(patch); throw; }
        finally { Marshal.Copy(cleared, 0, bits, cleared.Length); }
    }

    internal void Apply(Span<byte> frame, int frameWidth, int frameHeight, int left, int top, ReadOnlySpan<byte> patch)
    {
        EnsureOwner();
        if ((long)frameWidth * frameHeight * 4 != frame.Length || patch.Length != cleared.Length)
            throw new ArgumentException("CURSOR_RASTER_BOUNDS");
        int x0 = (int)Math.Clamp(-(long)left, 0, Width), y0 = (int)Math.Clamp(-(long)top, 0, Height);
        int x1 = (int)Math.Clamp((long)frameWidth - left, 0, Width), y1 = (int)Math.Clamp((long)frameHeight - top, 0, Height);
        if (x1 <= x0 || y1 <= y0) return;
        for (int y = y0; y < y1; y++)
            patch.Slice((y * Width + x0) * 4, (x1 - x0) * 4)
                .CopyTo(frame.Slice(((top + y) * frameWidth + left + x0) * 4));
    }

    public void Dispose()
    {
        EnsureOwner();
        if (bits != 0 && cleared is not null) { GdiFlush(); Marshal.Copy(cleared, 0, bits, cleared.Length); }
        if (dc != 0 && previous != 0 && previous != -1) SelectObject(dc, previous);
        if (bitmap != 0) DeleteObject(bitmap); if (dc != 0) DeleteDC(dc);
        dc = bitmap = previous = bits = 0;
    }

    private void EnsureOwner() { if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("CAPTURE_THREAD"); }
    private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    [StructLayout(LayoutKind.Sequential)] private struct IconInformation { public int IsIcon; public uint HotX, HotY; public nint Mask, Color; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapDescription { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public nint Bits; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInformation { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, ImageSize; public int XPels, YPels; public uint ColorsUsed, ColorsImportant, Color; }
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GetIconInfo(nint cursor, out IconInformation info);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool DrawIconEx(nint dc, int x, int y, nint cursor, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW", ExactSpelling = true, SetLastError = true)] private static extern int GetObject(nint image, int size, out BitmapDescription description);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInformation info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint SelectObject(nint dc, nint image);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteObject(nint image);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GdiFlush();
}
