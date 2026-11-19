using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using Path = System.Windows.Shapes.Path;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task NativeRangeExpansionUsesFrozenPixelsAndKeepsOneUndoAcrossExternalUndoRedo() => OnSta(async () =>
    {
        var session = InputSession(100, 60);
        var initial = session.Selection;
        var document = session.Document;
        var source = session.Source;
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 40, 36));
            var item = Assert.Single(document.Items);
            await NativeClick(window, "调整范围");
            int revision = session.Revision;
            var originalWindowBounds = window.WindowBounds;
            PixelPoint target = new(initial.X - 12, initial.Y - 8);

            await BeginOuterDrag();
            Assert.Equal(initial, session.Selection);
            Assert.Equal(revision, session.Revision);
            Assert.True(window.IsMouseCaptured);
            Assert.True(window.WindowBounds.Contains(target));
            var opaque = Descendants<Path>(window).Single(path => ReferenceEquals(path.Fill, Brushes.DarkSlateGray));
            Assert.Equal(Visibility.Visible, opaque.Visibility);
            Assert.Equal(255, ((SolidColorBrush)opaque.Fill).Color.A);
            Assert.True(opaque.Data.FillContains(Client(new(target.X + 2, target.Y + 2))));
            NativeKey(window, 0x1B);
            Assert.Equal(initial, session.OutputBounds);
            Assert.Equal(revision, session.Revision);
            Assert.Equal(Visibility.Collapsed, opaque.Visibility);
            Assert.Equal(originalWindowBounds, window.WindowBounds);

            await BeginOuterDrag();
            await NativeMouse(window, 0x0202, Client(target), 0);
            await window.PreviewReady;
            var expanded = new PixelRect(target.X, target.Y, initial.Width + 12, initial.Height + 8);
            Assert.Same(document, session.Document); Assert.Same(source, session.Source);
            Assert.Equal(expanded, session.OutputBounds);
            Assert.Equal(initial, session.InitialSelection);
            Assert.Equal(revision + 1, session.Revision);
            Assert.Equal(initial.X + item.Bounds.X, session.Selection.X + document.Items[0].Bounds.X);
            Assert.Equal(initial.Y + item.Bounds.Y, session.Selection.Y + document.Items[0].Bounds.Y);
            Assert.Equal(source.Crop(session.Selection).Bgra32, session.Region.Bgra32);
            Assert.Equal(Visibility.Collapsed, opaque.Visibility);
            BitmapSource output = window.Compose();
            Assert.Equal(expanded.Width, output.PixelWidth); Assert.Equal(expanded.Height, output.PixelHeight);
            byte[] corner = new byte[4]; output.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
            var frozen = source.GetPixel(target);
            Assert.Equal(new byte[] { frozen.B, frozen.G, frozen.R, frozen.A }, corner);

            // Direct shared-document Undo/Redo must refresh Quick too, with the expanded
            // backing retained and all historic coordinates anchored in physical pixels.
            document.Undo();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PreviewReady;
            Assert.Equal(initial, session.OutputBounds);
            Assert.False(window.IsPreviewPending);
            Assert.NotNull(Descendants<Image>(window).Single().Source);
            Assert.Equal(initial.Width, window.Compose().PixelWidth);
            document.Redo();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PreviewReady;
            Assert.Equal(expanded, session.OutputBounds);
            document.Undo(); document.Undo();
            Assert.Empty(document.Items); Assert.False(document.CanUndo);

            async Task BeginOuterDrag()
            {
                await NativeMouse(window, 0x0201, ImagePoint(window, session.Crop.X + 1, session.Crop.Y + 1), 1);
                await NativeMouse(window, 0x0200, Client(target), 1);
            }
            Point Client(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
                (point.Y - window.WindowBounds.Y) / window.Scale);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task NativeRangeKeyboardCanExpandOnePixelAndTranslatePastTheInitialBoundary() => OnSta(async () =>
    {
        var session = InputSession(100, 60);
        var initial = session.Selection;
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window); await NativeClick(window, "调整范围");
            byte[] saved = new byte[256]; Assert.True(G02TestSupport.GetKeyboardState(saved));
            try
            {
                byte[] shifted = (byte[])saved.Clone(); shifted[0x10] = shifted[0xA0] = 0x80;
                Assert.True(G02TestSupport.SetKeyboardState(shifted)); NativeKey(window, 0x27);
            }
            finally { Assert.True(G02TestSupport.SetKeyboardState(saved)); }
            Assert.Equal(new PixelRect(initial.X, initial.Y, initial.Width + 1, initial.Height), session.OutputBounds);
            NativeKey(window, 0x25);
            Assert.Equal(new PixelRect(initial.X - 1, initial.Y, initial.Width + 1, initial.Height), session.OutputBounds);
            Assert.Equal(2, session.Revision);
            await NativeClick(window, "撤销");
            Assert.Equal(initial.Width + 1, session.OutputBounds.Width);
            await NativeClick(window, "撤销");
            Assert.Equal(initial, session.OutputBounds); Assert.False(session.Document.CanUndo);
            Assert.Equal(session.Region.Width, session.Document.ImageWidth);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });
}
