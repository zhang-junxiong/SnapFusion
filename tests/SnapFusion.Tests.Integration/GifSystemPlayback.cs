using System.Runtime.InteropServices;

namespace SnapFusion.Tests.Integration;

// Independent system playback decoder: GDI+ composes GIF frames, without our WIC composition helper.
internal sealed class GifSystemPlayback : IDisposable
{
    private nint token, image;
    private Guid time = new("6aedbd6d-3fb5-418a-83a6-7f45229dc872");
    internal GifSystemPlayback(string path, int width, int height, int frames)
    {
        var input = new StartupInput { Version = 1, SuppressExternalCodecs = 1 };
        Assert.Equal(0, GdiplusStartup(out token, ref input, 0));
        try
        {
            Assert.Equal(0, GdipLoadImageFromFile(path, out image));
            Assert.Equal(0, GdipGetImageWidth(image, out uint w)); Assert.Equal((uint)width, w);
            Assert.Equal(0, GdipGetImageHeight(image, out uint h)); Assert.Equal((uint)height, h);
            Assert.Equal(0, GdipImageGetFrameCount(image, ref time, out uint count)); Assert.Equal((uint)frames, count);
        }
        catch { Dispose(); throw; }
    }
    internal void AssertFrame(int frame, byte[] expected, int width, int height)
    {
        Assert.Equal(0, GdipImageSelectActiveFrame(image, ref time, (uint)frame));
        for (int row = 0; row <= 8; row++) for (int column = 0; column <= 8; column++)
        {
            int x = column * (width - 1) / 8, y = row * (height - 1) / 8, p = (y * width + x) * 4;
            uint argb = (uint)expected[p + 3] << 24 | (uint)expected[p + 2] << 16 | (uint)expected[p + 1] << 8 | expected[p];
            Assert.Equal(0, GdipBitmapGetPixel(image, x, y, out uint actual));
            Assert.True(argb == actual, $"Independent GIF playback differs at frame {frame}, pixel ({x},{y}): {actual:X8} != {argb:X8}.");
        }
    }
    public void Dispose()
    {
        if (image != 0) { GdipDisposeImage(image); image = 0; }
        if (token != 0) { GdiplusShutdown(token); token = 0; }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput { internal uint Version; internal nint Callback; internal int SuppressBackgroundThread, SuppressExternalCodecs; }
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdiplusStartup(out nint token, ref StartupInput input, nint output);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern void GdiplusShutdown(nint token);
    [DllImport("gdiplus.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GdipLoadImageFromFile(string path, out nint image);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipGetImageWidth(nint image, out uint width);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipGetImageHeight(nint image, out uint height);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipImageGetFrameCount(nint image, ref Guid dimension, out uint count);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipImageSelectActiveFrame(nint image, ref Guid dimension, uint frame);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipBitmapGetPixel(nint image, int x, int y, out uint argb);
    [DllImport("gdiplus.dll", ExactSpelling = true)] private static extern int GdipDisposeImage(nint image);
}
