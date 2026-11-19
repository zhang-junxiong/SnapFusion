using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Capture;

public enum CaptureWarningCode
{
    ColorFidelityLimited,
    ProtectedContentMayBeMissing,
    AllBlackFrame
}

public sealed record CaptureWarning(CaptureWarningCode Code, string Message);

public readonly record struct PixelColor(byte R, byte G, byte B, byte A)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>Top-down, non-premultiplied BGRA32. Owns its managed buffer; never retains a native handle.</summary>
public sealed class CaptureFrame
{
    public CaptureFrame(PixelPoint origin, int width, int height, int stride, byte[] bgra32,
        IReadOnlyList<CaptureWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(bgra32);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (stride < checked(width * 4) || (stride & 3) != 0)
            throw new ArgumentOutOfRangeException(nameof(stride));
        if (bgra32.Length != checked(stride * height))
            throw new ArgumentException("Buffer size must equal stride times height.", nameof(bgra32));
        Bounds = new PixelRect(origin.X, origin.Y, width, height);
        Stride = stride;
        Bgra32 = bgra32;
        Warnings = warnings?.ToArray() ?? [];
    }

    public PixelRect Bounds { get; }
    public PixelPoint Origin => Bounds.Origin;
    public int Width => Bounds.Width;
    public int Height => Bounds.Height;
    public int Stride { get; }
    public byte[] Bgra32 { get; }
    public IReadOnlyList<CaptureWarning> Warnings { get; }

    public PixelColor GetPixel(PixelPoint physicalPoint)
    {
        if (!Bounds.Contains(physicalPoint))
            throw new ArgumentOutOfRangeException(nameof(physicalPoint));
        var index = checked((physicalPoint.Y - Origin.Y) * Stride + (physicalPoint.X - Origin.X) * 4);
        return new PixelColor(Bgra32[index + 2], Bgra32[index + 1], Bgra32[index], Bgra32[index + 3]);
    }

    public CaptureFrame Crop(PixelRect bounds)
    {
        if (bounds.IsEmpty || !Bounds.Contains(bounds))
            throw new ArgumentOutOfRangeException(nameof(bounds), "Crop must be nonempty and inside the frame.");
        var stride = checked(bounds.Width * 4);
        var result = new byte[checked(stride * bounds.Height)];
        for (var y = 0; y < bounds.Height; y++)
            Buffer.BlockCopy(Bgra32, checked((bounds.Y - Origin.Y + y) * Stride + (bounds.X - Origin.X) * 4),
                result, y * stride, stride);
        return new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, stride, result, Warnings);
    }
}
