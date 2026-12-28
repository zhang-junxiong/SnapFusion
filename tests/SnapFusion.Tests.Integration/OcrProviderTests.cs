using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Ocr;

namespace SnapFusion.Tests.Integration;

public sealed class OcrProviderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongOcrRebasesAndDeduplicatesTheSeamWithoutRemovingRepeatedRows(bool vertical)
    {
        int width = vertical ? 200 : 3000, height = vertical ? 3000 : 200;
        int stride = width * 4 + 16, calls = 0;
        var input = new OcrRequest(new byte[stride * height], width, height, stride);
        var result = PaddleOcrProvider.RecognizeRegions(input, (part, _) =>
        {
            Assert.Equal(stride, part.Stride);
            Assert.Equal((part.Height - 1) * stride + part.Width * 4, part.Bgra32.Length);
            OcrLine Line(int pos) => new("same", vertical ? new(10, pos, 40, 14) : new(pos, 10, 28, 14), null);
            return new OcrResult(calls++ == 0 ? [Line(120), Line(1880)] : [Line(9), Line(130)], part.Language);
        }, TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
        Assert.Equal(new[] { 120, 1880, 2002 }, result.Lines.Select(l => vertical ? l.Box.Y : l.Box.X).ToArray());
    }

    private const int Width = 1000, Height = 360;
    private static readonly string[] Expected = ["SnapFusion OCR 2026", "屏幕截图 本地识别 中文测试", "离线优先 Offline First 12345"];

    [Fact]
    public Task EmbeddedCpuModelsRecognizeActualMixedFixtureWithStableBoxesAndPaddedStride() => RunSta(() =>
    {
        using var provider = new PaddleOcrProvider();
        var pixels = Fixture();
        var original = pixels.ToArray();
        var result = provider.Recognize(new(pixels, Width, Height, Width * 4), TestContext.Current.CancellationToken);
        Assert.Equal(PaddleOcrProvider.DefaultLanguage, result.Language);
        Assert.Equal(3, result.Lines.Count);
        for (int index = 0; index < Expected.Length; index++)
        {
            var line = result.Lines[index];
            Assert.Equal(WithoutSpaces(Expected[index]), WithoutSpaces(line.Text));
            Assert.Null(line.Confidence);
            Assert.InRange(line.Box.X, 0, Width - 1);
            Assert.InRange(line.Box.Y, 30 + index * 95, 90 + index * 95);
            Assert.InRange(line.Box.Width, 1, Width - line.Box.X);
            Assert.InRange(line.Box.Height, 1, Height - line.Box.Y);
        }
        Assert.Equal(original, pixels);

        // Padding contains arbitrary bytes; it must not be interpreted as pixels or alter coordinates.
        int stride = Width * 4 + 28;
        byte[] padded = Enumerable.Repeat((byte)37, stride * Height).ToArray();
        for (int y = 0; y < Height; y++) Buffer.BlockCopy(pixels, y * Width * 4, padded, y * stride, Width * 4);
        var warm = provider.Recognize(new(padded, Width, Height, stride), TestContext.Current.CancellationToken);
        Assert.Equal(result.Lines, warm.Lines);
        Assert.Equal(result.Text, warm.Text);
        Assert.All(provider.SupportedLanguages, language => Assert.True(language.IsAvailable));
        Assert.Equal(PaddleOcrProvider.DefaultLanguage, Assert.Single(provider.SupportedLanguages).Code);
    });

    [Fact]
    public Task BlankAndFullyTransparentHiddenTextReturnNoTextWithoutMutatingTheInput() => RunSta(() =>
    {
        using var provider = new PaddleOcrProvider();
        byte[] white = Enumerable.Repeat((byte)255, Width * Height * 4).ToArray();
        Assert.Empty(provider.Recognize(new(white, Width, Height, Width * 4), TestContext.Current.CancellationToken).Lines);
        byte[] hidden = Fixture();
        for (int offset = 3; offset < hidden.Length; offset += 4) hidden[offset] = 0;
        byte[] original = hidden.ToArray();
        var result = provider.Recognize(new(hidden, Width, Height, Width * 4), TestContext.Current.CancellationToken);
        Assert.Empty(result.Lines);
        Assert.Empty(result.Text);
        Assert.Equal(original, hidden);
    });

    [Fact]
    public void MissingModelFailsClosedWithoutEchoingTheModelPathOrTryingAnotherLanguage()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"snapfusion-missing-model-{Guid.NewGuid():N}", "private-model-name.onnx");
        int opens = 0;
        using var provider = new PaddleOcrProvider(_ => { opens++; return File.OpenRead(missing); });
        var error = Assert.Throws<OcrException>(() => provider.Recognize(SmallWhite(), TestContext.Current.CancellationToken));
        Assert.Equal(OcrErrorCode.ModelUnavailable, error.Code);
        Assert.DoesNotContain(missing, error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-model-name", error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, opens);
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
    }

    [Fact]
    public void CorruptModelIsRejectedByItsHashAndTheOpenedStreamIsDisposed()
    {
        using var bytes = new MemoryStream([1, 2, 3, 4]);
        using var provider = new PaddleOcrProvider(_ => bytes);
        var error = Assert.Throws<OcrException>(() => provider.Recognize(SmallWhite(), TestContext.Current.CancellationToken));
        Assert.Equal(OcrErrorCode.ModelUnavailable, error.Code);
        Assert.False(bytes.CanRead);
    }

    [Fact]
    public void UnsupportedLanguageDoesNotLoadModelsOrSilentlySubstituteTheMixedModel()
    {
        int opens = 0;
        using var provider = new PaddleOcrProvider(_ => { opens++; throw new InvalidOperationException(); });
        var error = Assert.Throws<OcrException>(() => provider.Recognize(SmallWhite() with { Language = "fr" }, TestContext.Current.CancellationToken));
        Assert.Equal(OcrErrorCode.UnsupportedLanguage, error.Code);
        Assert.Equal(0, opens);
    }

    [Theory]
    [InlineData(0, 2, 8, 16)]
    [InlineData(2, 2, 7, 16)]
    [InlineData(2, 2, 8, 15)]
    [InlineData(16385, 1, 65540, 0)]
    [InlineData(5000, 5000, 20000, 0)]
    [InlineData(1, 2, int.MaxValue, 8)]
    public void InvalidAndOversizedBuffersAreRejectedBeforeAnyModelAccess(int width, int height, int stride, int bytes)
    {
        int opens = 0;
        using var provider = new PaddleOcrProvider(_ => { opens++; throw new InvalidOperationException(); });
        var error = Assert.Throws<OcrException>(() => provider.Recognize(new(new byte[bytes], width, height, stride), TestContext.Current.CancellationToken));
        Assert.Equal(OcrErrorCode.InvalidInput, error.Code);
        Assert.Equal(0, opens);
    }

    [Fact]
    public void CancellationBeforeLoadingAndUseAfterDisposalNeverStartInference()
    {
        int opens = 0;
        var provider = new PaddleOcrProvider(_ => { opens++; throw new InvalidOperationException(); });
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => provider.Recognize(SmallWhite(), canceled.Token));
        provider.Dispose();
        provider.Dispose();
        Assert.Throws<ObjectDisposedException>(() => provider.Recognize(SmallWhite(), TestContext.Current.CancellationToken));
        Assert.Equal(0, opens);
    }

    private static OcrRequest SmallWhite() => new(new byte[] { 255, 255, 255, 255 }, 1, 1, 4);
    private static string WithoutSpaces(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private static byte[] Fixture()
    {
        // Self-generated fixture only. This test never reads a screen, clipboard, user file or model URL.
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            for (int index = 0; index < Expected.Length; index++)
            {
                var text = new FormattedText(Expected[index], CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                    new Typeface(index == 0 ? "Segoe UI" : "Microsoft YaHei"), 34, Brushes.Black, 1);
                drawing.DrawText(text, new Point(36, 35 + index * 95));
            }
        }
        var target = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32); target.Render(visual);
        var bitmap = new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[Width * Height * 4]; bitmap.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }

    private static async Task RunSta(Action body)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { body(); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "SnapFusion synthetic OCR test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
