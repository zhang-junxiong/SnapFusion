using System.IO;

namespace SnapFusion.Recording.Capture;

public enum DesktopPointerShapeType : uint { Monochrome = 1, Color = 2, MaskedColor = 4 }

/// <summary>Public DXGI pointer-plane formats, composited only when a separate plane is visible.</summary>
public static class DesktopPointerCompositor
{
    public const int MaximumShapeBytes = 1024 * 1024;

    public static void Validate(DesktopPointerShapeType type, int width, int height, int pitch, ReadOnlySpan<byte> shape)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 8192 || pitch < 1 || shape.Length > MaximumShapeBytes ||
            (long)pitch * height > shape.Length || type is not (DesktopPointerShapeType.Monochrome or DesktopPointerShapeType.Color or DesktopPointerShapeType.MaskedColor))
            throw new InvalidDataException("CURSOR_SHAPE_INVALID");
        if (type == DesktopPointerShapeType.Monochrome)
        {
            if ((height & 1) != 0 || pitch < (width + 7) / 8) throw new InvalidDataException("CURSOR_SHAPE_INVALID");
        }
        else if (pitch < width * 4) throw new InvalidDataException("CURSOR_SHAPE_INVALID");
        if (type == DesktopPointerShapeType.MaskedColor)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (shape[y * pitch + x * 4 + 3] is not (0 or 255)) throw new InvalidDataException("CURSOR_SHAPE_INVALID");
    }

    public static void Composite(Span<byte> image, int width, int height, int stride, DesktopPointerShapeType type,
        int shapeWidth, int shapeHeight, int shapePitch, ReadOnlySpan<byte> shape, int left, int top,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (width < 1 || height < 1 || (long)width * height > 16_777_216 || stride < (long)width * 4 ||
            (long)stride * height != image.Length) throw new ArgumentException("Invalid target image.", nameof(image));
        Validate(type, shapeWidth, shapeHeight, shapePitch, shape);
        int visibleHeight = type == DesktopPointerShapeType.Monochrome ? shapeHeight / 2 : shapeHeight;
        // DXGI's position is already the top-left corner: subtracting the hotspot would shift it twice.
        int x0 = (int)Math.Clamp(-(long)left, 0, shapeWidth), y0 = (int)Math.Clamp(-(long)top, 0, visibleHeight);
        int x1 = (int)Math.Clamp((long)width - left, 0, shapeWidth), y1 = (int)Math.Clamp((long)height - top, 0, visibleHeight);
        for (int y = y0; y < y1; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = x0; x < x1; x++)
            {
                int destination = (top + y) * stride + (left + x) * 4;
                if (type == DesktopPointerShapeType.Monochrome)
                {
                    int bit = 0x80 >> (x & 7), index = y * shapePitch + x / 8;
                    int andMask = (shape[index] & bit) == 0 ? 0 : 255;
                    int xorMask = (shape[index + visibleHeight * shapePitch] & bit) == 0 ? 0 : 255;
                    for (int channel = 0; channel < 3; channel++)
                        image[destination + channel] = (byte)((image[destination + channel] & andMask) ^ xorMask);
                }
                else
                {
                    int source = y * shapePitch + x * 4, alpha = shape[source + 3];
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int value = shape[source + channel], background = image[destination + channel];
                        image[destination + channel] = type == DesktopPointerShapeType.MaskedColor
                            ? (byte)(alpha == 255 ? value ^ background : value)
                            : (byte)((value * alpha + background * (255 - alpha) + 127) / 255);
                    }
                }
                image[destination + 3] = 255;
            }
        }
    }
}
