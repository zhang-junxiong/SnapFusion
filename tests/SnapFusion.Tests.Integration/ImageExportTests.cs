using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class ImageExportTests
{
    [Fact]
    public async Task EncodePngPreservesEverySyntheticPixel()
    {
        await OnSta(() =>
        {
            BitmapSource source = CreateImage();
            byte[] before = ReadPixels(source);
            using var stream = new MemoryStream(ImageTransfer.EncodePng(source), writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.IsType<PngBitmapDecoder>(decoder);
            BitmapFrame decoded = Assert.Single(decoder.Frames);
            Assert.Equal(source.PixelWidth, decoded.PixelWidth);
            Assert.Equal(source.PixelHeight, decoded.PixelHeight);
            Assert.Equal(before, ReadPixels(decoded));
            Assert.Equal(before, ReadPixels(source));
        });
    }

    [Theory]
    [InlineData(".png", false)]
    [InlineData(".jpg", true)]
    [InlineData(".jpeg", true)]
    public async Task SaveProducesRequestedDecodableFormatWithoutTemporaryFiles(string extension, bool jpeg)
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            BitmapSource source = CreateImage();
            byte[] before = ReadPixels(source);
            string destination = Path.Combine(directory, "capture" + extension);
            ImageTransfer.Save(source, destination);
            using var stream = File.OpenRead(destination);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (jpeg) Assert.IsType<JpegBitmapDecoder>(decoder);
            else Assert.IsType<PngBitmapDecoder>(decoder);
            BitmapFrame decoded = Assert.Single(decoder.Frames);
            Assert.Equal(source.PixelWidth, decoded.PixelWidth);
            Assert.Equal(source.PixelHeight, decoded.PixelHeight);
            if (!jpeg) Assert.Equal(before, ReadPixels(decoded));
            Assert.Equal(before, ReadPixels(source));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }));
    }

    [Fact]
    public async Task SavePngPreservesEveryAlphaByteAndTransparentRgb()
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            byte[] pixels = new byte[4 * 2 * 4];
            byte[] alphas = [0, 1, 127, 128, 254, 255, 0, 64];
            for (int pixel = 0; pixel < 8; pixel++)
            {
                pixels[pixel * 4] = (byte)(pixel * 29 + 3);
                pixels[pixel * 4 + 1] = (byte)(255 - pixel * 17);
                pixels[pixel * 4 + 2] = (byte)(pixel * 11 + 7);
                pixels[pixel * 4 + 3] = alphas[pixel];
            }
            var source = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
            source.Freeze();
            string destination = Path.Combine(directory, "transparent.png");
            ImageTransfer.Save(source, destination);
            using var stream = File.OpenRead(destination);
            var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(pixels, ReadPixels(decoded));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }));
    }

    [Fact]
    public async Task InvalidDestinationPreservesSourceAndRemovesPartiallyWrittenExport()
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            BitmapSource source = CreateImage();
            byte[] before = ReadPixels(source);
            string destination = Path.Combine(directory, "occupied.png");
            Directory.CreateDirectory(destination);
            Exception? error = Record.Exception(() => ImageTransfer.Save(source, destination, TestContext.Current.CancellationToken));
            Assert.True(error is IOException or UnauthorizedAccessException, "Saving over a directory must fail.");
            Assert.True(Directory.Exists(destination));
            Assert.Equal(before, ReadPixels(source));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }));
    }

    [Fact]
    public async Task LockedDestinationRetainsExistingBytesAndCleansTemporaryExport()
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            BitmapSource source = CreateImage();
            byte[] before = ReadPixels(source);
            byte[] originalFile = [17, 23, 41, 59, 83];
            string destination = Path.Combine(directory, "existing.png");
            File.WriteAllBytes(destination, originalFile);
            using (File.Open(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Exception? error = Record.Exception(() => ImageTransfer.Save(source, destination, TestContext.Current.CancellationToken));
                Assert.True(error is IOException or UnauthorizedAccessException, "An exclusively locked destination must not be replaced.");
            }
            Assert.Equal(originalFile, File.ReadAllBytes(destination));
            Assert.Equal(before, ReadPixels(source));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }));
    }

    private static BitmapSource CreateImage()
    {
        byte[] pixels = new byte[4 * 3 * 4];
        for (int pixel = 0; pixel < 12; pixel++)
        {
            pixels[pixel * 4] = (byte)(pixel * 17);
            pixels[pixel * 4 + 1] = (byte)(239 - pixel * 13);
            pixels[pixel * 4 + 2] = (byte)(31 + pixel * 19);
            pixels[pixel * 4 + 3] = 255;
        }
        var image = BitmapSource.Create(4, 3, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
        image.Freeze();
        return image;
    }

    private static byte[] ReadPixels(BitmapSource image)
    {
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        bgra.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-ImageExport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            // Only this test's freshly created directory and its own files are removed.
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
            foreach (string child in Directory.EnumerateDirectories(directory)) Directory.Delete(child);
            Directory.Delete(directory);
        }
    }

    private static async Task OnSta(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception error) { completed.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "SnapFusion image export test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }
}
