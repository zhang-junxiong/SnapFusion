using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class ImageImportTests
{
    [Fact]
    public async Task LoadPngPreservesPixelsAndReleasesSourceFileBeforeReturning()
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            BitmapSource original = CreateImage();
            byte[] expected = ReadPixels(original);
            string path = Path.Combine(directory, "source.png");
            File.WriteAllBytes(path, ImageTransfer.EncodePng(original));

            BitmapSource loaded = ImageTransfer.LoadFile(path);
            Assert.True(loaded.IsFrozen);
            Assert.Equal(original.PixelWidth, loaded.PixelWidth);
            Assert.Equal(original.PixelHeight, loaded.PixelHeight);
            Assert.Equal(expected, ReadPixels(loaded));
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Delete(path);
            Assert.False(File.Exists(path));
            Assert.Equal(expected, ReadPixels(loaded));
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidImageIsRejectedWithoutChangingSourceOrLeavingFiles(bool truncatedPng)
    {
        await OnSta(() => InTemporaryDirectory(directory =>
        {
            byte[] contents = truncatedPng ? ImageTransfer.EncodePng(CreateImage())[..24] : [23, 0, 99, 201, 5, 47, 11];
            string path = Path.Combine(directory, "invalid.png");
            File.WriteAllBytes(path, contents);

            Exception? error = Record.Exception(() => ImageTransfer.LoadFile(path));
            Assert.NotNull(error);
            Assert.Equal(contents, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(directory)));
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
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
        image.Freeze(); return image;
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
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-ImageImport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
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
        }) { IsBackground = true, Name = "SnapFusion image import test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }
}
