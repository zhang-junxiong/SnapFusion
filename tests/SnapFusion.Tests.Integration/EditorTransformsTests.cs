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

public sealed class EditorTransformsTests
{
    [Fact]
    public Task SelectingAndCancellingFractionalPropertiesPreservesExactCommittedValues() => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        view.Document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(5, 5, 20, 15)) with { StrokeWidth = 3.125, FontSize = 24.625 });
        var item = Assert.Single(view.Document.Items);
        var surface = Field<object>(view, "surface"); surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        Assert.False(view.HasPendingEdits);
        view.Export(); Assert.Same(item, Assert.Single(view.Document.Items));
        Field<ComboBox>(view, "thicknessBox").Text = "invalid";
        Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("3.125", Field<ComboBox>(view, "thicknessBox").Text);
        Assert.Equal("24.625", Field<ComboBox>(view, "fontSizeBox").Text);
        view.Export(); Assert.Same(item, Assert.Single(view.Document.Items));
    });
    [Theory]
    [InlineData("colorBox", "#112233")]
    [InlineData("colorBox", "#ZZZZZZ")]
    [InlineData("thicknessBox", "12")]
    [InlineData("thicknessBox", "bad")]
    [InlineData("fontSizeBox", "36")]
    [InlineData("fontSizeBox", "NaN")]
    [InlineData("fontFamilyBox", "Arial")]
    [InlineData("fontFamilyBox", "https://invalid/font")]
    public Task UncommittedSelectedObjectPropertiesArePendingUntilExplicitCancel(string field, string value) => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        var item = Shape(AnnotationKind.Rectangle, new AnnotationRect(5, 5, 20, 15)); view.Document.Add(item); item = Assert.Single(view.Document.Items);
        var surface = Field<object>(view, "surface"); surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        Assert.False(view.HasPendingEdits);
        if (field == "colorBox") Field<TextBox>(view, field).Text = value; else Field<ComboBox>(view, field).Text = value;
        Assert.True(view.HasPendingEdits);
        Assert.Equal(item, Assert.Single(view.Document.Items)); // Reading pending state must not commit input.
        Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(view.HasPendingEdits); Assert.Equal(item, Assert.Single(view.Document.Items));
    });

    [Fact]
    public Task EquivalentPropertyFormattingAndUnselectedToolDefaultsAreNotPendingImageEdits() => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        var item = Shape(AnnotationKind.Rectangle, new AnnotationRect(5, 5, 20, 15)); view.Document.Add(item); item = Assert.Single(view.Document.Items);
        var surface = Field<object>(view, "surface"); surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        Field<TextBox>(view, "colorBox").Text = item.Color.ToLowerInvariant();
        Field<ComboBox>(view, "thicknessBox").Text = item.StrokeWidth.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        Field<ComboBox>(view, "fontSizeBox").Text = item.FontSize.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        Field<ComboBox>(view, "fontFamilyBox").Text = " " + item.FontFamily + " ";
        Assert.False(view.HasPendingEdits);
        surface.GetType().GetMethod("Select")!.Invoke(surface, [null]);
        Field<TextBox>(view, "colorBox").Text = "#ZZZZZZ";
        Assert.False(view.HasPendingEdits);
    });
    [Fact]
    public Task CancelButtonExitsCropModeAndPreservesCommittedPixels() => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        view.Document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(5, 5, 20, 15)));
        var expected = Snapshot(view.Export());
        typeof(EditorView).GetProperty("CropMode", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, true);
        var surface = Field<object>(view, "surface");
        surface.GetType().GetField("cropPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(surface, new AnnotationRect(10, 10, 30, 20));
        Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False((bool)typeof(EditorView).GetProperty("CropMode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!);
        Assert.Null(view.Document.Presentation.Crop);
        Equal(expected, view.Export());
    });

    [Fact]
    public Task CancelButtonDiscardsInvalidStyleAndRestoresExportWithoutRemovingCommittedEdits() => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        var item = Shape(AnnotationKind.Rectangle, new AnnotationRect(5, 5, 20, 15));
        view.Document.Add(item);
        var surface = Field<object>(view, "surface");
        surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        var expected = Snapshot(view.Export());
        Field<TextBox>(view, "colorBox").Text = "#ZZZZZZ";
        Field<ComboBox>(view, "thicknessBox").Text = "bad";
        Field<ComboBox>(view, "fontSizeBox").Text = "NaN";
        Field<ComboBox>(view, "fontFamilyBox").Text = "https://invalid/font";
        Assert.Throws<InvalidOperationException>(() => view.Export());
        Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Equal(expected, view.Export());
        Assert.Single(view.Document.Items);
        Assert.Equal(item.Color, Field<TextBox>(view, "colorBox").Text);
        view.Document.Undo(); Assert.Empty(view.Document.Items); // Cancel itself must not add an undo step.
    });

    [Theory]
    [InlineData("colorBox")]
    [InlineData("thicknessBox")]
    [InlineData("surface")]
    public Task EscapeFromEditorDescendantsCancelsCropAndInvalidStyle(string targetName) => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        var window = new Window { Content = view, Width = 900, Height = 700, ShowActivated = false };
        window.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        try
        {
            window.Show(); window.UpdateLayout();
            var expected = Snapshot(view.Export());
            typeof(EditorView).GetProperty("CropMode", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, true);
            Field<TextBox>(view, "colorBox").Text = "#ZZZZZZ";
            Assert.Throws<InvalidOperationException>(() => view.Export());
            var target = Field<UIElement>(view, targetName);
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(key); // Owned routed event, not global keyboard injection.
            Assert.True(key.Handled);
            Assert.False((bool)typeof(EditorView).GetProperty("CropMode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!);
            Equal(expected, view.Export());
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task CropExportsOnlySelectedPixelsAndLeavesImportedImageUntouched() => RunSta(() =>
    {
        var image = Pattern(20, 16);
        var source = Pixels(image);
        var document = new AnnotationDocument(20, 16);
        var renderer = new AnnotationRenderer(image);
        var baseline = renderer.Render(document);
        document.Crop(new ImageCrop(3, 5, 7, 6));
        var result = renderer.Render(document);
        Assert.Equal(7, result.PixelWidth); Assert.Equal(6, result.PixelHeight);
        for (var y = 0; y < 6; y++)
        for (var x = 0; x < 7; x++) Assert.Equal(Pixel(baseline, x + 3, y + 5), Pixel(result, x, y));
        Assert.Equal(source, Pixels(image));
        document.Undo(); Assert.Equal(Pixels(baseline), Pixels(renderer.Render(document)));
        document.Redo(); Assert.Equal(Pixels(result), Pixels(renderer.Render(document)));
    });

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public Task QuarterRotationsPreserveEveryPixelAndExpectedOrientation(int turns) => RunSta(() =>
    {
        var document = new AnnotationDocument(9, 6);
        var renderer = new AnnotationRenderer(Pattern(9, 6));
        var baseline = renderer.Render(document);
        for (var i = 0; i < turns; i++) document.RotateClockwise();
        var output = renderer.Render(document);
        Assert.Equal(turns % 2 == 0 ? 9 : 6, output.PixelWidth);
        Assert.Equal(turns % 2 == 0 ? 6 : 9, output.PixelHeight);
        for (var y = 0; y < 6; y++)
        for (var x = 0; x < 9; x++)
        {
            var p = document.Presentation.SourceToOutput(9, 6).Transform(new Point(x + .5, y + .5));
            Assert.Equal(Pixel(baseline, x, y), Pixel(output, (int)p.X, (int)p.Y));
        }
    });

    [Fact]
    public Task BackgroundAndBorderHaveExactDimensionsColorsAndTransparentOption() => RunSta(() =>
    {
        var document = new AnnotationDocument(10, 8);
        var renderer = new AnnotationRenderer(Pattern(10, 8));
        var original = renderer.Render(document);
        document.SetPresentation(new ImagePresentation { Padding = 3, BorderWidth = 2, BackgroundColor = "#112233", BorderColor = "#AABBCC" });
        var output = renderer.Render(document);
        Assert.Equal(20, output.PixelWidth); Assert.Equal(18, output.PixelHeight);
        Assert.Equal(new byte[] { 0xCC, 0xBB, 0xAA, 255 }, Pixel(output, 0, 0));
        Assert.Equal(new byte[] { 0x33, 0x22, 0x11, 255 }, Pixel(output, 3, 3));
        Assert.Equal(Pixel(original, 0, 0), Pixel(output, 5, 5));
        document.SetPresentation(document.Presentation with { BackgroundColor = null });
        Assert.Equal(0, Pixel(renderer.Render(document), 3, 3)[3]);
    });

    [Fact]
    public Task TenMixedEditsUndoAndRedoExactDimensionsAndPixels() => RunSta(() =>
    {
        var document = new AnnotationDocument(80, 64);
        var renderer = new AnnotationRenderer(Pattern(80, 64));
        var states = new List<(int Width, int Height, byte[] Pixels)> { Snapshot(renderer.Render(document)) };
        for (var i = 0; i < 10; i++)
        {
            if (i % 3 == 0) document.RotateClockwise();
            else if (i % 3 == 1) document.Crop(new ImageCrop(i, i, 60 - i, 48 - i));
            else document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(10 + i, 10, 15, 15)));
            states.Add(Snapshot(renderer.Render(document)));
        }
        for (var i = 9; i >= 0; i--) { document.Undo(); Equal(states[i], renderer.Render(document)); }
        Assert.False(document.HasEdits);
        for (var i = 1; i <= 10; i++) { document.Redo(); Equal(states[i], renderer.Render(document)); }
    });

    [Fact]
    public Task OutputBudgetRejectionsPreserveDocumentAndUndoHistory()
    {
        var document = new AnnotationDocument(8192, 4096);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.SetPresentation(new ImagePresentation { Padding = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Crop(new ImageCrop(int.MaxValue, 0, 1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Crop(new ImageCrop(0, 0, 0, 1)));
        Assert.False(document.HasEdits); Assert.False(document.CanUndo);
        return Task.CompletedTask;
    }

    [Fact]
    public Task ExtendedJsonRoundTripKeepsOutputAndRejectsVersionOneDowngrade() => RunSta(() =>
    {
        var document = new AnnotationDocument(32, 24);
        var renderer = new AnnotationRenderer(Pattern(32, 24));
        document.Crop(new ImageCrop(4, 3, 15, 12)); document.RotateClockwise();
        document.SetPresentation(document.Presentation with { Padding = 2, BackgroundColor = "#FFFFFF" });
        var json = document.ToJson();
        Assert.Contains("\"schemaVersion\":2", json);
        var restored = AnnotationDocument.FromJson(json);
        Equal(Snapshot(renderer.Render(document)), renderer.Render(restored));
        Assert.Throws<JsonException>(() => AnnotationDocument.FromJson(json.Replace("\"schemaVersion\":2", "\"schemaVersion\":1", StringComparison.Ordinal)));
        Assert.Contains("\"schemaVersion\":1", new AnnotationDocument(32, 24).ToJson());
    });

    [Fact]
    public Task SmudgePaintsOpaquePixelsWithoutChangingSourceAndCanUndo() => RunSta(() =>
    {
        var image = Pattern(64, 48);
        var source = Pixels(image);
        var document = new AnnotationDocument(64, 48);
        var renderer = new AnnotationRenderer(image);
        document.Add(Shape(AnnotationKind.Smudge, new AnnotationRect(8, 18, 48, 1)) with
        { Color = "#123456", StrokeWidth = 16, Points = [new AnnotationPoint(0, .5), new AnnotationPoint(1, .5)] });
        Assert.Equal(new byte[] { 0x56, 0x34, 0x12, 255 }, Pixel(renderer.Render(document), 30, 18));
        Assert.True(document.ContainsPrivacyMask);
        Assert.Equal(source, Pixels(image)); document.Undo(); Assert.False(document.ContainsPrivacyMask);
    });

    [Fact]
    public Task MagnifierSamplesCompositedMaskAndInvalidatesCacheWhenUnderlyingMaskChanges() => RunSta(() =>
    {
        var document = new AnnotationDocument(64, 48);
        var renderer = new AnnotationRenderer(Pattern(64, 48));
        var mask = Shape(AnnotationKind.Smudge, new AnnotationRect(0, 23, 64, 1)) with
        { Color = "#123456", StrokeWidth = 64, Points = [new AnnotationPoint(0, .5), new AnnotationPoint(1, .5)] };
        document.Add(mask);
        document.Add(Shape(AnnotationKind.Magnify, new AnnotationRect(16, 12, 32, 24)));
        Assert.Equal(new byte[] { 0x56, 0x34, 0x12, 255 }, Pixel(renderer.Render(document), 32, 24));
        document.Replace(mask with { Color = "#ABCDEF" });
        Assert.Equal(new byte[] { 0xEF, 0xCD, 0xAB, 255 }, Pixel(renderer.Render(document), 32, 24));
        document.Undo(); Assert.Equal(new byte[] { 0x56, 0x34, 0x12, 255 }, Pixel(renderer.Render(document), 32, 24));
    });

    [Fact]
    public Task MagnifierChangesRealPixelsAndItsCountBudgetIsAtomic() => RunSta(() =>
    {
        var document = new AnnotationDocument(64, 48);
        var renderer = new AnnotationRenderer(Pattern(64, 48));
        var before = Pixels(renderer.Render(document));
        document.Add(Shape(AnnotationKind.Magnify, new AnnotationRect(8, 8, 40, 32)));
        Assert.False(before.SequenceEqual(Pixels(renderer.Render(document))));
        for (var i = 1; i < AnnotationDocument.MaximumMagnifiers; i++)
            document.Add(Shape(AnnotationKind.Magnify, new AnnotationRect(8, 8, 8, 8)));
        Assert.Throws<InvalidOperationException>(() => document.Add(Shape(AnnotationKind.Magnify, new AnnotationRect(8, 8, 8, 8))));
        Assert.Equal(AnnotationDocument.MaximumMagnifiers, document.Items.Count);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task SourceOutputMappingIsInvertibleAfterCropPaddingAndRotation(int turns)
    {
        var options = new ImagePresentation { Crop = new ImageCrop(11, 7, 40, 20), QuarterTurns = turns, Padding = 4, BorderWidth = 2 };
        var source = new Point(18.25, 12.5);
        var mapped = options.SourceToOutput(64, 48).Transform(source);
        Assert.Equal(source, options.ToSource(mapped, 64, 48));
        return Task.CompletedTask;
    }

    [Fact]
    public Task RealWpfRotateButtonAndUndoCommandsUseSameDocumentHistory() => RunSta(() =>
    {
        var view = new EditorView(Pattern(40, 24));
        view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700)); view.UpdateLayout();
        Descendants<Button>(view).Single(button => Equals(button.Content, "图像调整"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.UpdateLayout();
        var button = Descendants<Button>(view).Single(x => Equals(x.Content, "顺时针旋转 90°"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(24, view.Export().PixelWidth); Assert.Equal(40, view.Export().PixelHeight);
        ApplicationCommands.Undo.Execute(null, view);
        Assert.Equal(40, view.Export().PixelWidth); Assert.Equal(24, view.Export().PixelHeight);
        ApplicationCommands.Redo.Execute(null, view);
        Assert.Equal(24, view.Export().PixelWidth);
    });

    [Fact]
    public Task PendingPrivacyMaskCannotBeDiscardedByOutputTransform() => RunSta(() =>
    {
        var view = new EditorView(Pattern(64, 48));
        for (var i = 0; i < AnnotationDocument.MaximumObjects; i++)
            view.Document.Add(Shape(AnnotationKind.Rectangle, new AnnotationRect(2, 2, 4, 4)));
        var surface = Field<object>(view, "surface");
        surface.GetType().GetField("preview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(surface,
            Shape(AnnotationKind.Mosaic, new AnnotationRect(10, 10, 20, 20)));
        var gesture = surface.GetType().GetField("gesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        gesture.SetValue(surface, Enum.Parse(gesture.FieldType, "Draw"));
        Assert.False(view.CropImage(new ImageCrop(0, 0, 20, 20)));
        Assert.Null(view.Document.Presentation.Crop);
        Assert.True(view.ContainsPrivacyMask);
        Assert.Throws<InvalidOperationException>(() => view.Export());
        view.Document.Delete(view.Document.Items[0].Id);
        Assert.True(view.CropImage(new ImageCrop(0, 0, 20, 20)));
        Assert.Equal(20, view.Export().PixelWidth);
        Assert.Contains(view.Document.Items, x => x.Kind == AnnotationKind.Mosaic);
    });

    [Fact]
    public Task CropGestureAfterRotationUsesSourceCoordinatesAndUndoRestoresPriorFrame() => RunSta(() =>
    {
        var view = new EditorView(Pattern(80, 64));
        Assert.True(view.CropImage(new ImageCrop(10, 8, 50, 40)));
        view.RotateClockwise();
        Assert.True(view.SetBackground(4, "#FFFFFF", 2, "#171717"));
        var before = Snapshot(view.Export());
        var surface = Field<object>(view, "surface");
        var source = new Point(22, 18);
        var output = view.Document.Presentation.SourceToOutput(80, 64).Transform(source);
        var zoom = Field<double>(view, "zoom");
        var mapped = (Point)surface.GetType().GetMethod("ImagePoint", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(surface, [new Point(output.X * zoom, output.Y * zoom)])!;
        Assert.Equal(source, mapped);
        surface.GetType().GetField("cropPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(surface, new AnnotationRect(20, 16, 24, 18));
        var gesture = surface.GetType().GetField("gesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        gesture.SetValue(surface, Enum.Parse(gesture.FieldType, "Crop"));
        Assert.True((bool)surface.GetType().GetMethod("CompleteInteraction")!.Invoke(surface, null)!);
        Assert.Equal(new ImageCrop(20, 16, 24, 18), view.Document.Presentation.Crop);
        Assert.Equal(30, view.Export().PixelWidth); Assert.Equal(36, view.Export().PixelHeight);
        view.Document.Undo(); Equal(before, view.Export());
    });

    [Fact]
    public Task CropRotateAndMagnifyCannotRecoverFullyMaskedSourcePixels() => RunSta(() =>
    {
        var document = new AnnotationDocument(64, 48);
        var renderer = new AnnotationRenderer(Pattern(64, 48));
        document.Add(Shape(AnnotationKind.Smudge, new AnnotationRect(0, 23, 64, 1)) with
        { Color = "#2468AC", StrokeWidth = 64, Points = [new AnnotationPoint(0, .5), new AnnotationPoint(1, .5)] });
        document.Add(Shape(AnnotationKind.Magnify, new AnnotationRect(16, 12, 32, 24)));
        document.Crop(new ImageCrop(20, 16, 16, 12)); document.RotateClockwise();
        var result = renderer.Render(document);
        var expected = new byte[] { 0xAC, 0x68, 0x24, 255 };
        for (var y = 0; y < result.PixelHeight; y++)
        for (var x = 0; x < result.PixelWidth; x++) Assert.Equal(expected, Pixel(result, x, y));
        Assert.Equal(12, result.PixelWidth); Assert.Equal(16, result.PixelHeight);
    });

    private static AnnotationObject Shape(AnnotationKind kind, AnnotationRect bounds) => new() { Kind = kind, Bounds = bounds };
    private static T Field<T>(object value, string field) => (T)value.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(value)!;
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static BitmapSource Pattern(int width, int height)
    {
        var bytes = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        { var i = (y * width + x) * 4; bytes[i] = (byte)(x * 7); bytes[i + 1] = (byte)(y * 11); bytes[i + 2] = (byte)(x + y); bytes[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4); image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(bytes, image.PixelWidth * 4, 0); return bytes;
    }
    private static byte[] Pixel(BitmapSource image, int x, int y) => Pixels(image).AsSpan((y * image.PixelWidth + x) * 4, 4).ToArray();
    private static (int Width, int Height, byte[] Pixels) Snapshot(BitmapSource image) => (image.PixelWidth, image.PixelHeight, Pixels(image));
    private static void Equal((int Width, int Height, byte[] Pixels) expected, BitmapSource actual)
    { Assert.Equal(expected.Width, actual.PixelWidth); Assert.Equal(expected.Height, actual.PixelHeight); Assert.Equal(expected.Pixels, Pixels(actual)); }
    private static async Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                try { action(); }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
                completion.SetResult();
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
