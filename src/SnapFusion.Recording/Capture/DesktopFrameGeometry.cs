using System.Runtime.InteropServices;

namespace SnapFusion.Recording.Capture;

public enum DesktopRotation { Identity = 1, Rotate90 = 2, Rotate180 = 3, Rotate270 = 4 }
public readonly record struct DesktopSourceBounds(int Left, int Top, int Width, int Height);

public static class DesktopFrameGeometry
{
    public static DesktopSourceBounds SourceBounds(int desktopWidth, int desktopHeight, int left, int top,
        int width, int height, DesktopRotation rotation)
    {
        if (desktopWidth < 1 || desktopHeight < 1 || left < 0 || top < 0 || width < 1 || height < 1 ||
            (long)left + width > desktopWidth || (long)top + height > desktopHeight || (long)width * height > 16_777_216)
            throw new ArgumentException("Invalid physical desktop region.");
        return rotation switch
        {
            DesktopRotation.Identity => new(left, top, width, height),
            DesktopRotation.Rotate90 => new(top, desktopWidth - left - width, height, width),
            DesktopRotation.Rotate180 => new(desktopWidth - left - width, desktopHeight - top - height, width, height),
            DesktopRotation.Rotate270 => new(desktopHeight - top - height, left, height, width),
            _ => throw new ArgumentOutOfRangeException(nameof(rotation))
        };
    }

    public static void CopyRotated(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourcePitch,
        Span<byte> destination, int width, int height, DesktopRotation rotation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool swapped = rotation is DesktopRotation.Rotate90 or DesktopRotation.Rotate270;
        if (!Enum.IsDefined(rotation) || width < 1 || height < 1 || (long)width * height > 16_777_216 ||
            sourceWidth != (swapped ? height : width) || sourceHeight != (swapped ? width : height) ||
            sourcePitch < (long)sourceWidth * 4 || (sourcePitch & 3) != 0 ||
            (long)sourcePitch * sourceHeight > source.Length || destination.Length != (long)width * height * 4)
            throw new ArgumentException("Invalid rotated desktop frame.");
        var input = MemoryMarshal.Cast<byte, uint>(source);
        var output = MemoryMarshal.Cast<byte, uint>(destination);
        int pitch = sourcePitch / 4;
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rotation == DesktopRotation.Identity)
            {
                input.Slice(y * pitch, width).CopyTo(output.Slice(y * width, width));
                continue;
            }
            for (int x = 0; x < width; x++)
            {
                int index = rotation switch
                {
                    DesktopRotation.Rotate90 => (width - 1 - x) * pitch + y,
                    DesktopRotation.Rotate180 => (height - 1 - y) * pitch + width - 1 - x,
                    DesktopRotation.Rotate270 => x * pitch + height - 1 - y,
                    _ => throw new ArgumentOutOfRangeException(nameof(rotation))
                };
                output[y * width + x] = input[index];
            }
        }
    }
}
