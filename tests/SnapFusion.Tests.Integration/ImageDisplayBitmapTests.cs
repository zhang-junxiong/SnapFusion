using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class ImageDisplayBitmapTests
{
    [Theory]
    [InlineData(255, false)]
    [InlineData(255, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(127, true)]
    [InlineData(254, false)]
    public Task DisplaySnapshotPreservesEveryColorAndAlphaByte(int alpha, bool padded) => OnSta(() =>
    {
        // The final pixel also exercises a partial vector at the end of the final row.
        const int width = 37, height = 3;
        int stride = width * 4 + (padded ? 12 : 0);
        byte[] buffer = new byte[stride * height], expected = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int pixel = y * width + x, source = y * stride + x * 4, destination = pixel * 4;
            byte[] color = [(byte)(pixel * 17 + 11), (byte)(pixel * 31 + 29), (byte)(pixel * 7 + 93), 255];
            color.CopyTo(buffer, source); color.CopyTo(expected, destination);
        }
        if (alpha != 255)
        {
            int pixel = alpha switch { 0 => 0, 1 => width, 127 => width + width / 2, _ => width * height - 1 };
            buffer[(pixel / width) * stride + (pixel % width) * 4 + 3] = expected[pixel * 4 + 3] = (byte)alpha;
        }
        // Padding remains zero, including bytes in the alpha position of a nonexistent
        // pixel. It must neither prevent the opaque path nor enter the display image.
        byte[] unchanged = buffer.ToArray();
        var frame = new CaptureFrame(new PixelPoint(-11, 23), width, height, stride, buffer);
        BitmapSource display = ImageTransfer.ToDisplayBitmap(frame), output = ImageTransfer.ToBitmap(frame);
        Assert.Equal(alpha == 255 ? PixelFormats.Bgr32 : PixelFormats.Bgra32, display.Format);
        Assert.Equal(PixelFormats.Bgra32, output.Format);
        Assert.True(display.IsFrozen); Assert.Equal(width, display.PixelWidth); Assert.Equal(height, display.PixelHeight);
        Assert.Equal(96d, display.DpiX); Assert.Equal(96d, display.DpiY);
        Assert.Equal(unchanged, frame.Bgra32);
        Assert.Equal(expected, ReadBgra(display)); Assert.Equal(expected, ReadBgra(output));

        // BitmapSource owns the frozen snapshot; later reuse of the caller's managed
        // capture array cannot change either the display or the ordinary output path.
        Array.Clear(buffer);
        Assert.Equal(expected, ReadBgra(display)); Assert.Equal(expected, ReadBgra(output));
    });

    private static byte[] ReadBgra(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] result = new byte[source.PixelWidth * source.PixelHeight * 4];
        converted.CopyPixels(result, source.PixelWidth * 4, 0);
        return result;
    }

    private static async Task OnSta(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception error) { completed.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "SnapFusion display bitmap test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }
}
