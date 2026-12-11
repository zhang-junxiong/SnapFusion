using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Editor;
using Xunit;

namespace SnapFusion.Tests.Integration;

public sealed class AnnotationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task UneditedExportPreservesEveryAlphaAndRgbByte(bool undoAnnotation) => RunSta(() =>
    {
        byte[] bytes = new byte[256 * 2 * 4];
        for (int pixel = 0; pixel < 512; pixel++)
        {
            bytes[pixel * 4] = (byte)(pixel * 17 + 11);
            bytes[pixel * 4 + 1] = (byte)(pixel * 31 + 29);
            bytes[pixel * 4 + 2] = (byte)(pixel * 7 + 93);
            bytes[pixel * 4 + 3] = (byte)pixel;
        }
        var source = BitmapSource.Create(256, 2, 144, 144, PixelFormats.Bgra32, null, bytes, 256 * 4);
        source.Freeze();
        var document = new AnnotationDocument(256, 2);
        if (undoAnnotation)
        {
            document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(1, 0, 12, 2)));
            document.Undo();
        }
        Assert.False(document.HasEdits);
        var result = new AnnotationRenderer(source).Render(document);
        Assert.True(result.IsFrozen);
        Assert.NotSame(source, result);
        Assert.Equal(96, result.DpiX);
        Assert.Equal(96, result.DpiY);
        byte[] actual = Pixels(result);
        int visibleColorChanges = Enumerable.Range(0, bytes.Length).Count(index => index % 4 != 3 && bytes[index / 4 * 4 + 3] > 0 && bytes[index] != actual[index]);
        Assert.True(visibleColorChanges == 0, $"Nonzero-alpha color bytes changed: {visibleColorChanges}");
        Assert.Equal(bytes, actual);
    });

    [Fact]
    public Task UneditedExportDropsSourceFileMetadata() => RunSta(() =>
    {
        var metadata = new BitmapMetadata("png");
        metadata.SetQuery("/tEXt/{str=Comment}", "private-source-comment");
        var source = BitmapFrame.Create(Pattern(8, 8), null, metadata, null);
        Assert.Equal("private-source-comment", ((BitmapMetadata)source.Metadata).GetQuery("/tEXt/{str=Comment}"));
        var output = new AnnotationRenderer(source).Render(new AnnotationDocument(8, 8));
        var decoded = PngRoundTrip(output);
        Assert.Equal(Pixels(source), Pixels(decoded));
        Assert.NotEqual("private-source-comment", (decoded as BitmapFrame)?.Metadata is BitmapMetadata saved ? saved.GetQuery("/tEXt/{str=Comment}") : null);
    });

    [Fact]
    public Task TenUndoRedoOperationsRestoreExactExportPixels() => RunSta(() =>
    {
        var original = Pattern(180, 140);
        var renderer = new AnnotationRenderer(original);
        var document = new AnnotationDocument(180, 140);
        var baseline = Pixels(renderer.Render(document));
        for (var index = 0; index < 10; index++)
            document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(5 + index * 8, 5 + index * 6, 42, 36)));
        var edited = Pixels(renderer.Render(document));
        Assert.False(baseline.SequenceEqual(edited));
        for (var index = 0; index < 10; index++) document.Undo();
        Assert.Empty(document.Items);
        Assert.False(document.HasEdits);
        Assert.Equal(baseline, Pixels(renderer.Render(document)));
        for (var index = 0; index < 10; index++) document.Redo();
        Assert.Equal(10, document.Items.Count);
        Assert.Equal(edited, Pixels(renderer.Render(document)));
    });

    [Theory]
    [InlineData(AnnotationKind.Arrow)]
    [InlineData(AnnotationKind.Line)]
    [InlineData(AnnotationKind.Rectangle)]
    [InlineData(AnnotationKind.Ellipse)]
    [InlineData(AnnotationKind.Pen)]
    [InlineData(AnnotationKind.Text)]
    [InlineData(AnnotationKind.Number)]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task EveryToolChangesActualExportedPixels(AnnotationKind kind) => RunSta(() =>
    {
        var original = Pattern(128, 96);
        var renderer = new AnnotationRenderer(original);
        var document = new AnnotationDocument(128, 96);
        var baseline = Pixels(renderer.Render(document));
        document.Add(Shape(kind, new AnnotationRect(20, 16, 72, 52)));
        var exported = renderer.Render(document);
        Assert.Equal(128, exported.PixelWidth);
        Assert.Equal(96, exported.PixelHeight);
        Assert.True(exported.IsFrozen);
        var renderedPixels = Pixels(exported);
        Assert.True(baseline.Where((value, index) => value != renderedPixels[index]).Take(4).Count() >= 4,
            $"{kind} did not change real image pixels.");
        Assert.Equal(Pixels(exported), Pixels(PngRoundTrip(exported)));
    });

    [Fact]
    public Task MovingResizingStylingAndDeletingAreUndoable() => RunSta(() =>
    {
        var original = Pattern(160, 120);
        var originalPixels = Pixels(original);
        var renderer = new AnnotationRenderer(original);
        var document = new AnnotationDocument(160, 120);
        var item = Shape(AnnotationKind.Arrow, new AnnotationRect(10, 10, 45, 28));
        document.Add(item);
        var before = Pixels(renderer.Render(document));
        var transformed = document.Items[0] with
        {
            Bounds = new AnnotationRect(55, 44, 80, 60), Color = "#2563EB", StrokeWidth = 8,
            FontFamily = "Consolas", FontSize = 32
        };
        document.Replace(transformed);
        var after = Pixels(renderer.Render(document));
        Assert.False(before.SequenceEqual(after));
        Assert.Equal(transformed.Bounds, document.Items[0].Bounds);
        document.Delete(item.Id);
        Assert.Empty(document.Items);
        document.Undo();
        Assert.Equal(after, Pixels(renderer.Render(document)));
        document.Undo();
        Assert.Equal(before, Pixels(renderer.Render(document)));
        Assert.Equal(originalPixels, Pixels(original));
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task PrivacyMasksReplaceSemitransparentPixelsIncludingFractionalEdges(AnnotationKind kind) => RunSta(() =>
    {
        var original = Pattern(80, 64, alpha: 128);
        var sourcePixels = Pixels(original);
        var document = new AnnotationDocument(80, 64);
        document.Add(Shape(kind, new AnnotationRect(17.25, 11.25, 40.5, 32.5)));
        Assert.True(document.ContainsPrivacyMask);
        var exported = PngRoundTrip(new AnnotationRenderer(original).Render(document));
        var pixels = Pixels(exported);
        for (var y = 11; y < 44; y++)
        for (var x = 17; x < 58; x++)
            Assert.Equal(255, pixels[(y * 80 + x) * 4 + 3]);
        Assert.Equal(128, pixels[(10 * 80 + 16) * 4 + 3]);
        var center = (24 * 80 + 32) * 4;
        Assert.NotEqual(sourcePixels[center], pixels[center]);
        Assert.Equal(sourcePixels, Pixels(original));
        Assert.Equal(80, exported.PixelWidth);
        Assert.Equal(64, exported.PixelHeight);
    });

    [Fact]
    public Task SerializableDocumentRoundTripPreservesAllToolPixels() => RunSta(() =>
    {
        var original = Pattern(192, 160);
        var document = new AnnotationDocument(192, 160);
        foreach (var kind in Enum.GetValues<AnnotationKind>())
            document.Add(Shape(kind, new AnnotationRect(16 + (int)kind * 8, 12 + (int)kind * 8, 58, 42)));
        var json = document.ToJson();
        using (var parsed = JsonDocument.Parse(json))
        {
            Assert.Equal(AnnotationDocument.CurrentSchemaVersion, parsed.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.False(parsed.RootElement.TryGetProperty("pixels", out _));
        }
        var restored = AnnotationDocument.FromJson(json);
        Assert.Equal(document.Items.Count, restored.Items.Count);
        Assert.Equal(document.Items.Select(x => x.Id), restored.Items.Select(x => x.Id));
        Assert.Equal("SnapFusion 中文", restored.Items.Single(x => x.Kind == AnnotationKind.Text).Text);
        Assert.Equal(Pixels(new AnnotationRenderer(original).Render(document)), Pixels(new AnnotationRenderer(original).Render(restored)));
        Assert.Throws<JsonException>(() => AnnotationDocument.FromJson(json.Replace("\"schemaVersion\":3", "\"schemaVersion\":999", StringComparison.Ordinal)));
    });

    [Fact]
    public Task InvalidExternalAnnotationsAreRejectedWithoutChangingHistory() => RunSta(() =>
    {
        var document = new AnnotationDocument(128, 96);
        var valid = Shape(AnnotationKind.Rectangle, new AnnotationRect(10, 10, 50, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Add(valid with { Bounds = new AnnotationRect(-1, 0, 20, 20) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Add(valid with { Bounds = new AnnotationRect(0, 0, double.NaN, 20) }));
        Assert.Throws<ArgumentException>(() => document.Add(valid with { Color = "red" }));
        Assert.Throws<ArgumentException>(() => document.Add(valid with { FontFamily = "https://example.invalid/font/#Remote" }));
        Assert.Throws<ArgumentException>(() => document.Add(valid with { Kind = AnnotationKind.Pen, Points = Enumerable.Repeat(new AnnotationPoint(0, 0), 8193).ToArray() }));
        Assert.Empty(document.Items);
        Assert.False(document.CanUndo);
    });

    [Fact]
    public Task CallerCannotMutateStoredPathAndHistoryIsBounded() => RunSta(() =>
    {
        var points = new[] { new AnnotationPoint(0, 0), new AnnotationPoint(1, 1) };
        var document = new AnnotationDocument(64, 64);
        document.Add(Shape(AnnotationKind.Pen, new AnnotationRect(5, 5, 20, 20)) with { Points = points });
        points[0] = new AnnotationPoint(1, 0);
        Assert.Equal(new AnnotationPoint(0, 0), document.Items[0].Points[0]);
        for (var index = 0; index < 104; index++) document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(10, 10, 20, 20)));
        var undos = 0;
        while (document.CanUndo) { document.Undo(); undos++; }
        Assert.Equal(100, undos);
        Assert.Equal(5, document.Items.Count);
    });

    [Fact]
    public Task PrivacySamplingBudgetRejectsExcessiveRepeatedFullImageWork() => RunSta(() =>
    {
        var document = new AnnotationDocument(4096, 4096);
        for (var index = 0; index < 4; index++) document.Add(Shape(AnnotationKind.Blur, new AnnotationRect(0, 0, 4096, 4096)));
        Assert.Throws<InvalidOperationException>(() => document.Add(Shape(AnnotationKind.Blur, new AnnotationRect(0, 0, 4096, 4096))));
        Assert.Equal(4, document.Items.Count);
    });

    [Fact]
    public Task EditorViewExportsDocumentAndRunsUndoRedoCommands() => RunSta(() =>
    {
        var view = new EditorView(Pattern(128, 96));
        view.Document.Add(Shape(AnnotationKind.Mosaic, new AnnotationRect(16, 12, 64, 48)));
        Assert.True(view.HasEdits);
        Assert.True(view.ContainsPrivacyMask);
        var rendered = Pixels(view.Export());
        ApplicationCommands.Undo.Execute(null, view);
        Assert.False(view.HasEdits);
        Assert.False(view.ContainsPrivacyMask);
        ApplicationCommands.Redo.Execute(null, view);
        Assert.Equal(rendered, Pixels(view.Export()));
        view.Measure(new Size(820, 600));
        view.Arrange(new Rect(0, 0, 820, 600));
        view.UpdateLayout();
        var ui = new RenderTargetBitmap(820, 600, 96, 96, PixelFormats.Pbgra32);
        ui.Render(view);
        Assert.Equal(820, ui.PixelWidth);
    });

    [Fact]
    public Task WrappedChineseAndLongerTextEditsGrowToVisibleMeasuredHeight() => RunSta(() =>
    {
        const int width = 640, height = 480;
        var item = Shape(AnnotationKind.Text, new AnnotationRect(20, 400, 320, 24)) with
        { Text = new string('文', 40), FontSize = 24 };
        var fitted = AnnotationLayout.FitText(item, width, height);
        Assert.True(fitted.Bounds.Height > 48, "Wrapped Chinese text must occupy multiple measured lines.");
        Assert.True(fitted.Bounds.Bottom <= height);
        var document = new AnnotationDocument(width, height);
        document.Add(fitted);
        var white = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        var original = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, white, width * 4);
        var pixels = Pixels(new AnnotationRenderer(original).Render(document));
        var redPixelsBelowFirstLine = 0;
        for (var y = (int)fitted.Bounds.Y + 48; y < (int)fitted.Bounds.Bottom; y++)
        for (var x = (int)fitted.Bounds.X; x < (int)fitted.Bounds.Right; x++)
        {
            var offset = (y * width + x) * 4;
            if (pixels[offset + 2] > 150 && pixels[offset + 1] < 140) redPixelsBelowFirstLine++;
        }
        Assert.True(redPixelsBelowFirstLine > 0, "Wrapped lines must be present in actual exported pixels.");
        var longer = AnnotationLayout.FitText(fitted with { Text = new string('文', 80) + "\n第三段文字" }, width, height);
        Assert.True(longer.Bounds.Height > fitted.Bounds.Height);
        Assert.True(longer.Bounds.Bottom <= height);
        document.Replace(longer);
        Assert.Equal(longer.Text, document.Items[0].Text);
        Assert.Throws<InvalidOperationException>(() => AnnotationLayout.FitText(item with { Text = new string('文', 4096), FontSize = 200 }, width, height));
    });

    [Fact]
    public Task ExportCommitsUnfocusedStyleInputsAndUndoDoesNotReapplyThem() => RunSta(() =>
    {
        var view = new EditorView(Pattern(128, 96));
        var item = Shape(AnnotationKind.Rectangle, new AnnotationRect(20, 20, 60, 40));
        view.Document.Add(item);
        var surface = PrivateField<object>(view, "surface");
        surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        var color = PrivateField<TextBox>(view, "colorBox");
        var thickness = PrivateField<ComboBox>(view, "thicknessBox");
        color.Text = "#2563EB";
        thickness.Text = "8";
        // No Enter or lost-focus event: saving immediately must still commit both editable values.
        view.Export();
        Assert.Equal("#2563EB", view.Document.Items[0].Color);
        Assert.Equal(8, view.Document.Items[0].StrokeWidth);
        view.Document.Undo();
        view.Export();
        Assert.Equal(item.Color, view.Document.Items[0].Color);
        Assert.Equal(item.StrokeWidth, view.Document.Items[0].StrokeWidth);
        color.Text = "#ZZZZZZ";
        Assert.Throws<InvalidOperationException>(() => view.Export());
        Assert.Equal(item.Color, view.Document.Items[0].Color);
    });

    [Fact]
    public Task FailedMaskCommitContinuesBlockingExportAfterMouseReleaseUntilRepaired() => RunSta(() =>
    {
        var view = new EditorView(Pattern(64, 64));
        for (var index = 0; index < AnnotationDocument.MaximumObjects; index++)
            view.Document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(4, 4, 24, 24)));
        var mask = Shape(AnnotationKind.Mosaic, new AnnotationRect(16, 16, 24, 24));
        var surface = PrivateField<object>(view, "surface");
        // Arrange the same pending gesture state used by mouse-up, without moving the user's system cursor.
        var surfaceType = surface.GetType();
        surfaceType.GetField("preview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(surface, mask);
        var gesture = surfaceType.GetField("gesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        gesture.SetValue(surface, Enum.Parse(gesture.FieldType, "Draw"));
        Assert.False((bool)surfaceType.GetMethod("CompleteInteraction")!.Invoke(surface, null)!);
        Assert.Throws<InvalidOperationException>(() => view.Export());
        Assert.Equal(AnnotationDocument.MaximumObjects, view.Document.Items.Count);
        Assert.True(view.ContainsPrivacyMask);
        view.Document.Delete(view.Document.Items[0].Id);
        var exported = view.Export();
        Assert.Contains(view.Document.Items, x => x.Id == mask.Id);
        Assert.Equal(AnnotationDocument.MaximumObjects, view.Document.Items.Count);
        Assert.Equal(64, exported.PixelWidth);
    });

    private static T PrivateField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static AnnotationObject Shape(AnnotationKind kind, AnnotationRect bounds) => new()
    {
        Kind = kind, Bounds = bounds, StrokeWidth = 3, FontSize = 18, Text = "SnapFusion 中文", Number = 7,
        Points = kind is AnnotationKind.Pen or AnnotationKind.Highlighter or AnnotationKind.Smudge
            ? [new AnnotationPoint(0, .8), new AnnotationPoint(.3, .1), new AnnotationPoint(.65, .9), new AnnotationPoint(1, .2)]
            : Array.Empty<AnnotationPoint>()
    };

    private static BitmapSource Pattern(int width, int height, byte alpha = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = (byte)((x + y) % 2 == 0 ? 0 : 255);
            var offset = (y * width + x) * 4;
            pixels[offset] = value; pixels[offset + 1] = value; pixels[offset + 2] = value; pixels[offset + 3] = alpha;
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();
        return source;
    }

    private static byte[] Pixels(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    private static BitmapSource PngRoundTrip(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        var decoded = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        decoded.Freeze();
        return decoded;
    }

    private static async Task RunSta(Action body)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { body(); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "SnapFusion annotation test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
