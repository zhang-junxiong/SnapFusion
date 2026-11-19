using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Ocr;

namespace SnapFusion.Tests.Integration;

public sealed class TesseractProviderTests
{
    private const int Width = 1100, Height = 330;
    private static string Assets => Path.Combine(AppContext.BaseDirectory, "worker", "ocr", "tesseract");
    private static TesseractOcrProvider Provider() => new(Path.Combine(Assets, "x64"), Path.Combine(Assets, "tessdata"));

    [Fact]
    public Task SwitchesActualEnglishGermanModelsAndBackWithBoundedLineCoordinates() => Sta(() =>
    {
        using var provider = Provider();
        string previousDirectory = Environment.CurrentDirectory;
        foreach (var (language, expected) in new[]
        {
            ("en", new[] { "SnapFusion English OCR 2026", "Offline language model switch", "Numbers 0123456789 and symbols + =" }),
            ("de", new[] { "Überprüfung der Sprache", "Größe, Straße und fünf Bücher", "Offline ohne Datenübertragung" }),
            ("en", new[] { "Switch back to English", "Clipboard contents stay private" })
        })
        {
            byte[] pixels = Fixture(expected), original = pixels.ToArray();
            var result = provider.Recognize(new(pixels, Width, Height, Width * 4, language), TestContext.Current.CancellationToken);
            Assert.Equal(language, result.Language);
            Assert.Equal(expected, result.Lines.Select(x => x.Text));
            Assert.All(result.Lines, line =>
            {
                Assert.InRange(line.Box.X, 0, Width - 1); Assert.InRange(line.Box.Y, 0, Height - 1);
                Assert.InRange(line.Box.Width, 1, Width - line.Box.X); Assert.InRange(line.Box.Height, 1, Height - line.Box.Y);
                Assert.Null(line.Confidence);
            });
            Assert.Equal(original, pixels);
            Assert.Equal(previousDirectory, Environment.CurrentDirectory);
        }
        Assert.Equal(new[] { "en", "de" }, provider.SupportedLanguages.Select(x => x.Code));
        Assert.All(provider.SupportedLanguages, x => Assert.True(x.IsAvailable));
    });

    [Fact]
    public Task PaddingIsIgnoredAndTransparentHiddenTextIsNeverRecognized() => Sta(() =>
    {
        using var provider = Provider();
        string[] expected = ["Private image stays private"];
        byte[] pixels = Fixture(expected);
        int stride = Width * 4 + 28;
        byte[] padded = Enumerable.Repeat((byte)37, stride * Height).ToArray();
        for (int y = 0; y < Height; y++) Buffer.BlockCopy(pixels, y * Width * 4, padded, y * stride, Width * 4);
        Assert.Equal(expected, provider.Recognize(new(padded, Width, Height, stride, "en"), TestContext.Current.CancellationToken).Lines.Select(x => x.Text));
        for (int offset = 3; offset < pixels.Length; offset += 4) pixels[offset] = 0;
        var original = pixels.ToArray();
        Assert.Empty(provider.Recognize(new(pixels, Width, Height, Width * 4, "en"), TestContext.Current.CancellationToken).Lines);
        Assert.Equal(original, pixels);
    });

    [Fact]
    public void MissingAndCorruptModelsOrNativeAssetsFailBeforeInferenceWithoutLeakingPaths()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "tesseract-invalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Verify(new(directory, directory));
        File.WriteAllBytes(Path.Combine(directory, "eng.traineddata"), [1, 2, 3]);
        Verify(new(directory, directory));
        File.WriteAllBytes(Path.Combine(directory, "leptonica-1.82.0.dll"), [1, 2, 3]);
        Verify(new(directory, Path.Combine(Assets, "tessdata")));
        // Deliberately retain tiny owned invalid fixtures beside the test output for failure inspection.
        void Verify(TesseractOcrProvider provider)
        {
            using (provider)
            {
                var error = Assert.Throws<OcrException>(() => provider.Recognize(White(), TestContext.Current.CancellationToken));
                Assert.Equal(OcrErrorCode.ModelUnavailable, error.Code);
                Assert.DoesNotContain(directory, error.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.Null(error.InnerException);
            }
        }
    }

    [Fact]
    public void UnsupportedLanguageInvalidInputCancellationAndDisposalDoNotLoadNativeCode()
    {
        using var provider = new TesseractOcrProvider("absent-native-fixture", "absent-model-fixture");
        Assert.Equal(OcrErrorCode.UnsupportedLanguage, Assert.Throws<OcrException>(() => provider.Recognize(White() with { Language = "../eng" }, TestContext.Current.CancellationToken)).Code);
        Assert.Equal(OcrErrorCode.InvalidInput, Assert.Throws<OcrException>(() => provider.Recognize(new(ReadOnlyMemory<byte>.Empty, 100, 100, 400, "en"), TestContext.Current.CancellationToken)).Code);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => provider.Recognize(White(), cancel.Token));
        provider.Dispose(); provider.Dispose();
        Assert.Throws<ObjectDisposedException>(() => provider.Recognize(White(), TestContext.Current.CancellationToken));
    }
    private static OcrRequest White() => new(new byte[] { 255, 255, 255, 255 }, 1, 1, 4, "en");
    private static byte[] Fixture(string[] text)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            for (int i = 0; i < text.Length; i++) dc.DrawText(new FormattedText(text[i], CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 36, Brushes.Black, 1), new Point(30, 30 + i * 90));
        }
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        byte[] result = new byte[Width * Height * 4]; converted.CopyPixels(result, Width * 4, 0); return result;
    }
    private static async Task Sta(Action body)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { body(); completion.SetResult(); } catch (Exception error) { completion.SetException(error); } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
