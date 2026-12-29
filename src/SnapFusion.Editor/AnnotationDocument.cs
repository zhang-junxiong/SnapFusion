using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFusion.Editor;

/// <summary>Non-destructive bounded command history. A completed gesture is one undo operation.</summary>
public sealed class AnnotationDocument
{
    public const int CurrentSchemaVersion = 3;
    public const int MaximumObjects = 500;
    public const int MaximumPointsPerObject = 8192;
    public const int MaximumTotalPoints = 65536;
    public const int MaximumUndoSteps = 100;
    public const long MaximumImageBytes = 128L * 1024 * 1024;
    public const long MaximumPrivacySamplePixels = 64L * 1024 * 1024;
    public const int MaximumMagnifiers = 16;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 12,
        Converters = { new JsonStringEnumConverter<AnnotationKind>() }
    };
    private List<AnnotationObject> items = [];
    private sealed record Snapshot(AnnotationObject[] Items, ImagePresentation Presentation);
    private List<Snapshot> undo = [];
    private List<Snapshot> redo = [];

    public AnnotationDocument(int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || (long)imageWidth * imageHeight > MaximumImageBytes / 4)
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "图片为空或超过 128 MiB 像素限制。");
        ImageWidth = imageWidth;
        ImageHeight = imageHeight;
    }

    public int ImageWidth { get; private set; }
    public int ImageHeight { get; private set; }
    public ImagePresentation Presentation { get; private set; } = new();
    public int OutputWidth => Presentation.OutputSize(ImageWidth, ImageHeight).Width;
    public int OutputHeight => Presentation.OutputSize(ImageWidth, ImageHeight).Height;
    public IReadOnlyList<AnnotationObject> Items => items.AsReadOnly();
    public AnnotationObject? HitTest(System.Windows.Point point, double slop) => AnnotationHitGeometry.Topmost(items, point, slop);
    public bool HasEdits => items.Count > 0 || Presentation != new ImagePresentation();
    public bool ContainsPrivacyMask => items.Any(x => x.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Smudge);
    public int NextNumber() =>
        items.Where(item => item.Kind == AnnotationKind.Number).Select(item => item.Number).DefaultIfEmpty(0).Max() + 1;

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public event EventHandler? Changed;
    internal long Revision { get; private set; }

    internal AnnotationDocument CopyForRendering() => new(ImageWidth, ImageHeight)
    {
        // Stored annotations and their point collections are immutable validated copies.
        items = items.ToList(), Presentation = Presentation, Revision = Revision
    };

    /// <summary>Validated, preallocated canvas/range change. Preparing it never changes this document.</summary>
    public sealed class CanvasExpansion
    {
        internal CanvasExpansion(AnnotationDocument owner, long revision, AnnotationDocument prepared)
        { Owner = owner; Revision = revision; Prepared = prepared; }
        internal AnnotationDocument Owner { get; }
        internal long Revision { get; }
        internal AnnotationDocument Prepared { get; }
    }

    /// <summary>
    /// Extends the source canvas without moving annotations in physical space. All historical crops
    /// are rebased too; an old null crop must keep meaning the old full image, not the enlarged image.
    /// The output crop is one normal edit, including the normal clearing of an obsolete redo branch.
    /// </summary>
    public CanvasExpansion PrepareCanvasExpansion(int width, int height, int offsetX, int offsetY, ImageCrop outputCrop)
    {
        if (offsetX < 0 || offsetY < 0 || (long)offsetX + ImageWidth > width || (long)offsetY + ImageHeight > height)
            throw new ArgumentOutOfRangeException(nameof(offsetX), "扩展画布必须完整保留原图范围。");
        // This validates the 128 MiB source limit before any snapshot allocation.
        var prepared = new AnnotationDocument(width, height);
        bool expanded = width != ImageWidth || height != ImageHeight || offsetX != 0 || offsetY != 0;

        ImagePresentation RebasePresentation(ImagePresentation presentation)
        {
            if (!expanded) return presentation;
            ImageCrop crop = presentation.SourceArea(ImageWidth, ImageHeight);
            var result = presentation with { Crop = new ImageCrop(checked(crop.X + offsetX), checked(crop.Y + offsetY), crop.Width, crop.Height) };
            result.Validate(width, height);
            return result;
        }

        AnnotationObject RebaseObject(AnnotationObject annotation) => !expanded ? annotation : annotation with
        {
            // Points are immutable normalized positions inside Bounds, and must not be translated.
            Bounds = annotation.Bounds with { X = annotation.Bounds.X + offsetX, Y = annotation.Bounds.Y + offsetY }
        };
        Snapshot RebaseSnapshot(Snapshot snapshot) => new(snapshot.Items.Select(RebaseObject).ToArray(), RebasePresentation(snapshot.Presentation));

        ImagePresentation previous = RebasePresentation(Presentation);
        ImagePresentation next = previous with { Crop = outputCrop };
        next.Validate(width, height);
        prepared.items = items.Select(RebaseObject).ToList();
        prepared.Presentation = previous;
        prepared.undo = undo.Select(RebaseSnapshot).ToList();
        prepared.redo = redo.Select(RebaseSnapshot).ToList();
        prepared.SetPresentation(next);
        return new CanvasExpansion(this, Revision, prepared);
    }

    /// <summary>Commits a prepared change on the same editing thread, preserving document identity and subscriptions.</summary>
    public void ApplyCanvasExpansion(CanvasExpansion expansion)
    {
        ArgumentNullException.ThrowIfNull(expansion);
        if (!ReferenceEquals(expansion.Owner, this) || expansion.Revision != Revision)
            throw new InvalidOperationException("范围调整准备已过期，请重新调整。");
        var prepared = expansion.Prepared;
        // Every collection and pixel-dependent validation was prepared before this point.
        ImageWidth = prepared.ImageWidth; ImageHeight = prepared.ImageHeight;
        items = prepared.items; undo = prepared.undo; redo = prepared.redo;
        Presentation = prepared.Presentation;
        OnChanged();
    }

    public void SetPresentation(ImagePresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        presentation.Validate(ImageWidth, ImageHeight);
        if (Presentation == presentation) return;
        SaveUndo();
        Presentation = presentation;
        OnChanged();
    }

    public void Crop(ImageCrop crop) => SetPresentation(Presentation with { Crop = crop });
    public void RotateClockwise() => SetPresentation(Presentation with { QuarterTurns = (Presentation.QuarterTurns + 1) % 4 });

    public void Add(AnnotationObject annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (items.Count >= MaximumObjects) throw new InvalidOperationException("标注达到 500 个上限，请删除部分对象后继续。");
        if (items.Any(x => x.Id == annotation.Id)) throw new ArgumentException("标注 ID 重复。", nameof(annotation));
        var safe = ValidateAndCopy(annotation);
        ValidatePointBudget(items.Sum(x => x.Points.Count) + safe.Points.Count);
        ValidatePrivacyBudget(items.Append(safe));
        SaveUndo();
        items.Add(safe);
        OnChanged();
    }

    /// <summary>Apply one compound gesture (for example a multi-line highlight) atomically.</summary>
    public void AddRange(IReadOnlyList<AnnotationObject> additions)
    {
        ArgumentNullException.ThrowIfNull(additions);
        if (additions.Count == 0) return;
        if (additions.Count > MaximumObjects - items.Count)
            throw new InvalidOperationException("标注总数超过 500 个，请减少选中的行数。");
        var validated = new List<AnnotationObject>(items.Count + additions.Count);
        validated.AddRange(items);
        var ids = items.Select(x => x.Id).ToHashSet();
        int points = items.Sum(x => x.Points.Count);
        foreach (var annotation in additions)
        {
            ArgumentNullException.ThrowIfNull(annotation);
            if (!ids.Add(annotation.Id)) throw new ArgumentException("标注 ID 重复。", nameof(additions));
            var safe = ValidateAndCopy(annotation);
            ValidatePointBudget(points += safe.Points.Count);
            validated.Add(safe);
        }
        ValidatePrivacyBudget(validated);
        SaveUndo();
        items = validated;
        OnChanged();
    }

    public void Replace(AnnotationObject annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var index = items.FindIndex(x => x.Id == annotation.Id);
        if (index < 0) throw new ArgumentException("无法修改已删除的标注。", nameof(annotation));
        if (items[index] == annotation) return;
        var safe = ValidateAndCopy(annotation);
        ValidatePointBudget(items.Sum(x => x.Points.Count) - items[index].Points.Count + safe.Points.Count);
        ValidatePrivacyBudget(items.Select(x => x.Id == safe.Id ? safe : x));
        SaveUndo();
        items[index] = safe;
        OnChanged();
    }

    public void Delete(Guid id)
    {
        var index = items.FindIndex(x => x.Id == id);
        if (index < 0) return;
        SaveUndo();
        items.RemoveAt(index);
        OnChanged();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        PushSnapshot(redo, new Snapshot(items.ToArray(), Presentation));
        items = undo[^1].Items.ToList();
        Presentation = undo[^1].Presentation;
        undo.RemoveAt(undo.Count - 1);
        OnChanged();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        PushSnapshot(undo, new Snapshot(items.ToArray(), Presentation));
        items = redo[^1].Items.ToList();
        Presentation = redo[^1].Presentation;
        redo.RemoveAt(redo.Count - 1);
        OnChanged();
    }

    public string ToJson()
    {
        // Choose the oldest schema capable of representing the actual document.
        var extended = Presentation != new ImagePresentation() || items.Any(x => x.Kind is AnnotationKind.Smudge or AnnotationKind.Magnify);
        int schema = items.Any(x => x.Kind == AnnotationKind.Highlighter) ? CurrentSchemaVersion : extended ? 2 : 1;
        return JsonSerializer.Serialize(new AnnotationDocumentData(schema, ImageWidth, ImageHeight, items.ToArray(), extended ? Presentation : null), JsonOptions);
    }

    public static AnnotationDocument FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 8 * 1024 * 1024) throw new ArgumentException("标注数据超过大小上限。", nameof(json));
        var data = JsonSerializer.Deserialize<AnnotationDocumentData>(json, JsonOptions)
            ?? throw new JsonException("标注数据为空。");
        if (data.SchemaVersion is < 1 or > CurrentSchemaVersion) throw new JsonException("不支持此标注数据版本。");
        if (data.Items is null || data.Items.Length > MaximumObjects) throw new JsonException("标注对象数量无效。");
        var document = new AnnotationDocument(data.ImageWidth, data.ImageHeight);
        var presentation = data.Presentation ?? new ImagePresentation();
        presentation.Validate(data.ImageWidth, data.ImageHeight);
        if (data.SchemaVersion == 1 && (presentation != new ImagePresentation() || data.Items.Any(x => x?.Kind is AnnotationKind.Smudge or AnnotationKind.Magnify)))
            throw new JsonException("新编辑功能需要标注数据版本 2。");
        if (data.SchemaVersion < 3 && data.Items.Any(x => x?.Kind == AnnotationKind.Highlighter))
            throw new JsonException("荧光笔需要标注数据版本 3。");
        document.Presentation = presentation;
        var seen = new HashSet<Guid>();
        foreach (var item in data.Items)
        {
            var safe = document.ValidateAndCopy(item);
            if (!seen.Add(safe.Id)) throw new JsonException("标注 ID 重复。");
            document.items.Add(safe);
        }
        ValidatePointBudget(document.items.Sum(x => x.Points.Count));
        ValidatePrivacyBudget(document.items);
        return document;
    }

    private AnnotationObject ValidateAndCopy(AnnotationObject annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var bounds = annotation.Bounds;
        if (annotation.Id == Guid.Empty || !Enum.IsDefined(annotation.Kind)) throw new ArgumentException("标注类型或 ID 无效。");
        if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.X < 0 || bounds.Y < 0 || bounds.Width < 1 || bounds.Height < 1 || bounds.Right > ImageWidth + 0.001 || bounds.Bottom > ImageHeight + 0.001)
            throw new ArgumentOutOfRangeException(nameof(annotation), "标注范围必须在图片内。");
        if (!IsValidColor(annotation.Color)) throw new ArgumentException("颜色需为 #RRGGBB 格式。");
        if (!double.IsFinite(annotation.StrokeWidth) || annotation.StrokeWidth is < 1 or > 64 ||
            !double.IsFinite(annotation.FontSize) || annotation.FontSize is < 6 or > 200)
            throw new ArgumentOutOfRangeException(nameof(annotation), "线宽或字号超出范围。");
        if (annotation.Text is null || annotation.Text.Length > 4096 || !IsValidFontFamily(annotation.FontFamily) || annotation.Number is < 1 or > 99999)
            throw new ArgumentException("文字、字体或编号无效。");
        if (annotation.Points is null || annotation.Points.Count > MaximumPointsPerObject ||
            (annotation.Kind is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge && annotation.Points.Count < 2))
            throw new ArgumentException("画笔点数无效或超过 8192 点上限。");
        var points = annotation.Points.ToArray();
        if (points.Any(x => !double.IsFinite(x.X) || !double.IsFinite(x.Y) || x.X is < 0 or > 1 || x.Y is < 0 or > 1))
            throw new ArgumentException("路径点必须是 0 到 1 的有限相对坐标。");
        return annotation with { Color = annotation.Color.ToUpperInvariant(), Points = Array.AsReadOnly(points) };
    }

    public static bool IsValidColor(string? color) => color is { Length: 7 } && color[0] == '#' && color.AsSpan(1).ToArray().All(Uri.IsHexDigit);
    public static bool IsValidFontFamily(string? family) => !string.IsNullOrWhiteSpace(family) && family.Length <= 128 &&
        !family.Any(char.IsControl) && !family.Any(x => x is '/' or '\\' or ':' or '#' or '%');

    private static void ValidatePrivacyBudget(IEnumerable<AnnotationObject> annotations)
    {
        var all = annotations.ToArray();
        if (all.Count(x => x.Kind == AnnotationKind.Magnify) > MaximumMagnifiers)
            throw new InvalidOperationException("局部放大最多 16 个，请删除部分放大对象。");
        var pixels = all.Where(x => x.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Magnify)
            .Sum(x => (long)(Math.Ceiling(x.Bounds.Right) - Math.Floor(x.Bounds.X)) *
                      (long)(Math.Ceiling(x.Bounds.Bottom) - Math.Floor(x.Bounds.Y)));
        if (pixels > MaximumPrivacySamplePixels)
            throw new InvalidOperationException("遮挡区域累计超过处理上限，请缩小或删除重复遮挡区域。");
    }

    private static void ValidatePointBudget(int count)
    {
        if (count > MaximumTotalPoints) throw new InvalidOperationException("标注路径总点数达到上限，请删除部分画笔对象。");
    }

    private void SaveUndo()
    {
        PushSnapshot(undo, new Snapshot(items.ToArray(), Presentation));
        redo.Clear();
    }

    private static void PushSnapshot(List<Snapshot> stack, Snapshot snapshot)
    {
        if (stack.Count == MaximumUndoSteps) stack.RemoveAt(0);
        stack.Add(snapshot);
    }

    private void OnChanged() { Revision++; Changed?.Invoke(this, EventArgs.Empty); }
}
