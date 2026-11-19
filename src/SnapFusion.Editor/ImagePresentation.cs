using System.Windows;
using System.Windows.Media;

namespace SnapFusion.Editor;

public readonly record struct ImageCrop(int X, int Y, int Width, int Height);

/// <summary>Small, reversible output settings. Geometry always refers to unchanged source-image pixels.</summary>
public sealed record ImagePresentation
{
    public ImageCrop? Crop { get; init; }
    public int QuarterTurns { get; init; }
    public int Padding { get; init; }
    public string? BackgroundColor { get; init; }
    public int BorderWidth { get; init; }
    public string BorderColor { get; init; } = "#171717";

    public ImageCrop SourceArea(int width, int height) => Crop ?? new ImageCrop(0, 0, width, height);
    public (int Width, int Height) OutputSize(int width, int height)
    {
        var crop = SourceArea(width, height);
        var inset = checked(2 * (Padding + BorderWidth));
        return QuarterTurns % 2 == 0 ? (checked(crop.Width + inset), checked(crop.Height + inset))
            : (checked(crop.Height + inset), checked(crop.Width + inset));
    }

    public Matrix SourceToOutput(int width, int height)
    {
        var c = SourceArea(width, height);
        var inset = Padding + BorderWidth;
        return QuarterTurns switch
        {
            0 => new Matrix(1, 0, 0, 1, inset - c.X, inset - c.Y),
            1 => new Matrix(0, 1, -1, 0, inset + c.Y + c.Height, inset - c.X),
            2 => new Matrix(-1, 0, 0, -1, inset + c.X + c.Width, inset + c.Y + c.Height),
            3 => new Matrix(0, -1, 1, 0, inset - c.Y, inset + c.X + c.Width),
            _ => throw new ArgumentOutOfRangeException(nameof(QuarterTurns))
        };
    }

    public Point ToSource(Point output, int width, int height)
    {
        var matrix = SourceToOutput(width, height);
        matrix.Invert();
        return matrix.Transform(output);
    }

    internal void Validate(int width, int height)
    {
        var c = SourceArea(width, height);
        if (c.X < 0 || c.Y < 0 || c.Width <= 0 || c.Height <= 0 ||
            (long)c.X + c.Width > width || (long)c.Y + c.Height > height)
            throw new ArgumentOutOfRangeException(nameof(Crop), "裁剪范围必须完整位于原图内，且至少为 1 × 1 像素。");
        if (QuarterTurns is < 0 or > 3 || Padding is < 0 or > 512 || BorderWidth is < 0 or > 128)
            throw new ArgumentOutOfRangeException(nameof(Padding), "旋转、留白或边框超出范围（留白 0–512，边框 0–128 像素）。");
        if (BackgroundColor is not null && !AnnotationDocument.IsValidColor(BackgroundColor) || !AnnotationDocument.IsValidColor(BorderColor))
            throw new ArgumentException("背景和边框颜色需为 #RRGGBB 格式。");
        var size = OutputSize(width, height);
        if ((long)size.Width * size.Height > AnnotationDocument.MaximumImageBytes / 4)
            throw new ArgumentOutOfRangeException(nameof(Padding), "输出超过 128 MiB 像素限制，请减小留白或裁剪范围。");
    }
}
