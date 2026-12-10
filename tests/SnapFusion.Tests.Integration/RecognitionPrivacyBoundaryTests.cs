using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecognitionReceivesExactlyTheCroppedMaskedPixels(bool qr) => OnSta(async () =>
    {
        const int width = 124, height = 80;
        var source = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            bool inCrop = x >= 38 && x < 86 && y >= 16 && y < 48;
            bool inMask = x >= 46 && x < 62 && y >= 24 && y < 40;
            // The black/white checkerboard and bright green crop exterior are independent canaries.
            byte v = (byte)((x + y) % 2 == 0 ? 0 : 255);
            source[i] = inMask ? v : inCrop ? (byte)188 : (byte)0;
            source[i + 1] = inMask ? v : inCrop ? (byte)129 : (byte)255;
            source[i + 2] = inMask ? v : inCrop ? (byte)45 : (byte)0;
            source[i + 3] = 255;
        }
        var frame = new CaptureFrame(new PixelPoint(0, 0), width, height, width * 4, source);
        var selection = new PixelRect(20, 8, 88, 60);
        var session = new CaptureSession(frame, selection);
        session.Document.Add(new AnnotationObject {
            Kind = AnnotationKind.Mosaic, Bounds = new(26, 16, 16, 16), StrokeWidth = 8
        });
        session.Document.Crop(new ImageCrop(18, 8, 48, 32));

        var window = new QuickEditWindow(session, NoOutputServices());
        BitmapSource? received = null;
        Task<IReadOnlyList<RecognitionItem>> Reader(BitmapSource visible, CancellationToken token)
        {
            received = visible;
            return Task.FromResult<IReadOnlyList<RecognitionItem>>([]);
        }
        if (qr) window.QrReader = Reader; else window.OcrReader = Reader;
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.EnterRecognition();
            await window.StartRecognition(qr);
            Assert.NotNull(received);
            Assert.Equal(48, received.PixelWidth);
            Assert.Equal(32, received.PixelHeight);
            var bytes = new byte[48 * 32 * 4];
            received.CopyPixels(bytes, 48 * 4, 0);
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 48; x++)
            {
                int i = (y * 48 + x) * 4;
                Assert.Equal(255, bytes[i + 3]);
                if (x >= 8 && x < 24 && y >= 8 && y < 24)
                {
                    // Every sample in the covered area must be a reduced block, never a source pixel.
                    for (int c = 0; c < 3; c++) Assert.InRange(bytes[i + c], 125, 129);
                }
                else
                {
                    Assert.Equal(188, bytes[i]);
                    Assert.Equal(129, bytes[i + 1]);
                    Assert.Equal(45, bytes[i + 2]);
                }
            }
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });
}

