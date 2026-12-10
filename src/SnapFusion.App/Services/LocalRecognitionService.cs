using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal sealed record RecognitionItem(string Text, Int32Rect? Bounds);

/// <summary>Input is the caller's final, cropped/annotated export, never the underlying capture session.</summary>
internal static class LocalRecognitionService
{
    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeTextAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeTextAsync(BitmapSource composite, string language, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, language: language);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeHistoryTextAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, background: true);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeQrAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.DecodeQr, token);

    private static async Task<IReadOnlyList<RecognitionItem>> RecognizeAsync(BitmapSource composite, WorkerOperation operation, CancellationToken token, bool background = false, string language = "zh-Hans+en")
    {
        ArgumentNullException.ThrowIfNull(composite);
        token.ThrowIfCancellationRequested();
        int width = composite.PixelWidth, height = composite.PixelHeight;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || (long)width * height > WorkerWire.MaxPixels)
            throw new InvalidOperationException("选区超过本地识别上限，请缩小选区后重试。");

        var input = composite;
        if (!input.IsFrozen) { input = composite.CloneCurrentValue(); input.Freeze(); }

        var pixels = await Task.Run(() => CopyPixels(input, token), token).ConfigureAwait(false);
        try
        {
            using var worker = new WorkerClient();
            var packet = await worker.RunAsync(new WorkerRequest(operation, width, height, Language: language), pixels, token, background).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!packet.Message.Success)
                    throw new InvalidOperationException(packet.Message.ErrorCode switch
                    {
                        "ModelUnavailable" or "RuntimeUnavailable" => "本地识别模型或运行库不可用，请重新解压完整安装包。",
                        "UnsupportedLanguage" => "此识别语言不可用，请选择随应用提供的语言包。",
                        "MemoryLimit" or "InvalidInput" => "图片超出本地识别限制，请缩小选区后重试。",
                        _ => "本地识别未完成，请调整选区或图片清晰度后重试。"
                    });
                var lines = packet.Message.Lines ?? [];
                var qr = packet.Message.QrCodes;
                if (operation == WorkerOperation.Ocr)
                    return lines.Where(l => !string.IsNullOrWhiteSpace(l.Text))
                        .Select(l => new RecognitionItem(l.Text, Box(l.X, l.Y, l.Width, l.Height, width, height))).ToArray();
                if (qr is not null)
                    return qr.Where(q => !string.IsNullOrEmpty(q.Text))
                        .Select(q => new RecognitionItem(q.Text, q.Bounds is { } b ? Box(b.X,b.Y,b.Width,b.Height,width,height) : null)).ToArray();
                return (packet.Message.QrTexts ?? []).Select(text => new RecognitionItem(text, null)).ToArray();
            }
            finally { CryptographicOperations.ZeroMemory(packet.Pixels); }
        }
        catch (TimeoutException) { throw new TimeoutException("本地识别超时，请缩小选区后重试。"); }
        catch (FileNotFoundException) { throw new InvalidOperationException("离线识别组件缺失，请重新解压完整安装包。"); }
        catch (IOException) { throw new InvalidOperationException("本地识别进程未正常完成，请重试。"); }
        finally { CryptographicOperations.ZeroMemory(pixels); }
    }

    private static Int32Rect? Box(int x, int y, int w, int h, int width, int height)
    {
        int left = Math.Clamp(x, 0, width), top = Math.Clamp(y, 0, height);
        int right = (int)Math.Clamp((long)x+w, 0, width), bottom = (int)Math.Clamp((long)y+h, 0, height);
        return left < right && top < bottom ? new(left,top,right-left,bottom-top) : null;
    }

    private static byte[] CopyPixels(BitmapSource image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BitmapSource source = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        var bytes = new byte[checked(stride * source.PixelHeight)];
        try { source.CopyPixels(bytes,stride,0); token.ThrowIfCancellationRequested(); return bytes; }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }
}
