using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class EditorNativeGestureTests
{
    [Theory]
    [InlineData(0, .5)]
    [InlineData(1, 2)]
    [InlineData(2, .5)]
    [InlineData(3, 2)]
    public Task NativeTextDialogKeepsNewTextInsideVisibleCrop(int turn, double zoom) => WithNativeTextEditor(turn, zoom, async (view, window, mouse) =>
    {
        const string text = "中文 ABC\n第二行 XYZ";
        Field<Dictionary<AnnotationKind, Button>>(view, "tools")[AnnotationKind.Text].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UseTextDialog(window, text, "确定", () => mouse(0x0201, 480, 300, 1));
        mouse(0x0202, 480, 300, 0);
        var item = Assert.Single(view.Document.Items);
        Assert.Equal(AnnotationKind.Text, item.Kind); Assert.Equal(text, item.Text);
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_EDITOR_TEXT_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(evidence))
        {
            Directory.CreateDirectory(evidence);
            using var stream = new FileStream(Path.Combine(evidence, $"text-turn-{turn}.png"), FileMode.CreateNew);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(view.Export())); encoder.Save(stream);
        }
        Assert.True(item.Bounds.X >= 100 && item.Bounds.Y >= 80 && item.Bounds.Right <= 500 && item.Bounds.Bottom <= 330,
            $"New text must fit the visible crop: {item.Bounds}");
        var output = view.Export(); byte[] rendered = Pixels(output);
        var transform = view.Document.Presentation.SourceToOutput(640, 480); int secondLinePixels = 0;
        for (int y = (int)Math.Ceiling(item.Bounds.Y + 33); y < item.Bounds.Bottom; y++)
            for (int x = (int)Math.Ceiling(item.Bounds.X); x < item.Bounds.Right; x++)
            {
                var pixel = transform.Transform(new Point(x + .5, y + .5));
                int offset = ((int)Math.Floor(pixel.Y) * output.PixelWidth + (int)Math.Floor(pixel.X)) * 4;
                if (rendered[offset + 2] > 150 && rendered[offset + 1] < 140 && rendered[offset] < 140) secondLinePixels++;
            }
        Assert.True(secondLinePixels > 0, "The second line must exist in actual exported pixels after rotation.");
        Assert.False(Field<EditorSurface>(view, "surface").HasPendingEdits);
    });

    [Theory]
    [InlineData(0, .5)]
    [InlineData(1, 2)]
    [InlineData(2, .5)]
    [InlineData(3, 2)]
    public Task NativeNumberNearCropEdgeKeepsWholeBadgeAndUndoSequence(int turn, double zoom) => WithNativeTextEditor(turn, zoom, (view, window, mouse) =>
    {
        byte[] baseline = Pixels(view.Export());
        Field<Dictionary<AnnotationKind, Button>>(view, "tools")[AnnotationKind.Number].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        mouse(0x0201, 480, 300, 1); mouse(0x0202, 480, 300, 0);
        var first = Assert.Single(view.Document.Items); Assert.Equal(1, first.Number);
        Assert.Equal(42, first.Bounds.Width); Assert.Equal(42, first.Bounds.Height);
        Assert.True(first.Bounds.X >= 100 && first.Bounds.Y >= 80 && first.Bounds.Right <= 500 && first.Bounds.Bottom <= 330,
            $"New number must fit the visible crop: {first.Bounds}");
        byte[] one = Pixels(view.Export()); Assert.NotEqual(baseline, one);
        mouse(0x0201, 130, 110, 1); mouse(0x0202, 130, 110, 0);
        Assert.Equal(new[] { 1, 2 }, view.Document.Items.Select(x => x.Number));
        byte[] two = Pixels(view.Export()); Assert.NotEqual(one, two);
        view.Document.Undo(); Assert.Equal(one, Pixels(view.Export()));
        view.Document.Redo(); Assert.Equal(two, Pixels(view.Export()));
        view.Document.Undo(); view.Document.Undo(); Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task NativeTextDialogCancelEditAndUnfittableTextKeepUndoHistory(int turn) => WithNativeTextEditor(turn, 1, async (view, window, mouse) =>
    {
        var surface = Field<EditorSurface>(view, "surface");
        byte[] baseline = Pixels(view.Export());
        Field<Dictionary<AnnotationKind, Button>>(view, "tools")[AnnotationKind.Text].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UseTextDialog(window, "不保存", "取消", () => mouse(0x0201, 480, 300, 1), "");
        mouse(0x0202, 480, 300, 0); Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));
        const string original = "中文 ABC\n第二行 XYZ";
        await UseTextDialog(window, original, "确定", () => mouse(0x0201, 480, 300, 1), "", rejectBlank: true);
        mouse(0x0202, 480, 300, 0);
        var first = Assert.Single(view.Document.Items); byte[] firstPixels = Pixels(view.Export());
        Field<Button>(view, "selectTool").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void OpenExisting()
        {
            var item = Assert.Single(view.Document.Items);
            // Reset the click sequence on empty canvas, then send both clicks at the text.
            mouse(0x0201, 110, 90, 1); mouse(0x0202, 110, 90, 0);
            mouse(0x0201, item.Bounds.X + 12, item.Bounds.Y + 12, 1);
            mouse(0x0202, item.Bounds.X + 12, item.Bounds.Y + 12, 0);
            mouse(0x0203, item.Bounds.X + 12, item.Bounds.Y + 12, 1);
            mouse(0x0202, item.Bounds.X + 12, item.Bounds.Y + 12, 0);
        }
        await UseTextDialog(window, "取消修改", "取消", OpenExisting, original);
        Assert.Equal(first, Assert.Single(view.Document.Items)); Assert.Equal(firstPixels, Pixels(view.Export()));
        const string edited = "修改后的中文\nSecond line\n第三行";
        await UseTextDialog(window, edited, "确定", OpenExisting, original);
        var changed = Assert.Single(view.Document.Items); Assert.Equal(first.Id, changed.Id); Assert.Equal(edited, changed.Text);
        Assert.True(changed.Bounds.Right <= 500 && changed.Bounds.Bottom <= 330);
        byte[] editedPixels = Pixels(view.Export()); Assert.NotEqual(firstPixels, editedPixels);
        Field<ComboBox>(view, "fontSizeBox").Text = "40";
        byte[] larger = Pixels(view.Export()); Assert.NotEqual(editedPixels, larger);
        var styled = Assert.Single(view.Document.Items); Assert.Equal(40, styled.FontSize);
        Assert.True(styled.Bounds.X >= 100 && styled.Bounds.Y >= 80 && styled.Bounds.Right <= 500 && styled.Bounds.Bottom <= 330);
        view.Document.Undo(); Assert.Equal(editedPixels, Pixels(view.Export()));
        view.Document.Undo(); Assert.Equal(firstPixels, Pixels(view.Export()));
        view.Document.Redo(); Assert.Equal(editedPixels, Pixels(view.Export()));
        await UseTextDialog(window, string.Join("\n", Enumerable.Repeat("一行 ABC", 10)), "确定", OpenExisting, edited);
        Assert.Equal(edited, Assert.Single(view.Document.Items).Text); Assert.True(surface.HasPendingEdits);
        Assert.Throws<InvalidOperationException>(() => view.Export());
        SendMessage(new WindowInteropHelper(window).Handle, 0x0100, 0x1B, 1);
        SendMessage(new WindowInteropHelper(window).Handle, 0x0101, 0x1B, unchecked((int)0xC0000001));
        Assert.False(surface.HasPendingEdits); Assert.Equal(editedPixels, Pixels(view.Export()));
        view.Document.Undo(); Assert.Equal(firstPixels, Pixels(view.Export()));
        view.Document.Undo(); Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));
    });

    [Fact]
    public Task CropAndExportDoNotRepositionExistingText() => OnSta(() =>
    {
        byte[] white = Enumerable.Repeat((byte)255, 640 * 480 * 4).ToArray();
        var image = BitmapSource.Create(640, 480, 96, 96, PixelFormats.Bgra32, null, white, 640 * 4); image.Freeze();
        var view = new EditorView(image);
        var item = AnnotationLayout.FitText(new AnnotationObject { Kind = AnnotationKind.Text,
            Bounds = new(440, 390, 180, 1), Text = "保留原位置", FontSize = 24 }, 640, 480);
        view.Document.Add(item); item = Assert.Single(view.Document.Items); byte[] original = Pixels(view.Export()); Assert.NotEqual(white, original);
        Assert.True(view.CropImage(new(100, 80, 400, 250)));
        Assert.Equal(item, Assert.Single(view.Document.Items));
        Assert.All(Pixels(view.Export()), value => Assert.Equal((byte)255, value));
        view.RotateClockwise(); Assert.Equal(item, Assert.Single(view.Document.Items));
        view.Document.Undo(); view.Document.Undo(); Assert.Equal(original, Pixels(view.Export()));
        return Task.CompletedTask;
    });

    private static Task WithNativeTextEditor(int turn, double zoom,
        Func<EditorView, Window, Action<uint, double, double, int>, Task> test) => OnSta(async () =>
    {
        byte[] pixels = Enumerable.Repeat((byte)255, 640 * 480 * 4).ToArray();
        var image = BitmapSource.Create(640, 480, 96, 96, PixelFormats.Bgra32, null, pixels, 640 * 4); image.Freeze();
        var view = new EditorView(image);
        view.Document.SetPresentation(new() { Crop = new(100, 80, 400, 250), QuarterTurns = turn, Padding = 9 });
        var window = new Window { Content = view, Width = 1100, Height = 1000, WindowStyle = WindowStyle.None, ShowActivated = false, Topmost = true };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            Assert.True(GetCursorPos(out var pointer));
            window.Show(); nint handle = new WindowInteropHelper(window).Handle;
            ShowWindow(handle, 4); Assert.True(IsWindowVisible(handle));
            DesktopFixturePlacement.CenterOnPhysicalPoint(window, pointer.X, pointer.Y);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout(); Assert.Equal(handle, WindowFromPoint(pointer));
            Field<ComboBox>(view, "zoomBox").SelectedItem = (zoom * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
            window.UpdateLayout(); Assert.Equal(zoom, view.Zoom);
            var surface = Field<EditorSurface>(view, "surface");
            void Mouse(uint message, double x, double y, int buttons)
            {
                var output = view.Document.Presentation.SourceToOutput(640, 480).Transform(new Point(x, y));
                var surfacePoint = new Point(output.X * zoom, output.Y * zoom);
                if (message == 0x0201)
                {
                    // At 200% DPI Windows caps this tall fixture to the monitor, so the
                    // rotated crop edge can require normal viewport scrolling before clicking.
                    // Keep the original source-pixel target and all annotation/pixel assertions.
                    surface.BringIntoView(new Rect(surfacePoint.X - 1, surfacePoint.Y - 1, 2, 2));
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    window.UpdateLayout();
                }
                var client = surface.TranslatePoint(surfacePoint, window);
                if (message == 0x0201)
                {
                    var hit = window.InputHitTest(client) as DependencyObject;
                    bool targetsSurface = false;
                    for (var current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
                        if (ReferenceEquals(current, surface)) { targetsSurface = true; break; }
                    var viewport = Field<ScrollViewer>(view, "viewport");
                    Assert.True(targetsSurface, $"Source target ({x},{y}) maps to clipped/covered client {client}; hit={hit?.GetType().Name}; viewport={viewport.ViewportWidth}x{viewport.ViewportHeight}; offsets={viewport.HorizontalOffset},{viewport.VerticalOffset}; surface={surface.ActualWidth}x{surface.ActualHeight}.");
                }
                client = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(client);
                int packed = ((int)Math.Round(client.X) & 0xffff) | ((int)Math.Round(client.Y) << 16);
                if (message == 0x0201) SendMessage(handle, 0x0200, 0, packed);
                SendMessage(handle, message, buttons, packed);
            }
            await test(view, window, Mouse);
        }
        finally { window.Close(); }
    });

    private static async Task UseTextDialog(Window owner, string text, string command, Action open, string? expectedInitial = null, bool rejectBlank = false)
    {
        Exception? failure = null;
        var operation = owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            Window? dialog = null;
            try
            {
                dialog = Assert.Single(owner.OwnedWindows.Cast<Window>(), x => x.Title == "输入标注文字");
                Assert.True(dialog.IsVisible);
                var input = Assert.Single(TextDescendants(dialog).OfType<TextBox>());
                if (expectedInitial is not null) Assert.Equal(expectedInitial, input.Text);
                var button = TextDescendants(dialog).OfType<Button>().Single(x => Equals(x.Content, command));
                Assert.True(button.IsEnabled);
                if (rejectBlank)
                {
                    input.Text = " \n "; button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.True(dialog.IsVisible);
                }
                input.Text = text; button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error) { failure = error; }
            finally { dialog?.Close(); }
        }), DispatcherPriority.ApplicationIdle);
        open(); await operation.Task;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<DependencyObject> TextDescendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var descendant in TextDescendants(child)) yield return descendant;
        }
    }
}
