using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

// Only explicitly approved, flattened pixels are eligible for remote processing.
// Re-rasterizing also drops source metadata, paths, and hidden colour under transparency.
internal sealed record ScreenshotAiPicture(BitmapSource Preview, byte[] Png)
{
    internal const int MaxPixels = 12_000_000;
    internal const int MaxBytes = ScreenshotAiClient.MaxImageBytes;

    internal static async Task<ScreenshotAiPicture> PrepareForReviewAsync(Window owner, BitmapSource bitmap, CancellationToken token)
    {
        try { return await PrepareAsync(bitmap, token); }
        catch (ImageLimitException error)
        {
            token.ThrowIfCancellationRequested();
            if (MessageBox.Show(owner, error.Message + "\n要缩小本次副本再预览吗？原图不变，确认发送前不会联网。",
                "缩小后预览", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                throw new OperationCanceledException();
            return await ReduceAsync(bitmap, token);
        }
    }

    internal static async Task<ScreenshotAiPicture> ReduceAsync(BitmapSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!source.IsFrozen) { source = source.CloneCurrentValue(); source.Freeze(); }
        var scaled = await Task.Run(() =>
        {
            double factor = Math.Min(.8, Math.Min(4096d / Math.Max(source.PixelWidth, source.PixelHeight),
                Math.Sqrt(1500000d / ((long)source.PixelWidth * source.PixelHeight))));
            // Premultiply before interpolation so hidden RGB cannot bleed into resampled edges.
            var visible = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            var image = new TransformedBitmap(visible, new ScaleTransform(factor, factor));
            image.Freeze();
            return image;
        }, token);
        return await PrepareAsync(scaled, token);
    }

    private sealed class ImageLimitException(string message) : InvalidOperationException(message);

    internal static async Task<ScreenshotAiPicture> PrepareAsync(BitmapSource bitmap, CancellationToken token)
    {
        if ((long)bitmap.PixelWidth * bitmap.PixelHeight > MaxPixels || Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) > 16384)
            throw new ImageLimitException("图片超过 1200 万像素或单边超过 16,384 像素。");
        if (!bitmap.IsFrozen) { bitmap = bitmap.Clone(); bitmap.Freeze(); }
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            int w = bitmap.PixelWidth, h = bitmap.PixelHeight, stride = checked(w * 4);
            var pixels = new byte[checked(stride * h)];
            new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, stride, 0);
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int i = y * stride, end = i + stride; i < end; i += 4)
                {
                    int alpha = pixels[i + 3];
                    if (alpha == 255) continue;
                    int white = 255 - alpha;
                    for (int c = 0; c < 3; c++) pixels[i + c] = (byte)(Math.Min(pixels[i + c], alpha) + white);
                    pixels[i + 3] = 255;
                }
            }
            var visible = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            visible.Freeze();
            byte[] png = ImageTransfer.EncodePng(visible);
            token.ThrowIfCancellationRequested();
            if (png.Length > MaxBytes) throw new ImageLimitException("PNG 超过 8 MiB。");
            return new ScreenshotAiPicture(visible, png);
        }, token);
    }
}

internal sealed class ScreenshotAiWorkspace
{
    private readonly Func<bool> configured, allowed;
    private readonly Func<ScreenshotAiInput, CancellationToken, Task<string>> send;
    private ScreenshotAiPicture? before;
    internal event Action? Revoked;
    internal long Epoch { get; private set; }

    internal ScreenshotAiWorkspace(string path, Func<bool> allowed)
    {
        var store = new OpenAiConfigurationStore(path);
        configured = () => store.IsConfigured; this.allowed = allowed;
        send = (request, token) =>
        {
            var config = store.Read() ?? throw new InvalidOperationException("请先在偏好设置的「常规 → OpenAI 截图助手」配置 API Key。");
            return new ScreenshotAiClient().RunAsync(request, config.ApiKey, config.Model, token);
        };
    }
    internal ScreenshotAiWorkspace(Func<bool> configured, Func<bool> allowed, Func<ScreenshotAiInput,CancellationToken,Task<string>> send)
        => (this.configured,this.allowed,this.send)=(configured,allowed,send);
    internal bool Available => allowed() && configured();
    internal bool CanTranslate => allowed();
    internal TranslationChoice? LastTranslation { get; private set; }
    internal LocalTranslationClient LocalTranslator { get; init; } = new();

    internal async Task<string> TranslateAsync(TranslationChoice choice, string text, long epoch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanTranslate || epoch != Epoch) throw new InvalidOperationException("当前不能翻译，请检查敏感模式。");
        var answer = choice.Service == TranslationService.OpenAi
            ? await SendAsync(new ScreenshotAiInput(ScreenshotAiTask.Translate, Text: text) { Target = choice.Target }, epoch, token)
            : await LocalTranslator.TranslateAsync(choice, text, token);
        token.ThrowIfCancellationRequested();
        if (!CanTranslate || epoch != Epoch) throw new OperationCanceledException();
        LastTranslation = choice;
        return answer;
    }
    internal ScreenshotAiPicture? Before => Available ? before : null;
    internal bool Remember(ScreenshotAiPicture image, long epoch)
    {
        if (!Available || epoch != Epoch) return false;
        before = image; return true;
    }
    internal void ClearBefore() => before = null;
    internal void Revoke()
    {
        before = null; LastTranslation = null; Epoch++;
        Revoked?.Invoke();
    }
    internal Task<string> SendAsync(ScreenshotAiInput request, long epoch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Available || Epoch != epoch) throw new InvalidOperationException("AI 处理当前不可用。请检查敏感模式和 OpenAI 配置。");
        return send(request, token);
    }
}
