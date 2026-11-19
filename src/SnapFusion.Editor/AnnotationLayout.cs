using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SnapFusion.Editor;

public static class AnnotationLayout
{
    /// <summary>Measure actual wrapped glyphs and keep all text inside the visible source area, or reject an unrenderable edit.</summary>
    public static AnnotationObject FitText(AnnotationObject annotation, int imageWidth, int imageHeight, ImageCrop? crop = null)
    {
        if (annotation.Kind != AnnotationKind.Text) return annotation;
        if (!AnnotationDocument.IsValidFontFamily(annotation.FontFamily) || annotation.Text is null || annotation.Text.Length > 4096)
            throw new ArgumentException("文字或本机字体名称无效。", nameof(annotation));
        if (!double.IsFinite(annotation.FontSize) || annotation.FontSize is < 6 or > 200)
            throw new ArgumentOutOfRangeException(nameof(annotation), "字号应为 6 到 200。");
        var area = crop ?? new ImageCrop(0, 0, imageWidth, imageHeight);
        if (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0 ||
            (long)area.X + area.Width > imageWidth || (long)area.Y + area.Height > imageHeight)
            throw new ArgumentOutOfRangeException(nameof(crop), "可见区域必须完整位于原图内。");
        var width = Math.Clamp(annotation.Bounds.Width, 1, area.Width);
        var text = new FormattedText(annotation.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(annotation.FontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            annotation.FontSize, Brushes.Black, 1) { MaxTextWidth = width };
        var neededHeight = Math.Ceiling(text.Height) + 2;
        if (neededHeight > area.Height && width < area.Width)
        {
            width = area.Width;
            text.MaxTextWidth = width;
            neededHeight = Math.Ceiling(text.Height) + 2;
        }
        if (neededHeight > area.Height)
            throw new InvalidOperationException("文字无法完整放入当前可见区域，请减少文字或字号。当前修改未提交。");
        var height = Math.Min(area.Height, Math.Max(annotation.Bounds.Height, neededHeight));
        return annotation with
        {
            Bounds = new AnnotationRect(Math.Clamp(annotation.Bounds.X, area.X, area.X + area.Width - width),
                Math.Clamp(annotation.Bounds.Y, area.Y, area.Y + area.Height - height), width, height)
        };
    }
}
