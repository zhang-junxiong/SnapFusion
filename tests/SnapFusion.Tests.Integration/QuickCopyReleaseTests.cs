using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SnapFusion.Capture.Windows;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task LocalTableCopiesCorrectedCellsWithoutDroppingEmptyColumns() => OnSta(() =>
    {
        var image = BitmapSource.Create(3, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[24], 12);
        var layout = LocalTableLayout.Arrange(300, 60, [
            new RecognitionItem("EC", new System.Windows.Int32Rect(10, 10, 20, 10)),
            new RecognitionItem("OO7", new System.Windows.Int32Rect(210, 10, 24, 10))
        ], [0, 100, 200, 300], []);
        string? copied = null;
        var dialog = new LocalTableWindow(image, layout, text => copied = text);
        try
        {
            var root = (System.Windows.Controls.DockPanel)dialog.Content;
            var grid = ((System.Windows.Controls.Grid)root.Children[^1]).Children.OfType<System.Windows.Controls.DataGrid>().Single();
            var row = ((System.Data.DataView)grid.ItemsSource)[0];
            row[2] = "007";
            var button = root.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children.OfType<System.Windows.Controls.Button>().First();
            button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Equal("EC\t\t007", copied);
        }
        finally { dialog.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QuickCopyEscapeHonorsClipboardCommitBoundary(bool commitFirst) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory);
        var frame = new CaptureFrame(new PixelPoint(0, 0), 160, 120, 640, new byte[76800]);
        var bounds = new PixelRect(20, 20, 60, 40);
        var layout = CaptureDisplayLayout.From([new DisplayInfo(1, "DUT", frame.Bounds, frame.Bounds, true)]);
        var selector = new CaptureOverlayWindow(frame.Bounds, regionOnly: true, readCursor: () => bounds.Origin);
        try
        {
            await ShowReadyAsync(window);
            window.Hide();
            selector.BindFrozenFrame(frame);
            int attempts = 0, writes = 0;
            Task Copy(BitmapSource bitmap, CancellationToken token) => ImageTransfer.CopyAsync(bitmap, (_, _) =>
            {
                attempts++;
                if (commitFirst || attempts > 1) writes++;
                // Exercise the visible overlay's Escape handler on both sides of the clipboard commit.
                if (attempts == 1)
                {
                    selector.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(selector)!,
                        Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    if (!commitFirst) throw new COMException("Clipboard is busy.");
                }
            }, token);

            var output = window.CopyQuickSelectionAsync(selector, frame, null, layout, CancellationToken.None, Copy);
            ExitField<SelectionModel>(selector, "selection").Select(bounds);
            var confirm = selector.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Enter);
            ((RoutedCommand)confirm.Command).Execute(null, selector);
            var result = await output.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(selector.IsVisible);
            Assert.Equal(1, attempts);
            Assert.Equal(commitFirst ? 1 : 0, writes);
            Assert.Equal(commitFirst ? InlineEditOutcomeKind.Copied : (InlineEditOutcomeKind?)null, result?.Kind);
            Assert.Equal(commitFirst ? bounds : (PixelRect?)null, window.LastSuccessfulRegion?.Area);
            await window.History.DrainAsync();
            Assert.Equal(commitFirst ? 1 : 0, await window.History.ReadAsync(repository => repository.List().Count));
        }
        finally
        {
            selector.ReleasePreparedSurface();
            await window.CloseSessionAsync();
        }
    });

    [Fact]
    public Task QuickCopyUsesOnlyFrozenSelectionAndCancellationNeverReplacesClipboard() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory);
        try
        {
            var bytes = Enumerable.Range(0, 24).Select(i => (byte)i).ToArray();
            var frame = new CaptureFrame(new PixelPoint(-3, 8), 3, 2, 12, bytes);
            var area = new PixelRect(-2, 8, 2, 2);
            int writes = 0;
            Task Copy(BitmapSource image, CancellationToken token)
            {
                writes++;
                byte[] pixels = new byte[16];
                image.CopyPixels(pixels, 8, 0);
                Assert.Equal(bytes[4..12].Concat(bytes[16..24]).ToArray(), pixels);
                return Task.CompletedTask;
            }
            var outcome = await window.CopyFrozenRegionAsync(frame, area, null, null, CancellationToken.None, Copy);
            Assert.Equal(InlineEditOutcomeKind.Copied, outcome.Kind);
            Assert.Equal(area.Origin, outcome.Origin);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => window.CopyFrozenRegionAsync(
                frame, area, null, null, new CancellationToken(true), Copy));
            Assert.Equal(1, writes);
        }
        finally { await window.CloseSessionAsync(); }
    });
}
