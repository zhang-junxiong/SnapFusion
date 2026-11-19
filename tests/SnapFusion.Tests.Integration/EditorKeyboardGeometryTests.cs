using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed class EditorKeyboardGeometryTests
{
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task OwnedWindowRoutesArrowToVisibleMovement(int turn) => await Sta(() =>
    {
        if (Keyboard.Modifiers != ModifierKeys.None) Assert.Skip("A physical modifier is currently held; no global input will be changed.");
        var view = View(turn); var window = new Window { Content = view, Width = 900, Height = 700, ShowActivated = false };
        window.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        try
        {
            window.Show(); window.UpdateLayout();
            var surface = (UIElement)Surface(view); var item = Assert.Single(view.Document.Items); Select(surface, item.Id);
            var matrix = view.Document.Presentation.SourceToOutput(80, 64);
            var before = matrix.Transform(new Point(item.Bounds.X, item.Bounds.Y));
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, 0, Key.Right) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            surface.RaiseEvent(key); Assert.True(key.Handled);
            var after = Assert.Single(view.Document.Items).Bounds;
            Assert.Equal(before + new Vector(1, 0), matrix.Transform(new Point(after.X, after.Y)));
        }
        finally { window.Close(); }
    });
    public static IEnumerable<object[]> Directions()
    {
        for (int turn = 0; turn < 4; turn++)
            foreach (bool resize in new[] { false, true })
                foreach (double zoom in new[] { .5, 2.0 }) yield return [turn, resize, zoom];
    }

    [Theory]
    [MemberData(nameof(Directions))]
    public async Task ArrowMovesVisibleResizeCornerOrWholeObjectByOneOutputPixel(int turn, bool resize, double zoom) => await Sta(() =>
    {
        var view = View(turn); var surface = Surface(view);
        typeof(EditorView).GetMethod("SetZoom", Flags)!.Invoke(view, [zoom]);
        var item = Assert.Single(view.Document.Items); Select(surface, item.Id);
        var matrix = view.Document.Presentation.SourceToOutput(80, 64);
        foreach (var (key, x, y) in new[] { (Key.Right, 1, 0), (Key.Down, 0, 1), (Key.Left, -1, 0), (Key.Up, 0, -1) })
        {
            var before = Assert.Single(view.Document.Items).Bounds; byte[] pixels = Pixels(view.Export());
            Point corner = matrix.Transform(new Point(before.Right, before.Bottom)); Point anchor = matrix.Transform(new Point(before.X, before.Y));
            Assert.True(Nudge(surface, key, resize));
            var after = Assert.Single(view.Document.Items).Bounds;
            Assert.Equal(corner + new Vector(x, y), matrix.Transform(new Point(after.Right, after.Bottom)));
            Assert.Equal(resize ? anchor : anchor + new Vector(x, y), matrix.Transform(new Point(after.X, after.Y)));
            byte[] edited = Pixels(view.Export()); Assert.False(pixels.SequenceEqual(edited));
            view.Document.Undo(); Assert.Equal(before, Assert.Single(view.Document.Items).Bounds); Assert.Equal(pixels, Pixels(view.Export()));
            view.Document.Redo(); Assert.Equal(after, Assert.Single(view.Document.Items).Bounds); Assert.Equal(edited, Pixels(view.Export()));
        }
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ResizeAtSourceEdgeIsANoopAndRetainsUndo(int turn) => await Sta(() =>
    {
        var view = View(turn); var surface = Surface(view);
        var item = Assert.Single(view.Document.Items) with { Bounds = new(79, 63, 1, 1) }; view.Document.Replace(item); Select(surface, item.Id);
        // Each source axis is already at both its minimum size and its image boundary.
        int changed = 0; view.Document.Changed += (_, _) => changed++;
        foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down }) Assert.True(Nudge(surface, key, true));
        Assert.Equal(0, changed); Assert.Equal(item.Bounds, Assert.Single(view.Document.Items).Bounds);
        view.Document.Undo(); Assert.Equal(new AnnotationRect(22, 19, 20, 16), Assert.Single(view.Document.Items).Bounds);
    });

    [Theory]
    [InlineData("gesture")]
    [InlineData("pendingCommit")]
    public async Task KeyboardDoesNotReplaceAnUnfinishedGesture(string field) => await Sta(() =>
    {
        var view = View(1); var surface = Surface(view); var item = Assert.Single(view.Document.Items); Select(surface, item.Id);
        var state = surface.GetType().GetField(field, Flags)!; state.SetValue(surface, Enum.Parse(state.FieldType, "Resize"));
        Assert.False(Nudge(surface, Key.Right, true)); Assert.Same(item, Assert.Single(view.Document.Items));
    });

    private static EditorView View(int turn)
    {
        byte[] pixels = new byte[80 * 64 * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 30; pixels[i + 1] = 80; pixels[i + 2] = 140; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(80, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 320); image.Freeze();
        var view = new EditorView(image);
        view.Document.SetPresentation(new() { Crop = new(10, 8, 60, 48), QuarterTurns = turn, Padding = 7, BorderWidth = 2 });
        view.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(22, 19, 20, 16), StrokeWidth = 1 });
        return view;
    }
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object Surface(EditorView view) => typeof(EditorView).GetField("surface", Flags)!.GetValue(view)!;
    private static void Select(object surface, Guid id) => surface.GetType().GetMethod("Select")!.Invoke(surface, [id]);
    private static bool Nudge(object surface, Key key, bool resize) => (bool)surface.GetType().GetMethod("NudgeSelection", Flags)!.Invoke(surface, [key, resize])!;
    private static byte[] Pixels(BitmapSource image) { byte[] bytes = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(bytes, image.PixelWidth * 4, 0); return bytes; }
    private static async Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { try { action(); } finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
