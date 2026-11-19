using System.Text;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace SnapFusion.Qr;

public sealed record QrImage(byte[] Bgra32, int Width, int Height);

public static class QrProvider
{
    public static QrImage Generate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > 2000)
            throw new ArgumentException("二维码内容应为 1–2000 个 UTF-8 字节。", nameof(text));
        var pixels = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions { Width = 512, Height = 512, Margin = 4, CharacterSet = "UTF-8" }
        }.Write(text);
        return new(pixels.Pixels, pixels.Width, pixels.Height);
    }

    public static IReadOnlyList<string> Decode(byte[] bgra32, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgra32);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
            (long)width * height > 16_777_216 || (long)width * height * 4 != bgra32.Length)
            throw new ArgumentException("图片尺寸或缓冲区无效。");
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions { TryHarder = true, CharacterSet = "UTF-8", PossibleFormats = [BarcodeFormat.QR_CODE] }
        };
        var results = reader.DecodeMultiple(bgra32, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        return results?.Select(result => result.Text).Distinct(StringComparer.Ordinal).ToArray() ?? [];
    }
}
