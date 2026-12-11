using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Capture;
using FilePath = System.IO.Path;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task RegionLibraryControlsSaveARecentPositionAndReopenForComparison() => OnSta(async () =>
    {
        var displays = CaptureDisplayLayout.From([new DisplayInfo(1, "DUT", new(0, 0, 800, 600), new(0, 0, 800, 575), true)]);
        var region = new LastCaptureRegion(displays, new PixelRect(30, 16, 112, 92));
        var store = new RegionPresetStore(FilePath.Combine(directory, "ui-region.json"));
        var window = new RegionLibraryWindow([region], store, null, true) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(RegionTestButton(window, "拍摄前图 A").IsEnabled);
            Assert.False(RegionTestButton(window, "拍摄后图 B 并对比").IsEnabled);
            Descendants<TextBox>(window).Single().Text = "驱动版本";
            RegionTestButton(window, "保存名称").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("驱动版本", Assert.Single(store.Load()).Name);
            Assert.Equal(2, Descendants<ListBox>(window).Single().Items.Count);
        }
        finally { window.Close(); }
        var reopened = new RegionLibraryWindow([], store, region, false) { ShowActivated = false };
        try
        {
            reopened.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(region, reopened.Selection);
            Assert.True(RegionTestButton(reopened, "拍摄后图 B 并对比").IsEnabled);
            Assert.False(RegionTestButton(reopened, "保存名称").IsEnabled);
        }
        finally { reopened.Close(); }
    });

    [Fact]
    public Task LocalTableWindowLinksCellToImageAndCopiesOnlyTheConfirmedEdits() => OnSta(async () =>
    {
        var bitmap = DrawDeviceTable([["版本", "值"], ["版本25", "0O1"]], [0, 100, 200], 44, 15,
            System.Windows.Media.Brushes.Gray, 4, 2);
        var layout = LocalTableLayout.Arrange(bitmap.PixelWidth, bitmap.PixelHeight,
            [new("版本", new(22, 22, 42, 17)), new("值", new(121, 22, 20, 17)),
             new("版本25", new(22, 65, 47, 17)), new("0O1", new(121, 65, 40, 17))],
            [12, 112, 212], [12, 56, 100]);
        string? pasted = null;
        var window = new LocalTableWindow(bitmap, layout, text => pasted = text) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Contains(Descendants<TextBlock>(window), t => t.Text.Contains("词间空格", StringComparison.Ordinal));
            var grid = Descendants<DataGrid>(window).Single();
            var row = (DataRowView)grid.Items[1];
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[1]);
            grid.ScrollIntoView(row, grid.Columns[1]); grid.UpdateLayout();
            var marker = Descendants<Canvas>(window).Single().Children.OfType<Rectangle>().Single();
            Assert.Equal(Visibility.Visible, marker.Visibility);
            Assert.Equal(112d, Canvas.GetLeft(marker)); Assert.Equal(56d, Canvas.GetTop(marker));
            grid.Focus();
            Assert.True(grid.BeginEdit());
            grid.UpdateLayout();
            var editor = Assert.IsType<TextBox>(grid.Columns[1].GetCellContent(row));
            editor.Text = "001";
            RegionTestButton(window, "复制为 TSV").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("版本\t值" + Environment.NewLine + "版本25\t001", pasted);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task WorkbenchRegionLibraryCapturesBeforeAndAfterIntoTheLocalComparer() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var monitors = new DisplayGeometryService().GetDisplays();
        var monitor = monitors.First(d => d.IsPrimary).Bounds;
        var origin = new PixelPoint(monitor.X + 18, monitor.Y + 26);
        var layout = CaptureDisplayLayout.From(monitors);
        var region = new LastCaptureRegion(layout, new PixelRect(origin.X + 7, origin.Y + 11, 20, 14));
        var store = new RegionPresetStore(FilePath.Combine(directory, "region-presets.json"));
        store.Save("版本面板", region);
        var provider = new RegionUiCaptureProvider(origin);
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window);
            await Pick("拍摄前图 A");
            await WaitForExitUiAsync(() => ExitField<object?>(window, "regionBaseline") is not null);
            await Pick("拍摄后图 B 并对比");
            await WaitForExitUiAsync(() => ExitField<ComparisonWindow?>(window, "comparisonWindow")?.CurrentMetrics is not null);
            var comparison = ExitField<ComparisonWindow>(window, "comparisonWindow");
            Assert.Equal(region.Area.Width, comparison.CurrentMetrics!.CanvasWidth);
            Assert.Equal(region.Area.Width * region.Area.Height, comparison.CurrentMetrics.ChangedPixels);
            Assert.Equal(2, provider.Reads);
            comparison.Close();
        }
        finally { await window.CloseSessionAsync(); }

        async Task Pick(string action)
        {
            // ShowDialog enters a nested dispatcher. Select via the actual modal controls.
            var select = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = ExitField<RegionLibraryWindow>(window, "activeRegionLibrary");
                try
                {
                    dialog.UpdateLayout();
                    var button = RegionTestButton(dialog, action);
                    Assert.True(button.IsEnabled);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            RegionTestButton(window, "最近与常用选区…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await select.Task;
        }
    });

    private sealed class RegionUiCaptureProvider(PixelPoint origin) : ICaptureProvider
    {
        internal int Reads { get; private set; }
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte level = ++Reads == 1 ? (byte)44 : (byte)220;
            byte[] pixels = Enumerable.Repeat(level, 90 * 60 * 4).ToArray();
            for (int a = 3; a < pixels.Length; a += 4) pixels[a] = 255;
            return Task.FromResult(new CaptureFrame(origin, 90, 60, 360, pixels));
        }
    }

    private static Button RegionTestButton(Window window, string text) =>
        Descendants<Button>(window).Single(button => Equals(button.Content, text));
}
