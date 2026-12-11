using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData("椭圆", AnnotationKind.Ellipse)]
    [InlineData("箭头", AnnotationKind.Arrow)]
    [InlineData("矩形", AnnotationKind.Rectangle)]
    [InlineData("画笔", AnnotationKind.Pen)]
    public Task PolishNativeDragShowsSelectedGeometryAndColorBeforeRelease(string name, AnnotationKind kind) => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, name);
            await NativeClick(window, "颜色 蓝 #2563EB");
            await NativeMouse(window, 0x0201, ImagePoint(window, 20, 15), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 100, 65), 1);
            await Dispatcher.Yield(DispatcherPriority.Render);
            Assert.Empty(window.Session.Document.Items); // A draft is not an undo entry.
            Assert.Equal(kind, window.GesturePreview?.Kind);
            var draft = PolishImagePixels(window, "drag-" + kind);
            Assert.True(CountBlue(draft) > 40, "The held gesture must already show the selected blue, not a fixed red outline.");
            if (kind == AnnotationKind.Ellipse)
            {
                Assert.True(IsBlue(draft, 150, 60, 15), "Ellipse top is visible before release.");
                Assert.False(IsBlue(draft, 150, 21, 16), "An ellipse draft must not draw the rectangle corner.");
            }
            await NativeMouse(window, 0x0202, ImagePoint(window, 100, 65), 0);
            await window.PreviewReady;
            Assert.Single(window.Session.Document.Items);
            Assert.Null(window.GesturePreview);
            var output = window.Compose();
            var final = new byte[output.PixelWidth * output.PixelHeight * 4];
            output.CopyPixels(final, output.PixelWidth * 4, 0);
            // Independent final raster vs actual WPF draft pixels, excluding outer selection chrome.
            int differing = 0;
            for (int y = 4; y < 76; y++)
                for (int x = 4; x < 146; x++)
                    if (IsBlue(draft, 150, x, y) != IsBlue(final, 150, x, y)) differing++;
            Assert.InRange(differing, 0, 12); // Only raster alignment at antialiased edges may differ.
            window.Undo(); Assert.Empty(window.Session.Document.Items);
            window.Redo(); Assert.Single(window.Session.Document.Items);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task PolishAllFourCornersResizeOnceAndEscapeRestoresTheObject(int corner) => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "矩形");
            await NativeDrag(window, ImagePoint(window, 35, 25), ImagePoint(window, 95, 55));
            var original = Assert.Single(window.Session.Document.Items);
            await NativeClick(window, "选择/移动");
            window.SelectAt(new Point(60, 40));
            double x = corner is 1 or 2 ? 95 : 35, y = corner >= 2 ? 55 : 25;
            double dx = corner is 1 or 2 ? 12 : -12, dy = corner >= 2 ? 10 : -10;
            await NativeMouse(window, 0x0201, ImagePoint(window, x, y), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, x + dx, y + dy), 1);
            Assert.Equal(original, Assert.Single(window.Session.Document.Items));
            Assert.Equal(72, window.GesturePreview!.Bounds.Width, 1);
            Assert.Equal(40, window.GesturePreview.Bounds.Height, 1);
            await NativeMouse(window, 0x0202, ImagePoint(window, x + dx, y + dy), 0);
            Assert.Equal(72, Assert.Single(window.Session.Document.Items).Bounds.Width, 1);
            window.Undo(); Assert.Equal(original, Assert.Single(window.Session.Document.Items));
            window.Redo(); Assert.Equal(72, Assert.Single(window.Session.Document.Items).Bounds.Width, 1);
            window.Undo(); await window.PreviewReady;
            await NativeMouse(window, 0x0201, ImagePoint(window, x, y), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, x + dx, y + dy), 1);
            NativeKey(window, 0x1B);
            Assert.Equal(original, Assert.Single(window.Session.Document.Items));
            Assert.Null(window.GesturePreview);
            Assert.False(window.IsMouseCaptured);
            Assert.True(window.IsVisible);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PolishMovingAnObjectMovesItsVisiblePixelsBeforeRelease() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "矩形");
            await NativeClick(window, "颜色 蓝 #2563EB");
            await NativeDrag(window, ImagePoint(window, 15, 15), ImagePoint(window, 65, 55));
            var original = Assert.Single(window.Session.Document.Items);
            await NativeClick(window, "选择/移动");
            await NativeMouse(window, 0x0201, ImagePoint(window, 40, 35), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 65, 45), 1);
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.Render);
            var pixels = PolishImagePixels(window, "moving-object");
            int newEdgePixels = Enumerable.Range(45, 15).Sum(x => Enumerable.Range(23, 5).Count(y => IsBlue(pixels, 150, x, y)));
            Assert.True(newEdgePixels > 3, "The object's new top edge must follow the pointer before release (outside the teal selection dashes).");
            Assert.False(IsBlue(pixels, 150, 40, 15), "The old edge must be absent, not left behind under a moving dashed box.");
            Assert.Equal(original, Assert.Single(window.Session.Document.Items));
            NativeKey(window, 0x1B);
            Assert.Equal(original, Assert.Single(window.Session.Document.Items));
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PolishMosaicDraftHidesItsPixelsBeforeCommitting() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "马赛克");
            await NativeMouse(window, 0x0201, ImagePoint(window, 20, 15), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 100, 65), 1);
            await Dispatcher.Yield(DispatcherPriority.Render);
            var pixels = PolishImagePixels(window, "mosaic-held");
            int offset = (40 * 150 + 50) * 4;
            Assert.Equal(new byte[] { 79, 79, 47, 255 }, pixels.Skip(offset).Take(4)); // Opaque DarkSlateGray.
            Assert.Empty(window.Session.Document.Items);
            NativeKey(window, 0x1B);
            Assert.Null(window.GesturePreview);
            Assert.Empty(window.Session.Document.Items);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PolishToolbarCanMoveWithoutChangingSelectionAndRAdjustsFrozenRange() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            var original = window.Session.Selection;
            var bar = window.ToolbarBounds;
            bool activeBeforeDrag = window.IsActive;
            var grip = Descendants<System.Windows.Controls.Primitives.Thumb>(window).Single();
            var start = grip.TranslatePoint(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2), window);
            await NativeMouse(window, 0x0200, start, 0);
            await NativeMouse(window, 0x0201, start, 1);
            Assert.True(grip.IsDragging);
            await NativeMouse(window, 0x0200, start + new Vector(35, 35), 1);
            var end = grip.TranslatePoint(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2), window);
            await NativeMouse(window, 0x0202, end, 0);
            Assert.NotEqual(bar, window.ToolbarBounds);
            Assert.Equal(original, window.Session.Selection);
            Assert.Empty(window.Session.Document.Items);
            Assert.True(window.InputBridgeBounds.IsEmpty); // A distant toolbar must not own a broad desktop corridor.
            string keyRoute = "no PreviewKeyDown";
            window.AddHandler(UIElement.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler((_, args) =>
                keyRoute = $"{args.Key} from {args.OriginalSource?.GetType().Name}, handled={args.Handled}"), true);
            NativeKey(window, 0x52);
            TestContext.Current.TestOutputHelper?.WriteLine($"Range shortcut: active before drag={activeBeforeDrag}, " +
                $"active after={window.IsActive}, focus={System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}, " +
                $"modifiers={System.Windows.Input.Keyboard.Modifiers}, routed={keyRoute}");
            Assert.StartsWith("调整范围：", window.StatusText);
            Assert.Equal(original, window.Session.Selection);
            Assert.False(grip.IsDragging);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    private static byte[] PolishImagePixels(QuickEditWindow window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * window.Scale),
            (int)Math.Ceiling(window.ActualHeight * window.Scale), 96 * window.Scale, 96 * window.Scale, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var region = window.Session.Selection;
        var crop = new Int32Rect(region.X - window.WindowBounds.X, region.Y - window.WindowBounds.Y, region.Width, region.Height);
        var pixels = new byte[region.Width * region.Height * 4];
        bitmap.CopyPixels(crop, pixels, region.Width * 4, 0);
        if (Environment.GetEnvironmentVariable("SNAPFUSION_UX_POLISH_ARTIFACTS") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(path);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(path, name + ".png")); png.Save(file);
        }
        return pixels;
    }

    private static bool IsBlue(byte[] pixels, int width, int x, int y)
    {
        int offset = (y * width + x) * 4;
        return pixels[offset] > 180 && pixels[offset + 1] < 145 && pixels[offset + 2] < 95;
    }
    private static int CountBlue(byte[] pixels) => Enumerable.Range(0, pixels.Length / 4).Count(i =>
        pixels[i * 4] > 180 && pixels[i * 4 + 1] < 145 && pixels[i * 4 + 2] < 95);
}
