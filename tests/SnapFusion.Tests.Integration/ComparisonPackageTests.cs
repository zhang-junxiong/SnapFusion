using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Compare;

namespace SnapFusion.Tests.Integration;

public sealed partial class ComparisonTests
{
    [Fact]
    public Task ComparisonPackageContainsReviewedPixelsAndOnlyExplicitNotes() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var window = await ReadyExportWindow(directory.Path);
        string path = Path.Combine(directory.Path, "comparison.zip");
        try
        {
            ComparisonPackage? reviewed = null;
            Assert.True(ExportButton(window, "导出对比缺陷包…").IsEnabled);
            await window.SaveComparisonPackageToAsync(package =>
            {
                reviewed = package;
                return new(path, "打开设置\n观察计时器");
            });
            Assert.NotNull(reviewed);
            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(new[] { "after.png", "before.png", "difference.png", "notes.txt" }, zip.Entries.Select(e => e.FullName).Order());
            void CheckEntry(string name, BitmapSource expected)
            {
                using var png = zip.GetEntry(name)!.Open();
                using var bytes = new MemoryStream();
                png.CopyTo(bytes);
                var actual = ImageTransfer.LoadPng(bytes.ToArray());
                Assert.Equal(expected.PixelWidth, actual.PixelWidth);
                Assert.Equal(expected.PixelHeight, actual.PixelHeight);
                byte[] PixelsOf(BitmapSource source)
                {
                    var data = new byte[source.PixelWidth * source.PixelHeight * 4];
                    new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(data, source.PixelWidth * 4, 0);
                    return data;
                }
                Assert.Equal(PixelsOf(expected), PixelsOf(actual));
            }
            CheckEntry("before.png", reviewed.Before);
            CheckEntry("after.png", reviewed.After);
            CheckEntry("difference.png", reviewed.Difference);
            using var notes = new StreamReader(zip.GetEntry("notes.txt")!.Open());
            Assert.Equal("打开设置\n观察计时器", notes.ReadToEnd());
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task DrawingOnRightPaneIgnoresChangesInWorkerAndExportAndClearsForNextPair() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var window = await ReadyExportWindow(directory.Path);
        string path = Path.Combine(directory.Path, "excluded.zip");
        try
        {
            window.UpdateLayout();
            var preview = Named<Image>(window, "实际图片对比预览");
            var marker = Descendants(window).OfType<CheckBox>().Single(c => Equals(c.Content, "框选忽略区域"));
            var source = (BitmapSource)preview.Source;
            double scale = Math.Min(preview.ActualWidth / source.PixelWidth, preview.ActualHeight / source.PixelHeight);
            double width = source.PixelWidth * scale, height = source.PixelHeight * scale;
            double left = (preview.ActualWidth - width) / 2 + width / 2;
            double top = (preview.ActualHeight - height) / 2;
            marker.IsChecked = true;
            // Both points are inside the first source pixel of the B pane.
            Assert.True(window.BeginExclusion(new Point(left + .1 * scale, top + .1 * scale)));
            window.EndExclusion(new Point(left + .9 * scale, top + .9 * scale));
            await window.PendingOperation;
            Assert.Equal(0, window.CurrentMetrics!.ChangedPixels);
            Assert.Equal(95, window.CurrentMetrics.ComparedPixels);
            await window.SaveComparisonPackageToAsync(package =>
            {
                byte[] Pixel(BitmapSource image)
                {
                    var pixel = new byte[4];
                    image.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                    return pixel;
                }
                Assert.NotEqual(Pixel(package.Before), Pixel(package.After));
                byte[] masked = Pixel(package.Difference);
                Assert.Equal(masked[0], masked[2]);
                return new(path, "");
            });
            Assert.True(File.Exists(path));
            await window.SetImageAsync(false, ImageTransfer.LoadFile(Path.Combine(directory.Path, "b.png")));
            await window.PendingOperation;
            Assert.Equal(1, window.CurrentMetrics!.ChangedPixels);
            Assert.Equal(96, window.CurrentMetrics.ComparedPixels);
            Assert.False(marker.IsChecked);
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task ClosingOrDecliningPackageReviewPreservesDestination() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        string path = Path.Combine(directory.Path, "existing.zip");
        File.WriteAllBytes(path, [1, 2, 3]);
        var window = await ReadyExportWindow(directory.Path);
        try
        {
            await window.SaveComparisonPackageToAsync(_ => null);
            await window.SaveComparisonPackageToAsync(_ => { window.Close(); return new(path, "old review"); });
            await window.CleanupTask;
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task LabeledCopyHasReadableHeadersAndAlignedBeforeAfterImages() => OnSta(() =>
    {
        var before = Bitmap(Solid(160, 10, 4, 20, 40), 160, 10);
        var after = Bitmap(Solid(160, 10, 8, 30, 70), 160, 10);
        var sheet = ComparisonPackage.LabelPair(before, after, new ComparisonOptions());
        int pane = sheet.PixelWidth / 2;
        int header = sheet.PixelHeight - 10;
        Assert.Equal(160, pane);
        Assert.True(header >= 24);
        bool HasLabel(int x)
        {
            byte[] headerPixels = new byte[pane * header * 4];
            sheet.CopyPixels(new Int32Rect(x, 0, pane, header), headerPixels, pane * 4, 0);
            return Enumerable.Range(0, pane * header).Any(i => headerPixels[i * 4 + 2] > 210);
        }
        Assert.True(HasLabel(0));
        Assert.True(HasLabel(pane));
        byte[] pixel = new byte[4];
        sheet.CopyPixels(new Int32Rect(80, header + 3, 1, 1), pixel, 4, 0);
        Assert.Equal(new byte[] { 4, 20, 40, 255 }, pixel);
        sheet.CopyPixels(new Int32Rect(pane + 80, header + 3, 1, 1), pixel, 4, 0);
        Assert.Equal(new byte[] { 8, 30, 70, 255 }, pixel);
        return Task.CompletedTask;
    });
}
