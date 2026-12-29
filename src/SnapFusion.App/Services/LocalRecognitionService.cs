using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal sealed record RecognitionItem(string Text, Int32Rect? Bounds, int[]? CharacterEdges = null);

/// <summary>Input is the caller's final, cropped/annotated export, never the underlying capture session.</summary>
internal static class LocalRecognitionService
{
    internal static bool NeedsSlices(int w, int h) =>
        w > 16384 || h > 16384 || (long)w * h > WorkerWire.MaxPixels;

    internal static bool CanRecognize(int w, int h) =>
        w > 0 && h > 0 && (!NeedsSlices(w, h) ||
        (Math.Min(w,h) >= 16 && Math.Max(w,h) <= 32768 && (long)w * h <= ImageTransfer.MaximumImagePixels));

    internal static bool IsLong(BitmapSource image) => Math.Max(image.PixelWidth, image.PixelHeight) > 1920 &&
        Math.Max(image.PixelWidth, image.PixelHeight) >= Math.Min(image.PixelWidth, image.PixelHeight) * 2;

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeTextAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, retryEmpty: true);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeTableAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizePaddedAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, padLine: true);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeTextAsync(BitmapSource composite, string language, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, language: language, retryEmpty: true);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeHistoryTextAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.Ocr, token, background: true);

    internal static Task<IReadOnlyList<RecognitionItem>> RecognizeQrAsync(BitmapSource composite, CancellationToken token) =>
        RecognizeAsync(composite, WorkerOperation.DecodeQr, token);

    private static async Task<IReadOnlyList<RecognitionItem>> RecognizeAsync(BitmapSource composite, WorkerOperation operation, CancellationToken token, bool background = false,
        string language = "zh-Hans+en", bool retryEmpty = false, bool padLine = false)
    {
        ArgumentNullException.ThrowIfNull(composite);
        token.ThrowIfCancellationRequested();
        int width = composite.PixelWidth, height = composite.PixelHeight;
        if (!CanRecognize(width, height) || (operation != WorkerOperation.Ocr && NeedsSlices(width, height)))
            throw new InvalidOperationException("选区超过本地识别上限，请缩小选区后重试。");

        var input = composite;
        if (!input.IsFrozen) { input = composite.CloneCurrentValue(); input.Freeze(); }
        if (NeedsSlices(width, height))
            return await RecognizeLargeAsync(input, token, background, language).ConfigureAwait(false);

        var pixels = await Task.Run(() => CopyPixels(input, token), token).ConfigureAwait(false);
        try
        {
            using var worker = new WorkerClient();
            var packet = await worker.RunAsync(new WorkerRequest(operation, width, height, Language: language,
                RetryEmptyLine: retryEmpty, PadLine: padLine, LocateCharacters: retryEmpty || padLine), pixels, token, background).ConfigureAwait(false);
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
                        .Select(l => new RecognitionItem(l.Text, Box(l.X, l.Y, l.Width, l.Height, width, height), l.CharacterEdges)).ToArray();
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

    // Imported images can exceed one IPC frame. Keep the original resolution and the
    // existing wire limits, and yield the foreground OCR slot between large sections.
    private static async Task<IReadOnlyList<RecognitionItem>> RecognizeLargeAsync(
        BitmapSource input, CancellationToken token, bool background, string language)
    {
        bool vertical = input.PixelHeight >= input.PixelWidth;
        int length = Math.Max(input.PixelWidth, input.PixelHeight);
        int span = Math.Min(16384, WorkerWire.MaxPixels / Math.Min(input.PixelWidth, input.PixelHeight));
        var items = new List<RecognitionItem>();
        for (int start = 0; start < length; start += span - 64)
        {
            token.ThrowIfCancellationRequested();
            int size = Math.Min(span, length - start);
            var region = vertical ? new Int32Rect(0, start, input.PixelWidth, size) :
                new Int32Rect(start, 0, size, input.PixelHeight);
            var crop = new CroppedBitmap(input, region);
            crop.Freeze();
            var lines = await RecognizeAsync(crop, WorkerOperation.Ocr, token, background, language).ConfigureAwait(false);
            foreach (var line in lines)
            {
                if (line.Bounds is not { } local) { items.Add(line); continue; }
                var box = new Int32Rect(local.X + region.X, local.Y + region.Y, local.Width, local.Height);
                int center = vertical ? box.Y + box.Height / 2 : box.X + box.Width / 2;
                // Assign each half of the shared strip to a single section.
                if (start > 0 && center < start + 32 || start + size < length && center >= start + size - 32) continue;
                items.Add(line with { Bounds = box });
            }
            if (start + size == length) break;
        }
        token.ThrowIfCancellationRequested();
        return items.OrderBy(line => line.Bounds?.Y).ThenBy(line => line.Bounds?.X).ToArray();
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
