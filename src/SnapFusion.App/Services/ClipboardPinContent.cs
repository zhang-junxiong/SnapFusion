using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

internal static class ClipboardPinContent
{
    internal static BitmapSource Read() => Read(out _);

    internal static BitmapSource Read(out string? original)
    {
        original = null;
        if (Clipboard.ContainsData("PNG") || Clipboard.ContainsImage()) return ImageTransfer.ReadClipboardImage();
        if (Clipboard.ContainsText())
        {
            original = Clipboard.GetText();
            return RenderText(original);
        }
        throw new InvalidOperationException("贴图需要剪贴板里有图片、纯文本或颜色值。");
    }

    internal static BitmapSource RenderText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("贴图内容为空，请先复制图片、文字或颜色。");
        if (text.Length > 32_768) throw new InvalidOperationException("贴图文字太长，请分段复制。");

        bool swatch = TryParseColor(text.Trim(), out var color);
        const int padding = 14;
        var formatted = new FormattedText(swatch ? text.Trim() : text, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface("Consolas, Microsoft YaHei UI"), 17, Brushes.Black, 1.0);
        formatted.MaxTextWidth = 680;
        int width = padding * 2 + (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace);
        width = Math.Clamp(width, swatch ? 176 : 80, 708);
        int height = padding * 2 + (int)Math.Ceiling(formatted.Height) + (swatch ? 72 : 0);
        if (height > 12_000 || (long)width * height > 8_000_000)
            throw new InvalidOperationException("贴图文字超出显示尺寸，请分段复制。");

        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            if (swatch) drawing.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, width, 72));
            drawing.DrawText(formatted, new Point(padding, padding + (swatch ? 72 : 0)));
        }
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    internal static bool TryParseColor(string value, out Color color)
    {
        color = default;
        if (value.StartsWith('#') && value.Length is 4 or 7 && value.Skip(1).All(Uri.IsHexDigit))
        {
            string hex = value[1..];
            if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
            int rgb = int.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        if (!value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) || !value.EndsWith(')')) return false;
        string[] parts = value[4..^1].Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3 || !byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte red)
            || !byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte green)
            || !byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out byte blue)) return false;
        color = Color.FromRgb(red, green, blue);
        return true;
    }
}
