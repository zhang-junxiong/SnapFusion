using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G03 matrix: every annotation kind under crop + rotation + padding + zoom, driven by
/// owned-window native mouse messages for selection, move and resize.
/// </summary>
public sealed class EditorAnnotationTransformTests
{
    private const int ImageWidth = 640, ImageHeight = 480;

    public static IEnumerable<object[]> TransformCases()
    {
        foreach (var kind in new[]
        {
            AnnotationKind.Arrow, AnnotationKind.Line, AnnotationKind.Rectangle, AnnotationKind.Ellipse,
            AnnotationKind.Pen, AnnotationKind.Text, AnnotationKind.Number, AnnotationKind.Mosaic, AnnotationKind.Blur
        })
            foreach (var (turn, zoom) in new[] { (1, 1d), (3, 2d) }) yield return [kind, turn, zoom];
    }

    public static IEnumerable<object[]> DragKinds()
    {
        foreach (var kind in new[]
        {
            AnnotationKind.Arrow, AnnotationKind.Line, AnnotationKind.Rectangle, AnnotationKind.Ellipse,
            AnnotationKind.Pen, AnnotationKind.Mosaic, AnnotationKind.Blur, AnnotationKind.Smudge, AnnotationKind.Magnify
        }) yield return [kind];
    }

    [Theory]
    [MemberData(nameof(TransformCases))]
    public Task EveryToolMovesResizesStylesDeletesAndUndoesUnderTransforms(AnnotationKind kind, int turn, double zoom) => OnSta(async () =>
    {
        var source = Pattern();
        var view = new EditorView(source);
        view.Document.SetPresentation(new() { Crop = new(80, 60, 480, 360), QuarterTurns = turn, Padding = 9 });
        var window = OwnedWindow(view);
        try
        {
            nint handle = ShowOwned(window);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            SetZoom(view, window, zoom);
            var surface = Field<EditorSurface>(view, "surface");
            Field<Button>(view, "selectTool").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            byte[] baseline = Pixels(view.Export());
            var item = Create(kind, view);
            byte[] created = Pixels(view.Export());
            Assert.False(baseline.SequenceEqual(created), $"{kind} creation must change exported pixels.");

            var presentation = view.Document.Presentation;
            var moveStart = new Point(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2);
            var moveDelta = new Vector(14, 11);
            if (kind == AnnotationKind.Pen)
            {
                // The centre of this V is blank. Verify it never grabs the pen,
                // then drag through the midpoint of the first painted segment.
                Assert.Null(view.Document.HitTest(moveStart,4 / zoom));
                mouse(0x0201,moveStart,1);
                mouse(0x0200,moveStart+moveDelta,1);
                mouse(0x0202,moveStart+moveDelta,0);
                Assert.Equal(item.Bounds,Single(view).Bounds);
                Assert.Equal(created,Pixels(view.Export()));
                var a=item.Points[0];var b=item.Points[1];
                moveStart=new Point(item.Bounds.X+(a.X+b.X)*item.Bounds.Width/2,
                    item.Bounds.Y+(a.Y+b.Y)*item.Bounds.Height/2);
                Assert.Equal(item.Id,view.Document.HitTest(moveStart,4 / zoom)?.Id);
            }
            mouse(0x0201, moveStart, 1);
            mouse(0x0200, moveStart + moveDelta, 1);
            mouse(0x0202, moveStart + moveDelta, 0);
            var moved = Single(view);
            Assert.True(Math.Abs(moved.Bounds.X - item.Bounds.X) > 1 || Math.Abs(moved.Bounds.Y - item.Bounds.Y) > 1,
                $"{kind} move must change the object instead of clamping to the same position.");
            Near(item.Bounds.X + moveDelta.X, moved.Bounds.X, zoom, "moved X");
            Near(item.Bounds.Y + moveDelta.Y, moved.Bounds.Y, zoom, "moved Y");
            Near(item.Bounds.Width, moved.Bounds.Width, zoom, "moved width");
            Near(item.Bounds.Height, moved.Bounds.Height, zoom, "moved height");
            byte[] movedPixels = Pixels(view.Export());
            Assert.False(created.SequenceEqual(movedPixels), $"{kind} move must change exported pixels.");

            var resizeStart = new Point(moved.Bounds.Right - 2, moved.Bounds.Bottom - 2);
            var resizeDelta = new Vector(16, 12);
            mouse(0x0201, resizeStart, 1);
            mouse(0x0200, resizeStart + resizeDelta, 1);
            mouse(0x0202, resizeStart + resizeDelta, 0);
            var resized = Single(view);
            Assert.True(resized.Bounds.Width > moved.Bounds.Width + 1 && resized.Bounds.Height > moved.Bounds.Height + 1,
                $"{kind} resize must change real dimensions: {moved.Bounds} -> {resized.Bounds}");
            Near(moved.Bounds.Width + resizeDelta.X, resized.Bounds.Width, zoom, "resized width");
            Near(moved.Bounds.Height + resizeDelta.Y, resized.Bounds.Height, zoom, "resized height");
            Near(moved.Bounds.X, resized.Bounds.X, zoom, "resized X");
            Near(moved.Bounds.Y, resized.Bounds.Y, zoom, "resized Y");
            byte[] resizedPixels = Pixels(view.Export());
            Assert.False(movedPixels.SequenceEqual(resizedPixels), $"{kind} resize must change exported pixels.");

            var styled = Style(kind, resized, view);
            Field<TextBox>(view, "colorBox").Text = styled.Color;
            Field<ComboBox>(view, "thicknessBox").Text = styled.StrokeWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Field<ComboBox>(view, "fontSizeBox").Text = styled.FontSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Field<TextBox>(view, "colorBox").RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            var styledItem = Single(view);
            AssertStyled(kind, styled, styledItem);
            byte[] styledPixels = Pixels(view.Export());
            Assert.False(resizedPixels.SequenceEqual(styledPixels), $"{kind} style change must change exported pixels.");

            var beforeDeleteImage = view.Export();
            byte[] beforeDelete = Pixels(beforeDeleteImage);
            Assert.Equal(styledItem.Id, surface.SelectedId);
            command(ApplicationCommands.Delete);
            Assert.Empty(view.Document.Items);
            Assert.Equal(baseline, Pixels(view.Export()));
            command(ApplicationCommands.Undo);
            Assert.Equal(beforeDelete, Pixels(view.Export()));
            AssertStyled(kind, styled, Single(view));
            command(ApplicationCommands.Undo);
            Assert.Equal(resizedPixels, Pixels(view.Export()));
            Assert.Equal(resized.Bounds, Single(view).Bounds);
            command(ApplicationCommands.Undo);
            Assert.Equal(movedPixels, Pixels(view.Export()));
            Assert.Equal(moved.Bounds, Single(view).Bounds);
            command(ApplicationCommands.Undo);
            Assert.Equal(created, Pixels(view.Export()));
            Assert.Equal(item.Bounds, Single(view).Bounds);
            command(ApplicationCommands.Undo);
            Assert.Empty(view.Document.Items);
            Assert.Equal(baseline, Pixels(view.Export()));
            Assert.True(view.Document.CanRedo, "Redo history was cleared by export or selection changes.");
            for (int index = 0; index < 4; index++)
            {
                command(ApplicationCommands.Redo);
                Assert.Single(view.Document.Items);
            }
            var redone = view.Export();
            Assert.Equal(beforeDeleteImage.PixelWidth, redone.PixelWidth);
            Assert.Equal(beforeDeleteImage.PixelHeight, redone.PixelHeight);
            Assert.Equal(beforeDelete, Pixels(redone));
            AssertStyled(kind, styled, Single(view));
            command(ApplicationCommands.Redo); // The fifth redo replays the delete.
            Assert.Empty(view.Document.Items);
            Assert.Equal(baseline, Pixels(view.Export()));
            command(ApplicationCommands.Undo);
            Assert.Equal(beforeDelete, Pixels(view.Export()));

            void command(RoutedCommand value)
            {
                Assert.True(value.CanExecute(null, view));
                value.Execute(null, view);
            }

            void mouse(uint message, Point sourcePoint, int buttons)
            {
                var output = presentation.SourceToOutput(ImageWidth, ImageHeight).Transform(sourcePoint);
                var client = surface.TranslatePoint(new Point(output.X * zoom, output.Y * zoom), window);
                client = ((HwndSource)PresentationSource.FromVisual(window)!).CompositionTarget.TransformToDevice.Transform(client);
                int packed = ((int)Math.Round(client.X) & 0xffff) | ((int)Math.Round(client.Y) << 16);
                if (message == 0x0201) SendMessage(handle, 0x0200, 0, packed);
                SendMessage(handle, message, buttons, packed);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [MemberData(nameof(DragKinds))]
    public Task QuickReleaseEscapeAndCaptureLossLeaveNoPendingState(AnnotationKind kind) => OnSta(async () =>
    {
        var view = new EditorView(Pattern());
        view.Document.SetPresentation(new() { Crop = new(80, 60, 480, 360), QuarterTurns = 1, Padding = 9 });
        var window = OwnedWindow(view);
        try
        {
            nint handle = ShowOwned(window);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            SetZoom(view, window, 1);
            var surface = Field<EditorSurface>(view, "surface");
            byte[] baseline = Pixels(view.Export());
            Field<Dictionary<AnnotationKind, Button>>(view, "tools")[kind].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var presentation = view.Document.Presentation;
            var start = new Point(260, 200);
            var end = new Point(340, 250);
            mouse(0x0201, start, 1);
            mouse(0x0202, start, 0);
            Assert.False(surface.HasPendingEdits); Assert.False(surface.IsMouseCaptured);
            Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));

            mouse(0x0201, start, 1);
            mouse(0x0200, end, 1);
            Assert.True(surface.HasPendingEdits, $"{kind} must expose an in-progress preview before escape.");
            SendMessage(handle, 0x0100, 0x1B, 1);
            SendMessage(handle, 0x0101, 0x1B, unchecked((int)0xC0000001));
            Assert.False(surface.HasPendingEdits); Assert.False(surface.IsMouseCaptured);
            mouse(0x0202, end, 0);
            Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));

            Field<Dictionary<AnnotationKind, Button>>(view, "tools")[kind].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mouse(0x0201, start, 1);
            mouse(0x0200, end, 1);
            Assert.True(surface.HasPendingEdits);
            SendMessage(handle, 0x001F, 0, 0); // WM_CANCELMODE releases the owned capture.
            Assert.False(surface.HasPendingEdits); Assert.False(surface.IsMouseCaptured);
            mouse(0x0202, end, 0);
            Assert.False(surface.HasPendingEdits);
            Assert.True(view.Document.Items.Count <= 1, $"{kind} capture loss must not leave duplicates.");
            foreach (var committed in view.Document.Items)
            {
                Assert.Equal(kind, committed.Kind);
                Assert.True(committed.Bounds.Width >= 1 && committed.Bounds.Height >= 1, "Capture loss must not commit a degenerate object.");
            }
            byte[] exported = Pixels(view.Export()); // Export must never be blocked by a capture interruption.
            if (view.Document.Items.Count == 1)
            {
                Assert.False(baseline.SequenceEqual(exported), "A committed capture-loss shape must be real, not a no-op.");
                view.Document.Undo();
            }
            else Assert.Equal(baseline, exported);
            Assert.Empty(view.Document.Items);
            Assert.Equal(baseline, Pixels(view.Export()));

            void mouse(uint message, Point sourcePoint, int buttons)
            {
                var output = presentation.SourceToOutput(ImageWidth, ImageHeight).Transform(sourcePoint);
                var client = surface.TranslatePoint(output, window);
                client = ((HwndSource)PresentationSource.FromVisual(window)!).CompositionTarget.TransformToDevice.Transform(client);
                int packed = ((int)Math.Round(client.X) & 0xffff) | ((int)Math.Round(client.Y) << 16);
                if (message == 0x0201) SendMessage(handle, 0x0200, 0, packed);
                SendMessage(handle, message, buttons, packed);
            }
        }
        finally { window.Close(); }
    });

    private static AnnotationObject Create(AnnotationKind kind, EditorView view)
    {
        var bounds = new AnnotationRect(220, 170, 130, 90);
        var item = new AnnotationObject { Kind = kind, Bounds = bounds, StrokeWidth = 3, FontSize = 18, Color = "#EF4444", Number = 7 };
        if (kind == AnnotationKind.Number) item = item with { Bounds = new AnnotationRect(220, 170, 44, 44) };
        if (kind == AnnotationKind.Text)
            item = AnnotationLayout.FitText(item with { Bounds = new AnnotationRect(220, 170, 130, 1), Text = "中文 ABC" },
                ImageWidth, ImageHeight, view.Document.Presentation.Crop);
        if (kind is AnnotationKind.Pen)
            item = item with { Points = [new AnnotationPoint(0, .8), new AnnotationPoint(.4, .1), new AnnotationPoint(1, .9)] };
        view.Document.Add(item);
        return Assert.Single(view.Document.Items);
    }

    private static AnnotationObject Style(AnnotationKind kind, AnnotationObject item, EditorView view) => kind switch
    {
        AnnotationKind.Text => AnnotationLayout.FitText(item with { FontSize = 30 }, ImageWidth, ImageHeight, view.Document.Presentation.Crop),
        AnnotationKind.Number => item with { Color = "#0F766E" },
        AnnotationKind.Mosaic or AnnotationKind.Blur => item with { StrokeWidth = 9 },
        _ => item with { Color = "#0F766E", StrokeWidth = 9 }
    };

    private static void AssertStyled(AnnotationKind kind, AnnotationObject expected, AnnotationObject actual)
    {
        Assert.Equal(expected.Bounds, actual.Bounds);
        if (kind == AnnotationKind.Text) Assert.Equal(expected.FontSize, actual.FontSize);
        else if (kind == AnnotationKind.Number) Assert.Equal(expected.Color, actual.Color);
        else if (kind is AnnotationKind.Mosaic or AnnotationKind.Blur) Assert.Equal(expected.StrokeWidth, actual.StrokeWidth);
        else { Assert.Equal(expected.Color, actual.Color); Assert.Equal(expected.StrokeWidth, actual.StrokeWidth); }
    }

    private static AnnotationObject Single(EditorView view) => Assert.Single(view.Document.Items);

    private static Window OwnedWindow(EditorView view)
    {
        var window = new Window { Content = view, Width = 1100, Height = 900, WindowStyle = WindowStyle.None, ShowActivated = false, Topmost = true };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        return window;
    }

    private static nint ShowOwned(Window window)
    {
        Assert.True(GetCursorPos(out var pointer));
        window.Show();
        nint handle = new WindowInteropHelper(window).Handle;
        ShowWindow(handle, 4);
        DesktopFixturePlacement.CenterOnPhysicalPoint(window, pointer.X, pointer.Y);
        Assert.True(IsWindowVisible(handle));
        Assert.Equal(handle, WindowFromPoint(pointer));
        return handle;
    }

    private static void SetZoom(EditorView view, Window window, double zoom)
    {
        Field<ComboBox>(view, "zoomBox").SelectedItem = (zoom * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        window.UpdateLayout();
        Assert.Equal(zoom, view.Zoom);
    }

    private static void Near(double expected, double actual, double zoom, string label)
    {
        double tolerance = 1.1 / zoom;
        Assert.True(actual >= expected - tolerance && actual <= expected + tolerance,
            $"{label}: expected {expected:0.###}±{tolerance:0.###}, actual {actual:0.###}");
    }

    private static T Field<T>(EditorView view, string name) =>
        (T)typeof(EditorView).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;

    private static BitmapSource Pattern()
    {
        var pixels = new byte[ImageWidth * ImageHeight * 4];
        for (int y = 0; y < ImageHeight; y++)
            for (int x = 0; x < ImageWidth; x++)
            {
                int index = (y * ImageWidth + x) * 4;
                pixels[index] = (byte)(x * 7); pixels[index + 1] = (byte)(y * 11); pixels[index + 2] = (byte)(x + y); pixels[index + 3] = 255;
            }
        var image = BitmapSource.Create(ImageWidth, ImageHeight, 96, 96, PixelFormats.Bgra32, null, pixels, ImageWidth * 4);
        image.Freeze();
        return image;
    }

    private static byte[] Pixels(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] data = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(data, image.PixelWidth * 4, 0);
        return data;
    }

    private static async Task OnSta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(-4);
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken); }
        finally { Assert.True(thread.Join(TimeSpan.FromSeconds(3)), "Editor test STA did not terminate."); }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
