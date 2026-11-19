using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Unit;

public sealed class DesktopPointerCompositorTests
{
    [Fact]
    public void MonochromeAndXorSupportsTransparentBlackWhiteAndInvertWithPaddedPitch()
    {
        byte[] image = Background(4, 1);
        // One AND row followed by one XOR row; each row has one padding byte.
        Composite(image, 4, 1, DesktopPointerShapeType.Monochrome, 4, 2, 2, [0x90, 0xEE, 0x30, 0xDD]);
        Assert.Equal(new byte[] { 20, 40, 80, 255, 0, 0, 0, 255, 255, 255, 255, 255, 235, 215, 175, 255 }, image);
    }

    [Fact]
    public void MaskedColorUsesReplacementAndXorRatherThanAlphaBlend()
    {
        byte[] image = Background(2, 2);
        Composite(image, 2, 2, DesktopPointerShapeType.MaskedColor, 2, 2, 12,
            [1, 2, 3, 0, 255, 15, 0, 255, 90, 90, 90, 90,
             20, 40, 80, 255, 9, 8, 7, 0, 90, 90, 90, 90]);
        Assert.Equal(new byte[] { 1, 2, 3, 255, 235, 39, 80, 255, 0, 0, 0, 255, 9, 8, 7, 255 }, image);
    }

    [Fact]
    public void ColorUsesStraightAlphaAndPreservesAnOpaqueDesktop()
    {
        byte[] image = Background(3, 1);
        Composite(image, 3, 1, DesktopPointerShapeType.Color, 3, 1, 16,
            [200, 100, 50, 0, 200, 100, 50, 128, 11, 22, 33, 255, 90, 90, 90, 90]);
        Assert.Equal(new byte[] { 20, 40, 80, 255, 110, 70, 65, 255, 11, 22, 33, 255 }, image);
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(2, 1)]
    [InlineData(int.MinValue, int.MinValue)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void ColorClipsPhysicalTopLeftCoordinatesAndPreservesImagePadding(int left, int top)
    {
        const int width = 3, height = 2, stride = 16;
        byte[] image = Enumerable.Repeat((byte)70, stride * height).ToArray(), expected = image.ToArray();
        byte[] shape = [1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255,
                        10, 11, 12, 255, 13, 14, 15, 255, 16, 17, 18, 255];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                long sx = (long)x - left, sy = (long)y - top;
                if (sx >= 0 && sx < 3 && sy >= 0 && sy < 2)
                    shape.AsSpan(((int)sy * 3 + (int)sx) * 4, 4).CopyTo(expected.AsSpan(y * stride + x * 4, 4));
            }
        DesktopPointerCompositor.Composite(image, width, height, stride, DesktopPointerShapeType.Color,
            3, 2, 12, shape, left, top, TestContext.Current.CancellationToken);
        Assert.Equal(expected, image);
    }

    [Fact]
    public void InvalidMaskAndTruncatedShapeAreRejectedBeforeChangingPixels()
    {
        byte[] image = Background(2, 1), expected = image.ToArray();
        Assert.Throws<InvalidDataException>(() => Composite(image, 2, 1, DesktopPointerShapeType.MaskedColor,
            2, 1, 8, [1, 2, 3, 0, 5, 6, 7, 128]));
        Assert.Equal(expected, image);
        Assert.Throws<InvalidDataException>(() => Composite(image, 2, 1, DesktopPointerShapeType.Monochrome,
            8, 2, 2, [0]));
        Assert.Equal(expected, image);
    }

    [Fact]
    public void CancellationDoesNotDrawAFrame()
    {
        byte[] image = Background(1, 1), expected = image.ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DesktopPointerCompositor.Composite(image, 1, 1, 4,
            DesktopPointerShapeType.Color, 1, 1, 4, [1, 2, 3, 255], 0, 0, cancellation.Token));
        Assert.Equal(expected, image);
    }

    private static void Composite(byte[] image, int width, int height, DesktopPointerShapeType type,
        int shapeWidth, int shapeHeight, int pitch, byte[] shape) => DesktopPointerCompositor.Composite(image,
            width, height, width * 4, type, shapeWidth, shapeHeight, pitch, shape, 0, 0, TestContext.Current.CancellationToken);
    private static byte[] Background(int width, int height) => Enumerable.Range(0, width * height).SelectMany(_ => new byte[] { 20, 40, 80, 255 }).ToArray();
}
