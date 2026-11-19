namespace SnapFusion.Recording.Capture;

public static class FrameTransform
{
    public static byte[] CropResize(byte[] source, int sourceWidth, int sourceHeight,
        int left, int top, int cropWidth, int cropHeight, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (sourceWidth < 1 || sourceHeight < 1 || (long)sourceWidth * sourceHeight > 16_777_216 ||
            (long)sourceWidth * sourceHeight * 4 != source.Length || left < 0 || top < 0 || cropWidth < 1 || cropHeight < 1 ||
            (long)left + cropWidth > sourceWidth || (long)top + cropHeight > sourceHeight ||
            width < 2 || height < 2 || (long)width * height > 16_777_216)
            throw new ArgumentException("RECORDING_FRAME_BOUNDS");
        byte[] result = new byte[checked(width * height * 4)];
        if (width == cropWidth && height == cropHeight)
        {
            // Exact-size capture needs no interpolation; still return an independent opaque buffer.
            for (int y = 0; y < height; y++)
                source.AsSpan(((top + y) * sourceWidth + left) * 4, width * 4).CopyTo(result.AsSpan(y * width * 4));
            for (int i = 3; i < result.Length; i += 4) result[i] = 255;
            return result;
        }
        // Bilinear sampling preserves small UI text better than nearest-neighbor downscaling.
        for (int y = 0; y < height; y++)
        {
            double sy = Math.Clamp((y + .5) * cropHeight / height - .5, 0, cropHeight - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, cropHeight - 1); double fy = sy - y0;
            for (int x = 0; x < width; x++)
            {
                double sx = Math.Clamp((x + .5) * cropWidth / width - .5, 0, cropWidth - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, cropWidth - 1); double fx = sx - x0;
                int p00 = ((top + y0) * sourceWidth + left + x0) * 4;
                int p01 = ((top + y0) * sourceWidth + left + x1) * 4;
                int p10 = ((top + y1) * sourceWidth + left + x0) * 4;
                int p11 = ((top + y1) * sourceWidth + left + x1) * 4;
                int dest = (y * width + x) * 4;
                for (int c = 0; c < 3; c++) result[dest + c] = (byte)Math.Round(
                    (source[p00 + c] * (1 - fx) + source[p01 + c] * fx) * (1 - fy) +
                    (source[p10 + c] * (1 - fx) + source[p11 + c] * fx) * fy);
                result[dest + 3] = 255;
            }
        }
        return result;
    }
}
