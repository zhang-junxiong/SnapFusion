using System.Reflection;
using System.Runtime.InteropServices;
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
    public static IEnumerable<object[]> Cases()
    {
        foreach (double zoom in new[] { .5, 1, 2 })
            for (int turn = 0; turn < 4; turn++)
                foreach (string finish in new[] { "mouse-up", "escape", "capture-loss" }) yield return [zoom, turn, finish];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task OwnedWindowMessagesDrawMoveResizeAndFinishWithoutLosingUndo(double zoom, int turn, string finish) => await OnSta(async () =>
    {
        byte[] pixels = new byte[200 * 150 * 4];
        for (int y = 0; y < 150; y++)
            for (int x = 0; x < 200; x++)
            {
                int index = (y * 200 + x) * 4;
                pixels[index] = (byte)(x * 3); pixels[index + 1] = (byte)(y * 5); pixels[index + 2] = (byte)(x + y); pixels[index + 3] = 255;
            }
        var source = BitmapSource.Create(200, 150, 96, 96, PixelFormats.Bgra32, null, pixels, 800); source.Freeze();
        var view = new EditorView(source);
        view.Document.SetPresentation(new() { Crop = new(10, 10, 185, 135), QuarterTurns = turn, Padding = 9 });
        var window = new Window { Content = view, Width = 1000, Height = 700, Left = 40, Top = 40, WindowStyle = WindowStyle.None, ShowActivated = false, Topmost = true };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            Assert.True(GetCursorPos(out var pointer));
            window.Show();
            nint native = new WindowInteropHelper(window).Handle;
            ShowWindow(native, 4); // Explicitly show the owned fixture before delivering native messages.
            DesktopFixturePlacement.CenterOnPhysicalPoint(window, pointer.X, pointer.Y);
            Assert.True(IsWindowVisible(native));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            Assert.Equal(native, WindowFromPoint(pointer));
            Field<ComboBox>(view, "zoomBox").SelectedItem = (zoom * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
            window.UpdateLayout(); Assert.Equal(zoom, view.Zoom);
            byte[] baseline = Pixels(view.Export());
            var surface = Field<EditorSurface>(view, "surface");
            Field<Dictionary<AnnotationKind, Button>>(view, "tools")[AnnotationKind.Rectangle].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            nint handle = new WindowInteropHelper(window).Handle;
            void Mouse(uint message, double x, double y, int buttons)
            {
                var output = view.Document.Presentation.SourceToOutput(200, 150).Transform(new Point(x, y));
                var point = surface.TranslatePoint(new Point(output.X * zoom, output.Y * zoom), window);
                point = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(point);
                int packed = ((int)Math.Round(point.X) & 0xffff) | ((int)Math.Round(point.Y) << 16);
                SendMessage(handle, message, buttons, packed);
            }
            Mouse(0x0200, 20, 25, 0);
            Mouse(0x0201, 20, 25, 1);
            Assert.True(surface.IsMouseCaptured);
            Mouse(0x0200, 80, 65, 1);
            Assert.True(surface.HasPendingEdits);
            Mouse(0x0202, 80, 65, 0);
            Assert.False(surface.IsMouseCaptured);
            var item = Assert.Single(view.Document.Items);
            Assert.Equal(AnnotationKind.Rectangle, item.Kind);
            // HWND messages carry whole device pixels; the toolbar can place the surface at a fractional DIP.
            BoundsNear(new AnnotationRect(20, 25, 60, 40), item.Bounds, .51 / zoom);
            byte[] rendered = Pixels(view.Export());
            Assert.NotEqual(baseline, rendered);
            view.Document.Undo(); Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));
            view.Document.Redo(); Assert.Equal(rendered, Pixels(view.Export()));

            Field<Button>(view, "selectTool").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Mouse(0x0200, 40, 40, 0); Mouse(0x0201, 40, 40, 1); Mouse(0x0200, 50, 50, 1); Mouse(0x0202, 50, 50, 0);
            var moved = Assert.Single(view.Document.Items);
            BoundsNear(item.Bounds with { X = item.Bounds.X + 10, Y = item.Bounds.Y + 10 }, moved.Bounds, .51 / zoom);
            byte[] movedPixels = Pixels(view.Export()); Assert.NotEqual(rendered, movedPixels);
            view.Document.Undo(); Assert.Equal(rendered, Pixels(view.Export()));
            view.Document.Redo(); Assert.Equal(movedPixels, Pixels(view.Export()));

            Mouse(0x0200, moved.Bounds.Right - 2, moved.Bounds.Bottom - 2, 0);
            Mouse(0x0201, moved.Bounds.Right - 2, moved.Bounds.Bottom - 2, 1);
            Mouse(0x0200, moved.Bounds.Right + 8, moved.Bounds.Bottom + 8, 1);
            Mouse(0x0202, moved.Bounds.Right + 8, moved.Bounds.Bottom + 8, 0);
            var resized = Assert.Single(view.Document.Items);
            BoundsNear(moved.Bounds with { Width = moved.Bounds.Width + 10, Height = moved.Bounds.Height + 10 }, resized.Bounds, .51 / zoom);
            byte[] resizedPixels = Pixels(view.Export()); Assert.NotEqual(movedPixels, resizedPixels);
            view.Document.Undo(); Assert.Equal(movedPixels, Pixels(view.Export()));
            view.Document.Redo(); Assert.Equal(resizedPixels, Pixels(view.Export()));

            Field<Dictionary<AnnotationKind, Button>>(view, "tools")[AnnotationKind.Rectangle].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Mouse(0x0200, 120, 90, 0); Mouse(0x0201, 120, 90, 1); Mouse(0x0200, 180, 130, 1);
            Assert.True(surface.HasPendingEdits); Assert.True(surface.IsMouseCaptured);
            if (finish == "escape")
            {
                SendMessage(handle, 0x0100, 0x1B, 1); SendMessage(handle, 0x0101, 0x1B, unchecked((int)0xC0000001));
                Assert.False(surface.HasPendingEdits); Assert.False(surface.IsMouseCaptured);
                Mouse(0x0202, 180, 130, 0);
                Assert.Single(view.Document.Items); Assert.Equal(resizedPixels, Pixels(view.Export()));
                view.Document.Undo(); Assert.Equal(movedPixels, Pixels(view.Export()));
            }
            else
            {
                if (finish == "capture-loss") SendMessage(handle, 0x001F, 0, 0); // WM_CANCELMODE releases the owned capture.
                else Mouse(0x0202, 180, 130, 0);
                Assert.False(surface.IsMouseCaptured); Assert.False(surface.HasPendingEdits);
                Assert.Equal(2, view.Document.Items.Count);
                Mouse(0x0202, 180, 130, 0); Assert.Equal(2, view.Document.Items.Count);
                byte[] finalPixels = Pixels(view.Export()); Assert.NotEqual(resizedPixels, finalPixels);
                view.Document.Undo(); Assert.Equal(resizedPixels, Pixels(view.Export()));
                view.Document.Redo(); Assert.Equal(finalPixels, Pixels(view.Export()));
            }
        }
        finally { window.Close(); }
    });

    public static IEnumerable<object[]> ReleaseCases()
    {
        foreach (var kind in new[] { AnnotationKind.Arrow, AnnotationKind.Line, AnnotationKind.Rectangle, AnnotationKind.Ellipse,
            AnnotationKind.Pen, AnnotationKind.Mosaic, AnnotationKind.Blur, AnnotationKind.Smudge, AnnotationKind.Magnify })
            foreach (bool intermediateMove in new[] { false, true })
                foreach (double zoom in new[] { .5, 2 }) yield return [kind, intermediateMove, zoom];
    }

    [Theory]
    [MemberData(nameof(ReleaseCases))]
    public Task NativeReleasePositionCompletesEveryDragTool(AnnotationKind kind, bool intermediateMove, double zoom) => OnSta(async () =>
    {
        byte[] pixels = new byte[200 * 150 * 4];
        for (int y = 0; y < 150; y++) for (int x = 0; x < 200; x++)
        {
            int p = (y * 200 + x) * 4;
            pixels[p] = (byte)(x * 3); pixels[p + 1] = (byte)(y * 5); pixels[p + 2] = (byte)(x + y); pixels[p + 3] = 255;
        }
        var source = BitmapSource.Create(200, 150, 96, 96, PixelFormats.Bgra32, null, pixels, 800); source.Freeze();
        var view = new EditorView(source);
        view.Document.SetPresentation(new() { Crop = new(10, 10, 185, 135), QuarterTurns = zoom < 1 ? 1 : 3, Padding = 9 });
        var window = new Window { Content = view, Width = 1000, Height = 700, Left = 40, Top = 40, WindowStyle = WindowStyle.None, ShowActivated = false, Topmost = true };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            Assert.True(GetCursorPos(out var pointer));
            window.Show();
            nint native = new WindowInteropHelper(window).Handle;
            ShowWindow(native, 4); // Explicitly show the owned fixture before delivering native messages.
            DesktopFixturePlacement.CenterOnPhysicalPoint(window, pointer.X, pointer.Y);
            Assert.True(IsWindowVisible(native));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            Assert.Equal(native, WindowFromPoint(pointer));
            Field<ComboBox>(view, "zoomBox").SelectedItem = (zoom * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
            window.UpdateLayout(); Assert.Equal(zoom, view.Zoom);
            byte[] baseline = Pixels(view.Export());
            var surface = Field<EditorSurface>(view, "surface");
            Field<Dictionary<AnnotationKind, Button>>(view, "tools")[kind].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            int movementEvents = 0;
            window.PreviewMouseMove += (_, _) => movementEvents++;
            nint handle = new WindowInteropHelper(window).Handle;
            void Mouse(uint message, double x, double y, int buttons)
            {
                var output = view.Document.Presentation.SourceToOutput(200, 150).Transform(new Point(x, y));
                var point = surface.TranslatePoint(new Point(output.X * zoom, output.Y * zoom), window);
                point = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(point);
                int packed = ((int)Math.Round(point.X) & 0xffff) | ((int)Math.Round(point.Y) << 16);
                SendMessage(handle, message, buttons, packed);
            }
            Mouse(0x0200, 20, 25, 0); Mouse(0x0201, 20, 25, 1);
            Assert.True(surface.IsMouseCaptured);
            if (intermediateMove) Mouse(0x0200, 35, 40, 1);
            // WPF must reconcile WM_LBUTTONUP's final position even without an explicit move there.
            int beforeReleaseMoves = movementEvents;
            Mouse(0x0202, 80, 65, 0);
            Assert.True(movementEvents > beforeReleaseMoves);
            Assert.False(surface.IsMouseCaptured); Assert.False(surface.HasPendingEdits);
            var item = Assert.Single(view.Document.Items); Assert.Equal(kind, item.Kind);
            BoundsNear(new(20, 25, 60, 40), item.Bounds, .51 / zoom);
            if (kind is AnnotationKind.Arrow or AnnotationKind.Line or AnnotationKind.Pen or AnnotationKind.Smudge)
            {
                Assert.Equal(new AnnotationPoint(0, 0), item.Points[0]); Assert.Equal(new AnnotationPoint(1, 1), item.Points[^1]);
                Assert.Equal(kind is AnnotationKind.Pen or AnnotationKind.Smudge && intermediateMove ? 3 : 2, item.Points.Count);
            }
            byte[] rendered = Pixels(view.Export()); Assert.NotEqual(baseline, rendered);
            Mouse(0x0202, 90, 75, 0); Assert.Single(view.Document.Items); Assert.Equal(rendered, Pixels(view.Export()));
            view.Document.Undo(); Assert.Empty(view.Document.Items); Assert.Equal(baseline, Pixels(view.Export()));
            view.Document.Redo(); Assert.Equal(rendered, Pixels(view.Export()));
        }
        finally { window.Close(); }
    });

    private static void BoundsNear(AnnotationRect expected, AnnotationRect actual, double tolerance)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Width, expected.Width - tolerance, expected.Width + tolerance);
        Assert.InRange(actual.Height, expected.Height - tolerance, expected.Height + tolerance);
    }

    private static T Field<T>(EditorView view, string name) => (T)typeof(EditorView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
    private static byte[] Pixels(BitmapSource image)
    {
        byte[] data = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(data, image.PixelWidth * 4, 0); return data;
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
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
