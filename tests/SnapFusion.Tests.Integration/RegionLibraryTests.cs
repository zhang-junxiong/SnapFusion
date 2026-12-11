using System.IO;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public void NamedRegionRoundTripsAcrossSessionsAndRequiresMatchingPhysicalTopology()
    {
        var path = Path.Combine(directory, "named-regions.json");
        var left = new DisplayInfo(1, "left", new(-400, 0, 400, 240), new(-400, 0, 400, 220), false);
        var right = new DisplayInfo(2, "right", new(0, 0, 400, 240), new(0, 0, 400, 220), true);
        var layout = CaptureDisplayLayout.From([left, right]);
        var region = new LastCaptureRegion(layout, new PixelRect(-12, 22, 42, 65));
        var store = new RegionPresetStore(path);
        store.Save("面板", region);
        Assert.Throws<InvalidOperationException>(() => store.Save("面板", region));
        var reloaded = Assert.Single(new RegionPresetStore(path).Load()).ToRegion();
        Assert.Equal(region.Area, reloaded.Resolve(CaptureDisplayLayout.From([right, left]), layout.Bounds));
        var swapped = CaptureDisplayLayout.From([left with { Bounds = right.Bounds }, right with { Bounds = left.Bounds }]);
        Assert.Null(reloaded.Resolve(swapped, layout.Bounds));
        var alternate = new LastCaptureRegion(layout, new PixelRect(24, 45, 80, 20));
        store.Save("面板", alternate, true);
        Assert.Equal(alternate, Assert.Single(store.Load()).ToRegion());
        store.Remove("面板");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void FutureOrInvalidRegionFilesSurviveAttemptedSave()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "region-presets.json");
        var store = new RegionPresetStore(path);
        const string unknown = """{"Version":99,"Regions":[]}""";
        File.WriteAllText(path, unknown);
        var region = new LastCaptureRegion(new string('A', 64), new PixelRect(0, 0, 8, 10));
        Assert.Throws<InvalidDataException>(() => store.Save("capture", region));
        Assert.Equal(unknown, File.ReadAllText(path));
    }

    [Fact]
    public Task ExplicitRegionComparisonUsesCroppedFreshPixelsWithoutChangingLastOutput() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new PreparedOverlayCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        Task? capture = null;
        try
        {
            await ShowReadyAsync(window);
            var monitors = new DisplayGeometryService().GetDisplays();
            var monitor = monitors.First(d => d.IsPrimary).Bounds;
            var point = new PixelPoint(monitor.X + 20, monitor.Y + 12);
            var region = new LastCaptureRegion(CaptureDisplayLayout.From(monitors),
                new PixelRect(point.X + 8, point.Y + 4, 12, 16));
            BitmapSource? received = null;
            capture = window.CaptureAsync(true, repeatLastRegion: true,
                regionRequest: new(region, bitmap => received = bitmap));
            await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.False(window.IsVisible);
            var frame = new CaptureFrame(point, 56, 42, 224, Enumerable.Repeat((byte)131, 224 * 42).ToArray());
            provider.Release.TrySetResult(frame);
            await capture;
            Assert.NotNull(received);
            Assert.Equal(region.Area.Width, received.PixelWidth);
            Assert.Equal(region.Area.Height, received.PixelHeight);
            var pixels = new byte[received.PixelWidth * received.PixelHeight * 4];
            received.CopyPixels(pixels, received.PixelWidth * 4, 0);
            Assert.All(pixels, p => Assert.Equal((byte)131, p));
            Assert.Null(window.LastSuccessfulRegion);
        }
        finally
        {
            provider.Release.TrySetCanceled();
            if (capture is not null) await capture;
            await window.CloseSessionAsync();
        }
    });
}
