namespace SnapFusion.Editor;

public enum AnnotationKind { Arrow, Line, Rectangle, Ellipse, Pen, Text, Number, Mosaic, Blur, Smudge, Magnify, Highlighter }

public readonly record struct AnnotationPoint(double X, double Y);

public readonly record struct AnnotationRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>Image-pixel geometry and normalized path points. Contains no source image or window metadata.</summary>
public sealed record AnnotationObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public AnnotationKind Kind { get; init; }
    public AnnotationRect Bounds { get; init; }
    public string Color { get; init; } = "#EF4444";
    public double StrokeWidth { get; init; } = 3;
    public string Text { get; init; } = string.Empty;
    public string FontFamily { get; init; } = "Microsoft YaHei UI";
    public double FontSize { get; init; } = 24;
    public int Number { get; init; } = 1;
    public IReadOnlyList<AnnotationPoint> Points { get; init; } = Array.Empty<AnnotationPoint>();
}

public sealed record AnnotationDocumentData(int SchemaVersion, int ImageWidth, int ImageHeight, AnnotationObject[] Items, ImagePresentation? Presentation = null);
