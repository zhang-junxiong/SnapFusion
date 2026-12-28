using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SnapFusion.Core.Capture;

namespace SnapFusion.Capture.Windows;

/// <summary>Baseline desktop capture, not a protected-content bypass or HDR capture provider.</summary>
public sealed class GdiCaptureProvider : ICaptureProvider
{
    public const int DefaultMaximumFrameBytes = 128 * 1024 * 1024;
    private readonly int maximumFrameBytes;
    private readonly SemaphoreSlim captureGate = new(1, 1);

    public GdiCaptureProvider(int maximumFrameBytes = DefaultMaximumFrameBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFrameBytes);
        this.maximumFrameBytes = maximumFrameBytes;
    }

    public async Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Bounds.IsEmpty)
            throw new ArgumentException("截图区域不能为空。", nameof(request));
        var byteCount = checked((long)request.Bounds.Width * request.Bounds.Height * 4);
        if (byteCount > maximumFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(request), "截图超出内存限制，请缩小区域或减少显示器。");
        await captureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Capture(request, (int)byteCount, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            captureGate.Release();
        }
    }

    private static CaptureFrame Capture(CaptureRequest request, int byteCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var dpiContext = new DpiAwarenessScope();
        var bounds = request.Bounds;
        if (!new DisplayGeometryService().GetVirtualBounds().Contains(bounds))
            throw new ArgumentOutOfRangeException(nameof(request), "截图区域已超出当前桌面；显示器布局可能已改变。");
        nint screenDc = 0, memoryDc = 0, bitmap = 0, previousBitmap = 0;
        byte[]? buffer = null;
        try
        {
            screenDc = NativeMethods.GetDC(0);
            EnsureHandle(screenDc, "无法访问当前桌面。");
            memoryDc = NativeMethods.CreateCompatibleDC(screenDc);
            EnsureHandle(memoryDc, "无法分配截图设备上下文。");
            var info = new NativeMethods.BitmapInfo
            {
                Header = new NativeMethods.BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                    Width = bounds.Width,
                    Height = -bounds.Height, // Top-down DIB, matching WPF pixel row order.
                    Planes = 1,
                    BitCount = 32,
                    SizeImage = (uint)byteCount
                }
            };
            bitmap = NativeMethods.CreateDIBSection(screenDc, ref info, 0, out var pixels, 0, 0);
            EnsureHandle(bitmap, "无法分配截图位图。");
            EnsureHandle(pixels, "无法访问截图像素缓冲区。");
            previousBitmap = NativeMethods.SelectObject(memoryDc, bitmap);
            EnsureHandle(previousBitmap, "无法选择截图位图。");
            cancellationToken.ThrowIfCancellationRequested();
            if (!NativeMethods.BitBlt(memoryDc, 0, 0, bounds.Width, bounds.Height,
                    screenDc, bounds.X, bounds.Y, 0x00CC0020u | 0x40000000u)) // SRCCOPY | CAPTUREBLT
                throw new Win32Exception(Marshal.GetLastWin32Error(), "桌面截图失败；请检查桌面会话或受保护内容。");
            if (!NativeMethods.GdiFlush())
                throw new InvalidOperationException("截图像素同步失败，请重试。");
            cancellationToken.ThrowIfCancellationRequested();
            // Marshal.Copy fills every byte before anything can observe this buffer. Do not pay
            // for zero-initializing a full desktop first; unsuccessful ownership stays below.
            buffer = GC.AllocateUninitializedArray<byte>(byteCount);
            // Normalize while each stripe is still hot, avoiding a second full-frame
            // memory pass. The resulting array belongs exclusively to this capture.
            const int stripe = 256 * 1024;
            bool allBlack = true;
            for (int offset = 0; offset < byteCount;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int length = Math.Min(stripe, byteCount - offset);
                Marshal.Copy(pixels + offset, buffer, offset, length);
                allBlack &= NormalizeBgra32(buffer.AsSpan(offset, length), cancellationToken);
                offset += length;
            }
            var warnings = new List<CaptureWarning>
            {
                new(CaptureWarningCode.ColorFidelityLimited, "当前截图为 8 位 SDR；HDR 内容可能有色差。"),
                new(CaptureWarningCode.ProtectedContentMayBeMissing, "受保护或部分硬件加速内容可能不可捕获，请核对预览。")
            };
            if (allBlack)
                warnings.Add(new(CaptureWarningCode.AllBlackFrame, "截图全部为黑色：可能是黑色画面、受保护内容或桌面会话不可用，请核对。"));
            var frame = new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, checked(bounds.Width * 4), buffer, warnings);
            buffer = null; // Successful frame now owns the fully copied and normalized pixels.
            return frame;
        }
        finally
        {
            if (buffer is not null) CryptographicOperations.ZeroMemory(buffer);
            if (previousBitmap != 0 && previousBitmap != new nint(-1)) NativeMethods.SelectObject(memoryDc, previousBitmap);
            if (bitmap != 0) NativeMethods.DeleteObject(bitmap);
            if (memoryDc != 0) NativeMethods.DeleteDC(memoryDc);
            if (screenDc != 0) NativeMethods.ReleaseDC(0, screenDc);
        }
    }

    /// <summary>Preserves every RGB bit, makes GDI's reserved alpha opaque, and detects exact black.</summary>
    internal static bool NormalizeBgra32(Span<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((buffer.Length & 3) != 0) throw new ArgumentException("A BGRA buffer must contain complete pixels.", nameof(buffer));
        // Supported Windows architectures use little-endian BGRA words: alpha is the high byte.
        Span<uint> pixels = MemoryMarshal.Cast<byte, uint>(buffer);
        const uint opaqueAlpha = 0xFF000000, rgb = 0x00FFFFFF;
        const int pixelsPerCancellationCheck = 64 * 1024 / sizeof(uint);
        var alpha = new Vector<uint>(opaqueAlpha);
        var observed = Vector<uint>.Zero;
        int offset = 0, vectorEnd = Vector.IsHardwareAccelerated ? pixels.Length - pixels.Length % Vector<uint>.Count : 0;
        while (offset < vectorEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = Math.Min(vectorEnd, offset + pixelsPerCancellationCheck);
            for (; offset < end; offset += Vector<uint>.Count)
            {
                var original = new Vector<uint>(pixels.Slice(offset, Vector<uint>.Count));
                observed |= original;
                (original | alpha).CopyTo(pixels.Slice(offset, Vector<uint>.Count));
            }
        }
        uint remaining = 0;
        while (offset < pixels.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = Math.Min(pixels.Length, offset + pixelsPerCancellationCheck);
            for (; offset < end; offset++)
            {
                uint original = pixels[offset]; remaining |= original;
                pixels[offset] = original | opaqueAlpha;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Vector.EqualsAll(observed & new Vector<uint>(rgb), Vector<uint>.Zero) && (remaining & rgb) == 0;
    }

    private static void EnsureHandle(nint handle, string message)
    {
        if (handle == 0 || handle == new nint(-1))
            throw new Win32Exception(Marshal.GetLastWin32Error(), message);
    }
}
