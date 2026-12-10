using System.Security.Cryptography;
using System.Text;
using ZXing.Multi.QrCode;
using ZXing.QrCode.Internal;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace SnapFusion.Qr;

public sealed record QrImage(byte[] Bgra32, int Width, int Height);

public readonly record struct QrBounds(int X, int Y, int Width, int Height);
public sealed record LocatedQrCode(string Text, QrBounds? Bounds);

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

    public static IReadOnlyList<string> Decode(byte[] bgra32, int width, int height) =>
        DecodeLocated(bgra32, width, height).Select(item => item.Text).Distinct(StringComparer.Ordinal).ToArray();

    public static IReadOnlyList<LocatedQrCode> DecodeLocated(byte[] bgra32, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgra32);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
            (long)width * height > 16_777_216 || (long)width * height * 4 != bgra32.Length)
            throw new ArgumentException("图片尺寸或缓冲区无效。");
        // Decode only the visible colour. Hidden RGB beneath alpha=0 must not become a QR result.
        var gray = new byte[width * height];
        try
        {
            for (int i = 0, src = 0; i < gray.Length; i++, src += 4)
            {
                int y = (306 * bgra32[src + 2] + 601 * bgra32[src + 1] + 117 * bgra32[src] + 512) >> 10;
                int a = bgra32[src + 3];
                gray[i] = (byte)((y * a + 255 * (255 - a) + 127) / 255);
            }
            var luminance = new RGBLuminanceSource(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
            var bitmap = new BinaryBitmap(new HybridBinarizer(luminance));
            var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.TRY_HARDER] = true, [DecodeHintType.CHARACTER_SET] = "UTF-8" };
            var results = new QRCodeMultiReader().decodeMultiple(bitmap, hints);
            if (results is not { Length: > 0 })
            {
                var single = new QRCodeReader().decode(bitmap, hints);
                results = single is null ? [] : [single];
            }
            // Preserve identical payloads at distinct screen locations.
            var codes = new List<LocatedQrCode>();
            int characters = 0;
            foreach (var result in results)
            {
                if (string.IsNullOrEmpty(result.Text)) continue;
                if (codes.Count >= 128 || (characters += result.Text.Length) > 65_536)
                    throw new InvalidDataException("二维码数量或文字总量超出限制，请缩小选区。");
                codes.Add(new(result.Text, Locate(result.ResultPoints, width, height)));
            }
            return codes.OrderBy(c => c.Bounds?.Y ?? int.MaxValue).ThenBy(c => c.Bounds?.X ?? int.MaxValue).ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(gray); }
    }

    private static QrBounds? Locate(ResultPoint[]? points, int width, int height)
    {
        // QR result points are bottom-left, top-left, top-right finder centres (and optionally an alignment point).
        if (points is not { Length: >= 3 } || points.Take(3).Any(p => p is null || !float.IsFinite(p.X) || !float.IsFinite(p.Y)))
            return null;
        var bl = points[0]; var tl = points[1]; var tr = points[2];
        double ux = tr.X - tl.X, uy = tr.Y - tl.Y, vx = bl.X - tl.X, vy = bl.Y - tl.Y;
        double u = Math.Sqrt(ux * ux + uy * uy), v = Math.Sqrt(vx * vx + vy * vy);
        if (u < 1 || v < 1) return null;
        // Include the outer three-and-a-half modules beyond each finder centre where known.
        double module = points.Take(3).OfType<FinderPattern>().Select(p => (double)p.EstimatedModuleSize).DefaultIfEmpty(0).Average();
        double pad = double.IsFinite(module) ? Math.Clamp(3.5 * module, 0, Math.Min(u, v) / 4) : 0;
        double px = pad * (Math.Abs(ux) / u + Math.Abs(vx) / v), py = pad * (Math.Abs(uy) / u + Math.Abs(vy) / v);
        double brX = tl.X + ux + vx, brY = tl.Y + uy + vy;
        int x = (int)Math.Clamp(Math.Floor(Math.Min(Math.Min(tl.X, tr.X), Math.Min(bl.X, brX)) - px), 0, width);
        int y = (int)Math.Clamp(Math.Floor(Math.Min(Math.Min(tl.Y, tr.Y), Math.Min(bl.Y, brY)) - py), 0, height);
        int right = (int)Math.Clamp(Math.Ceiling(Math.Max(Math.Max(tl.X, tr.X), Math.Max(bl.X, brX)) + px), 0, width);
        int bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(Math.Max(tl.Y, tr.Y), Math.Max(bl.Y, brY)) + py), 0, height);
        return right > x && bottom > y ? new(x, y, right-x, bottom-y) : null;
    }
}
