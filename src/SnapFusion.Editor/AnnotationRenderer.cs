using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.Editor;

/// <summary>Vector composition plus destructive pixel reduction inside privacy masks. Source pixels remain separate.</summary>
public sealed class AnnotationRenderer
{
    private readonly BitmapSource original;
    private readonly Dictionary<Guid, (AnnotationObject[] Prefix, AnnotationObject Annotation, BitmapSource Bitmap)> maskCache = [];
    private long maskCacheBytes;
    public const long MaximumMaskCacheBytes = 32L * 1024 * 1024;
    private readonly Dictionary<Guid, (AnnotationObject[] Prefix, AnnotationObject Item, BitmapSource Bitmap)> magnifierCache = [];
    private long magnifierCacheBytes;
    internal BitmapSource Source => original;

    internal DrawingGroup PrepareDrawing(AnnotationDocument document, AnnotationObject? preview, Guid? replacedId, CancellationToken cancellationToken)
        => PrepareDrawing(document, preview, replacedId, cancellationToken, out _);

    internal DrawingGroup PrepareDrawing(AnnotationDocument document, AnnotationObject? preview, Guid? replacedId,
        CancellationToken cancellationToken, out DrawingGroup layers)
    {
        layers = Compose(document.Items, preview, replacedId, cancellationToken);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) DrawPresentation(context, document, layers);
        cancellationToken.ThrowIfCancellationRequested();
        drawing.Freeze();
        return drawing;
    }

    public AnnotationRenderer(BitmapSource original)
    {
        ArgumentNullException.ThrowIfNull(original);
        _ = new AnnotationDocument(original.PixelWidth, original.PixelHeight);
        this.original = original.Format == PixelFormats.Bgra32 ? original.CloneCurrentValue()
            : new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        this.original.Freeze();
    }

    public BitmapSource Render(AnnotationDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        if (document.ImageWidth != original.PixelWidth || document.ImageHeight != original.PixelHeight)
            throw new ArgumentException("标注文档与原图尺寸不一致。", nameof(document));
        if (!document.HasEdits)
        {
            // A no-op export must not round-trip straight alpha through a premultiplied target.
            // Copy into a fresh 96-DPI raster so file metadata and editable state are not retained.
            var copy = new WriteableBitmap(original.PixelWidth, original.PixelHeight, 96, 96, PixelFormats.Bgra32, null);
            copy.Lock();
            try
            {
                original.CopyPixels(Int32Rect.Empty, copy.BackBuffer, checked(copy.BackBufferStride * copy.PixelHeight), copy.BackBufferStride);
                copy.AddDirtyRect(new Int32Rect(0, 0, copy.PixelWidth, copy.PixelHeight));
            }
            finally { copy.Unlock(); }
            copy.Freeze();
            cancellationToken.ThrowIfCancellationRequested();
            return copy;
        }
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) DrawOutput(context, document, cancellationToken: cancellationToken);
        var bitmap = new RenderTargetBitmap(document.OutputWidth, document.OutputHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        // Copy into a new raster without an image-sized managed staging array.
        var flattened = new WriteableBitmap(converted);
        flattened.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        // A raster result from a fresh target carries no original file metadata or editable vector layers.
        return flattened;
    }

    /// <summary>
    /// Composes the whole source area with the annotations, ignoring any output crop.
    /// Inline editing previews the frozen region while the export range is adjusted separately.
    /// </summary>
    public BitmapSource RenderSource(AnnotationDocument document, AnnotationObject? preview = null, Guid? replacedId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        if (document.ImageWidth != original.PixelWidth || document.ImageHeight != original.PixelHeight)
            throw new ArgumentException("标注文档与原图尺寸不一致。", nameof(document));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new MatrixTransform());
            context.DrawDrawing(Compose(document.Items, preview, replacedId, cancellationToken));
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(original.PixelWidth, original.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var flattened = new WriteableBitmap(converted);
        flattened.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        return flattened;
    }

    internal void DrawOutput(DrawingContext context, AnnotationDocument document, AnnotationObject? preview = null, Guid? replacedId = null, CancellationToken cancellationToken = default)
        => DrawPresentation(context, document, Compose(document.Items, preview, replacedId, cancellationToken));

    internal static void DrawPresentation(DrawingContext context, AnnotationDocument document, DrawingGroup layers)
    {
        var output = new Rect(0, 0, document.OutputWidth, document.OutputHeight);
        var options = document.Presentation;
        context.PushClip(new RectangleGeometry(output));
        if (options.BackgroundColor is { } background)
            context.DrawRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString(background)), null, output);
        if (options.BorderWidth > 0)
        {
            var border = options.BorderWidth;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(options.BorderColor));
            context.DrawRectangle(brush, null, new Rect(0, 0, output.Width, border));
            context.DrawRectangle(brush, null, new Rect(0, output.Height - border, output.Width, border));
            context.DrawRectangle(brush, null, new Rect(0, border, border, output.Height - 2 * border));
            context.DrawRectangle(brush, null, new Rect(output.Width - border, border, border, output.Height - 2 * border));
        }
        context.PushTransform(new MatrixTransform(options.SourceToOutput(document.ImageWidth, document.ImageHeight)));
        var crop = options.SourceArea(document.ImageWidth, document.ImageHeight);
        context.PushClip(new RectangleGeometry(new Rect(crop.X, crop.Y, crop.Width, crop.Height)));
        context.DrawDrawing(layers);
        context.Pop(); context.Pop(); context.Pop();
    }

    private DrawingGroup Compose(IReadOnlyList<AnnotationObject> annotations, AnnotationObject? preview, Guid? replacedId, CancellationToken cancellationToken)
    {
        var composition = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, original.PixelWidth, original.PixelHeight)) };
        composition.Children.Add(new ImageDrawing(original, new Rect(0, 0, original.PixelWidth, original.PixelHeight)));
        var prefix = new List<AnnotationObject>();
        foreach (var annotation in annotations)
        {
            if (annotation.Id == replacedId) continue;
            Append(annotation, draft: false);
        }
        if (preview is not null) Append(preview, draft: true);
        return composition;

        void Append(AnnotationObject annotation, bool draft)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var drawing = new DrawingGroup();
            using (var child = drawing.Open())
            {
                if (annotation.Kind == AnnotationKind.Magnify && !draft)
                    child.DrawImage(GetMagnifier(composition, prefix, annotation, cancellationToken), ToRect(annotation.Bounds));
                else DrawAnnotation(child, annotation, draft, composition, prefix, cancellationToken);
            }
            composition.Children.Add(drawing);
            prefix.Add(annotation);
        }
    }

    private BitmapSource GetMagnifier(DrawingGroup composition, IReadOnlyList<AnnotationObject> prefix, AnnotationObject item, CancellationToken cancellationToken)
    {
        if (magnifierCache.TryGetValue(item.Id, out var cached) && cached.Item == item && cached.Prefix.SequenceEqual(prefix))
            return cached.Bitmap;
        var area = item.Bounds;
        var width = checked((int)Math.Ceiling(area.Width));
        var height = checked((int)Math.Ceiling(area.Height));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
            // Magnify the already composited center. Sampling original would disclose masked pixels.
            context.PushTransform(new MatrixTransform(2 * width / area.Width, 0, 0, 2 * height / area.Height,
                -(area.X + area.Width / 4) * 2 * width / area.Width, -(area.Y + area.Height / 4) * 2 * height / area.Height));
            context.DrawDrawing(composition);
            context.Pop(); context.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        if (magnifierCache.Remove(item.Id, out var previous))
            magnifierCacheBytes -= (long)previous.Bitmap.PixelWidth * previous.Bitmap.PixelHeight * 4;
        var bytes = (long)width * height * 4;
        if (magnifierCacheBytes + bytes > MaximumMaskCacheBytes)
        { magnifierCache.Clear(); magnifierCacheBytes = 0; }
        if (bytes <= MaximumMaskCacheBytes)
        { magnifierCache[item.Id] = (prefix.ToArray(), item, bitmap); magnifierCacheBytes += bytes; }
        return bitmap;
    }

    private void DrawAnnotation(DrawingContext context, AnnotationObject annotation, bool draft, DrawingGroup composition, IReadOnlyList<AnnotationObject> prefix, CancellationToken cancellationToken)
    {
        var area = ToRect(annotation.Bounds);
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(annotation.Color));
        brush.Freeze();
        var pen = new Pen(brush, annotation.StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        if (annotation.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur)
        {
            if (draft) { context.DrawRectangle(Brushes.DarkSlateGray, pen, area); return; }
            var patch = GetPrivacyPatch(annotation, composition, prefix, cancellationToken);
            // Cover complete output pixels, including fractional selection edges. Never alpha-blend raw pixels back in.
            area = new Rect(Math.Floor(area.X), Math.Floor(area.Y), Math.Ceiling(area.Right) - Math.Floor(area.X), Math.Ceiling(area.Bottom) - Math.Floor(area.Y));
            var group = new DrawingGroup();
            using (var drawing = group.Open()) drawing.DrawImage(patch, area);
            RenderOptions.SetBitmapScalingMode(group, annotation.Kind == AnnotationKind.Mosaic ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            group.Freeze();
            context.DrawDrawing(group);
            return;
        }
        DrawGesture(context, annotation);
    }

    /// <summary>Draws transient geometry with the exact same vector rules as committed output.
    /// Privacy drafts are opaque until the asynchronous pixel composition is ready.</summary>
    public static void DrawGesture(DrawingContext context, AnnotationObject annotation)
    {
        var area = ToRect(annotation.Bounds);
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(annotation.Color));
        if (annotation.Kind == AnnotationKind.Highlighter) brush.Opacity = .40;
        var pen = new Pen(brush, annotation.StrokeWidth)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (annotation.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur)
        {
            context.DrawRectangle(Brushes.DarkSlateGray, null,
                new Rect(Math.Floor(area.X), Math.Floor(area.Y), Math.Ceiling(area.Right) - Math.Floor(area.X), Math.Ceiling(area.Bottom) - Math.Floor(area.Y)));
            return;
        }
        switch (annotation.Kind)
        {
            case AnnotationKind.Rectangle:
                context.DrawRectangle(null, pen, area);
                break;
            case AnnotationKind.Ellipse:
                context.DrawEllipse(null, pen, new Point(area.X + area.Width / 2, area.Y + area.Height / 2), area.Width / 2, area.Height / 2);
                break;
            case AnnotationKind.Line:
            case AnnotationKind.Arrow:
                var start = PointAt(annotation, annotation.Points.Count >= 2 ? annotation.Points[0] : new AnnotationPoint(0, 0));
                var end = PointAt(annotation, annotation.Points.Count >= 2 ? annotation.Points[^1] : new AnnotationPoint(1, 1));
                context.DrawLine(pen, start, end);
                if (annotation.Kind == AnnotationKind.Arrow) DrawArrowHead(context, brush, start, end, annotation.StrokeWidth);
                break;
            case AnnotationKind.Pen:
            case AnnotationKind.Highlighter:
            case AnnotationKind.Smudge:
                var path = new StreamGeometry();
                using (var drawing = path.Open())
                {
                    drawing.BeginFigure(PointAt(annotation, annotation.Points[0]), false, false);
                    drawing.PolyLineTo(annotation.Points.Skip(1).Select(x => PointAt(annotation, x)).ToArray(), true, true);
                }
                path.Freeze();
                context.DrawGeometry(null, pen, path);
                break;
            case AnnotationKind.Magnify:
                context.DrawRectangle(Brushes.LightSlateGray, pen, area);
                break;
            case AnnotationKind.Text:
                context.PushClip(new RectangleGeometry(area));
                var text = CreateText(annotation.Text, annotation.FontFamily, annotation.FontSize, brush, FontWeights.Normal);
                text.MaxTextWidth = Math.Max(1, area.Width);
                text.MaxTextHeight = Math.Max(1, area.Height);
                context.DrawText(text, area.TopLeft);
                context.Pop();
                break;
            case AnnotationKind.Number:
                context.DrawEllipse(brush, null, new Point(area.X + area.Width / 2, area.Y + area.Height / 2), area.Width / 2, area.Height / 2);
                var number = CreateText(annotation.Number.ToString(CultureInfo.InvariantCulture), annotation.FontFamily,
                    Math.Min(annotation.FontSize, area.Height * .65), Brushes.White, FontWeights.Bold);
                context.DrawText(number, new Point(area.X + (area.Width - number.Width) / 2, area.Y + (area.Height - number.Height) / 2));
                break;
        }
    }

    private BitmapSource GetPrivacyPatch(AnnotationObject annotation, DrawingGroup composition, IReadOnlyList<AnnotationObject> prefix, CancellationToken cancellationToken)
    {
        if (maskCache.TryGetValue(annotation.Id, out var cached) && cached.Annotation == annotation && cached.Prefix.SequenceEqual(prefix)) return cached.Bitmap;
        var bounds = annotation.Bounds;
        var left = Math.Clamp((int)Math.Floor(bounds.X), 0, original.PixelWidth - 1);
        var top = Math.Clamp((int)Math.Floor(bounds.Y), 0, original.PixelHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right), left + 1, original.PixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom), top + 1, original.PixelHeight);
        // Sample only this region of the already composited layers. Reading original
        // pixels here would bring back content hidden by an earlier mask or smudge.
        int sampleWidth = right - left, sampleHeight = bottom - top, sampleStride = checked(sampleWidth * 4);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(-left, -top));
            context.DrawDrawing(composition);
            context.Pop();
        }
        var sampled = new RenderTargetBitmap(sampleWidth, sampleHeight, 96, 96, PixelFormats.Pbgra32);
        sampled.Render(visual);
        var converted = new FormatConvertedBitmap(sampled, PixelFormats.Bgra32, null, 0);
        var block = annotation.Kind == AnnotationKind.Mosaic
            ? Math.Clamp((int)Math.Ceiling(annotation.StrokeWidth * 4), 12, 96)
            : Math.Clamp((int)Math.Ceiling(annotation.StrokeWidth * 2), 8, 64);
        var width = (right - left + block - 1) / block;
        var height = (bottom - top + block - 1) / block;
        var pixels = new byte[checked(width * height * 4)];
        // Copy one reduction-block row at a time; retain full-region rendering to
        // preserve WPF interpolation across block boundaries.
        var sourcePixels = new byte[checked(sampleStride * Math.Min(block, sampleHeight))];
        for (var row = 0; row < height; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int rowHeight = Math.Min(block, sampleHeight - row * block);
            converted.CopyPixels(new Int32Rect(0, row * block, sampleWidth, rowHeight), sourcePixels, sampleStride, 0);
            for (var column = 0; column < width; column++)
            {
                // Blocks are at most 96 x 96. Sum each contiguous span once.
                int b = 0, g = 0, r = 0;
                int start = column * block, span = Math.Min(block, sampleWidth - start);
                int count = rowHeight * span;
                for (var y = 0; y < rowHeight; y++)
                {
                    int offset = y * sampleStride + start * 4, end = offset + span * 4;
                    for (; offset < end; offset += 4)
                    {
                        b += sourcePixels[offset]; g += sourcePixels[offset + 1]; r += sourcePixels[offset + 2];
                    }
                }
                var output = (row * width + column) * 4;
                pixels[output] = (byte)(b / count); pixels[output + 1] = (byte)(g / count);
                pixels[output + 2] = (byte)(r / count); pixels[output + 3] = 255;
            }
        }
        // Blur starts with irreversible block reduction, then smooths the reduced grid. No original pixels are embedded.
        if (annotation.Kind == AnnotationKind.Blur) pixels = SmoothGrid(pixels, width, height);
        cancellationToken.ThrowIfCancellationRequested();
        var patch = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        patch.Freeze();
        if (maskCache.Remove(annotation.Id, out var previous))
            maskCacheBytes -= (long)previous.Bitmap.PixelWidth * previous.Bitmap.PixelHeight * 4;
        if (maskCacheBytes + pixels.Length > MaximumMaskCacheBytes || maskCache.Count >= AnnotationDocument.MaximumObjects)
        {
            maskCache.Clear();
            maskCacheBytes = 0;
        }
        maskCache[annotation.Id] = (prefix.ToArray(), annotation, patch);
        maskCacheBytes += pixels.Length;
        return patch;
    }

    private static byte[] SmoothGrid(byte[] source, int width, int height)
    {
        var result = new byte[source.Length];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        for (var channel = 0; channel < 4; channel++)
        {
            var sum = 0;
            var count = 0;
            for (var dy = Math.Max(0, y - 1); dy <= Math.Min(height - 1, y + 1); dy++)
            for (var dx = Math.Max(0, x - 1); dx <= Math.Min(width - 1, x + 1); dx++)
            { sum += source[(dy * width + dx) * 4 + channel]; count++; }
            result[(y * width + x) * 4 + channel] = (byte)(sum / count);
        }
        return result;
    }

    private static void DrawArrowHead(DrawingContext context, Brush brush, Point start, Point end, double thickness)
    {
        if (!AnnotationHitGeometry.TryArrowHead(start, end, thickness, out var left, out var right)) return;
        var path = new StreamGeometry();
        using (var drawing = path.Open())
        {
            drawing.BeginFigure(end, true, true);
            drawing.LineTo(left, true, false);
            drawing.LineTo(right, true, false);
        }
        path.Freeze();
        context.DrawGeometry(brush, null, path);
    }

    private static FormattedText CreateText(string value, string family, double size, Brush brush, FontWeight weight) =>
        new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal), size, brush, 1);

    internal static Rect ToRect(AnnotationRect bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    private static Point PointAt(AnnotationObject annotation, AnnotationPoint point) =>
        AnnotationHitGeometry.PointAt(annotation, point);
}
