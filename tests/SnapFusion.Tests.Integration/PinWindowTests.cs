using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Theory]
    [InlineData(0, new byte[] { 3, 2, 1, 6, 5, 4 })]
    [InlineData(1, new byte[] { 1, 4, 2, 5, 3, 6 })]
    [InlineData(2, new byte[] { 4, 5, 6, 1, 2, 3 })]
    [InlineData(3, new byte[] { 6, 3, 5, 2, 4, 1 })]
    public async Task HorizontalMirrorMenuFlipsTheCurrentlyDisplayedImageAndBothExports(int quarterTurns, byte[] expectedLabels)
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            byte[] initial = LabeledPixels([1, 2, 3, 4, 5, 6]);
            var original = BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null, initial, 12);
            original.Freeze();
            BitmapSource? copied = null, saved = null;
            using var manager = new PinManager(copy: value => copied = value, save: value => saved = value);
            var work = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            var pin = manager.Create(original, new PixelPoint(work.X + 100, work.Y + 100));
            for (int index = 0; index < quarterTurns; index++) Click("顺时针旋转 90°");
            byte[] beforeMirror = Pixels(pin.GetImage());
            int width = quarterTurns % 2 == 0 ? 3 : 2, height = quarterTurns % 2 == 0 ? 2 : 3;
            Click("水平镜像");
            Assert.Equal(width, pin.GetImage().PixelWidth);
            Assert.Equal(height, pin.GetImage().PixelHeight);
            Assert.Equal(LabeledPixels(expectedLabels), Pixels(pin.GetImage()));
            Assert.Equal(initial, Pixels(original));
            Click("复制图片"); Click("保存图片…");
            Assert.NotNull(copied); Assert.NotNull(saved);
            Assert.Equal(LabeledPixels(expectedLabels), Pixels(copied));
            byte[] png = SnapFusion.App.Services.ImageTransfer.EncodePng(saved);
            Assert.Equal(LabeledPixels(expectedLabels), Pixels(SnapFusion.App.Services.ImageTransfer.LoadPng(png)));
            Click("顺时针旋转 90°");
            byte[] rotatedLabels = new byte[expectedLabels.Length];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) rotatedLabels[x * height + height - 1 - y] = expectedLabels[y * width + x];
            Assert.Equal(LabeledPixels(rotatedLabels), Pixels(pin.GetImage()));
            for (int index = 0; index < 3; index++) Click("顺时针旋转 90°");
            Assert.Equal(LabeledPixels(expectedLabels), Pixels(pin.GetImage()));
            Click("水平镜像");
            Assert.Equal(beforeMirror, Pixels(pin.GetImage()));
            Assert.False(pin.GetSnapshot().Mirrored);
            for (int index = 0; index < 4; index++) Click("顺时针旋转 90°");
            Assert.Equal(beforeMirror, Pixels(pin.GetImage()));
            Assert.Equal(quarterTurns * 90, pin.GetSnapshot().Rotation);

            void Click(string label) => pin.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                .Single(item => Equals(item.Header, label)).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        });
    }

    private static byte[] LabeledPixels(byte[] labels) => labels.SelectMany(value => new byte[] { value, (byte)(value * 17), (byte)(value * 31), 255 }).ToArray();
    private static byte[] Pixels(BitmapSource bitmap)
    {
        byte[] result = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(result, bitmap.PixelWidth * 4, 0); return result;
    }

    [Fact]
    public async Task TwentyRealPinsResizeRecoverPassThroughAndReleaseNativeWindows()
    {
        string resourceReport = string.Empty;
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            var work = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            using var manager = new PinManager();
            var image = CreateImage();
            var warmup = manager.Create(image, new PixelPoint(work.X + 20, work.Y + 20));
            warmup.Rotate90(); warmup.Mirror(); SettleGraphics(collect: false);
            warmup.Close(); SettleGraphics(collect: true);
            using var process = Process.GetCurrentProcess();
            uint beforeGdi = GetGuiResources(process.Handle, 0);
            var handles = new List<nint>();
            for (int index = 0; index < 20; index++)
            {
                var pin = manager.Create(image, new PixelPoint(work.X + 20 + index % 5 * 26, work.Y + 20 + index / 5 * 22));
                handles.Add(pin.WindowHandle);
                Assert.True(IsWindow(pin.WindowHandle));
                long style = GetWindowLongPtr(pin.WindowHandle, -20).ToInt64();
                Assert.NotEqual(0L, style & 0x08000000); // WS_EX_NOACTIVATE
                Assert.NotEqual(0L, style & 0x00080000); // real layered window
                Assert.Equal(new nint(3), SendMessage(pin.WindowHandle, 0x0021, 0, 0)); // MA_NOACTIVATE
                PixelRect before = pin.PhysicalBounds;
                var anchor = new PixelPoint(before.X + before.Width / 2, before.Y + before.Height / 2);
                pin.SetZoom(2, anchor); Pump();
                Assert.Equal(24, pin.PhysicalBounds.Width);
                Assert.Equal(16, pin.PhysicalBounds.Height);
                Assert.Equal(anchor.X, pin.PhysicalBounds.X + pin.PhysicalBounds.Width / 2);
                Assert.Equal(anchor.Y, pin.PhysicalBounds.Y + pin.PhysicalBounds.Height / 2);
                pin.SetOpacity(.5); Assert.Equal(.5, pin.Opacity);
                pin.Topmost = false; Assert.False(pin.Topmost);
                pin.SetPassThrough(true);
                Assert.True(pin.IsPassThrough);
                Assert.NotEqual(0L, GetWindowLongPtr(pin.WindowHandle, -20).ToInt64() & 0x20);
            }
            Assert.Equal(20, manager.Count);
            manager.ExitAllPassThrough();
            foreach (var pin in manager.Windows)
            {
                Assert.False(pin.IsPassThrough);
                Assert.Equal(0L, GetWindowLongPtr(pin.WindowHandle, -20).ToInt64() & 0x20);
                pin.Rotate90(); pin.Mirror(); pin.OriginalSize();
                Assert.Equal(8, pin.GetImage().PixelWidth);
                Assert.Equal(12, pin.GetImage().PixelHeight);
                Assert.Equal(1, pin.Zoom);
                Assert.True(pin.GetSnapshot().Mirrored);
                Assert.Equal(270, pin.GetSnapshot().Rotation); // Canonical original-mirror-then-rotation state.
            }
            manager.ToggleVisibility(); Assert.All(manager.Windows, pin => Assert.False(pin.IsVisible));
            manager.ToggleVisibility(); Assert.All(manager.Windows, pin => Assert.True(pin.IsVisible));
            manager.ToggleTopmost(); Assert.All(manager.Windows, pin => Assert.True(pin.Topmost));
            manager.CloseAll(); Pump();
            Assert.Equal(0, manager.Count);
            Assert.Empty(manager.Snapshots);
            Assert.All(handles, handle => Assert.False(IsWindow(handle)));
            SettleGraphics(collect: false);
            uint afterSettleGdi = GetGuiResources(process.Handle, 0);
            Assert.True(afterSettleGdi <= beforeGdi + 16,
                $"First concurrent batch exceeded the measured shared-resource allowance: before={beforeGdi}, after close/settle={afterSettleGdi}.");
            SettleGraphics(collect: true);
            uint afterCollectionGdi = GetGuiResources(process.Handle, 0);
            Assert.True(afterCollectionGdi <= beforeGdi + 16,
                $"GDI resources: before={beforeGdi}, after close/settle={afterSettleGdi}, after managed collection={afterCollectionGdi}.");
            resourceReport = $"First concurrent batch: before={beforeGdi}, after close without GC={afterSettleGdi}, after GC={afterCollectionGdi}; all 20 HWNDs released. Shared-cache allowance=16, steady-state growth tested separately.";
        });
        TestContext.Current.TestOutputHelper?.WriteLine(resourceReport);
    }

    [Fact]
    public async Task FivePinBatchesReleaseImagesWindowsAndDoNotAccumulateGdiHandles()
    {
        var samples = new List<string>();
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using (var warmup = new PinManager())
            {
                var pin = warmup.Create(CreateImage(320, 180));
                pin.Rotate90(); pin.Mirror(); pin.SetZoom(.75);
                SettleGraphics(collect: false);
                pin.Close(); SettleGraphics(collect: false);
            }
            using var process = Process.GetCurrentProcess();
            uint beforeFirstBatch = GetGuiResources(process.Handle, 0);
            uint fixedBaseline = 0;
            for (int round = 0; round < 5; round++)
            {
                var references = CreateAndCloseBatch();
                SettleGraphics(collect: false);
                uint settled = GetGuiResources(process.Handle, 0);
                if (round == 0)
                {
                    Assert.True(settled <= beforeFirstBatch + 16,
                        $"First concurrent batch: GDI grew from {beforeFirstBatch} to {settled}; allowance=16.");
                    fixedBaseline = settled;
                }
                else Assert.True(settled <= fixedBaseline + 4,
                    $"Round {round + 1}: GDI grew from fixed first-batch baseline {fixedBaseline} to {settled} without GC.");
                SettleGraphics(collect: true);
                Assert.All(references.Windows, reference => Assert.False(reference.TryGetTarget(out _)));
                Assert.All(references.Images, reference => Assert.False(reference.TryGetTarget(out _)));
                uint after = GetGuiResources(process.Handle, 0);
                Assert.True(after <= fixedBaseline + 4, $"Round {round + 1}: GDI grew from fixed baseline {fixedBaseline} to {after} after collection.");
                samples.Add($"Round {round + 1}: before first={beforeFirstBatch}, live={references.LiveGdi}, no-GC settled={settled}, after GC={after}, fixed baseline={fixedBaseline}; 20 HWNDs released, all image/window weak references collected.");
            }
        });
        foreach (string sample in samples) TestContext.Current.TestOutputHelper?.WriteLine(sample);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<PinWindow>[] Windows, WeakReference<BitmapSource>[] Images, uint LiveGdi) CreateAndCloseBatch()
    {
        using var manager = new PinManager();
        var windows = new List<WeakReference<PinWindow>>();
        var images = new List<WeakReference<BitmapSource>>();
        for (int index = 0; index < 20; index++)
        {
            var bitmap = CreateImage(320, 180);
            var pin = manager.Create(bitmap);
            pin.Rotate90(); pin.Mirror(); pin.SetZoom(.75);
            windows.Add(new WeakReference<PinWindow>(pin));
            images.Add(new WeakReference<BitmapSource>(bitmap));
        }
        SettleGraphics(collect: false); // Exercise composed surfaces, not just windows closed before their first frame.
        using var process = Process.GetCurrentProcess();
        uint live = GetGuiResources(process.Handle, 0);
        nint[] handles = manager.Windows.Select(window => window.WindowHandle).ToArray();
        manager.CloseAll();
        Assert.All(handles, handle => Assert.False(IsWindow(handle)));
        Assert.Equal(0, manager.Count);
        return (windows.ToArray(), images.ToArray(), live);
    }

    [Fact]
    public async Task DisplayChangeRestoresOffscreenPinWithoutChangingImageScale()
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            var displays = new DisplayGeometryService().GetDisplays();
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(640, 360));
            Pump();
            PixelRect before = pin.PhysicalBounds;
            double zoom = pin.Zoom;
            Assert.True(SetWindowPos(pin.WindowHandle, 0, displays.Max(display => display.Bounds.Right) + 300,
                displays.Max(display => display.Bounds.Bottom) + 300, before.Width, before.Height, 0x14));
            SendMessage(pin.WindowHandle, 0x007E, 0, 0); // Only this test's own window receives the display notification.
            Pump();
            PixelRect after = pin.PhysicalBounds;
            Assert.Equal(before.Width, after.Width);
            Assert.Equal(before.Height, after.Height);
            Assert.Equal(zoom, pin.Zoom);
            Assert.Contains(displays, display =>
            {
                PixelRect visible = display.WorkingArea.Intersect(after);
                return visible.Width >= 32 && visible.Height >= 32;
            });

            // A queued display callback must not access a pin whose HWND was closed meanwhile.
            SendMessage(pin.WindowHandle, 0x007E, 0, 0);
            pin.Close(); Pump();
            Assert.Equal(0, manager.Count);
        });
    }

    [Fact]
    public async Task SurfaceBudgetRejectsZoomBeforeChangingGeometryAndCloseReleasesCapacity()
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var manager = new PinManager(maxSurfacePixels: 12 * 8 * 4);
            var image = CreateImage();
            var first = manager.Create(image);
            var second = manager.Create(image);
            PixelRect before = first.PhysicalBounds;
            manager.ToggleVisibility(); // Hidden windows retain their allocation budget.
            Assert.Equal(12L * 8 * 2, manager.SurfacePixels);
            Assert.Throws<InvalidOperationException>(() => first.SetZoom(2));
            Assert.Equal(before, first.PhysicalBounds);
            Assert.Equal(1, first.Zoom);
            Assert.Equal(12L * 8 * 2, manager.SurfacePixels);
            second.Close();
            first.SetZoom(2); Pump();
            Assert.Equal(12L * 8 * 4, manager.SurfacePixels);
            Assert.Throws<InvalidOperationException>(() => manager.Create(image));
            Assert.Equal(1, manager.Count);
            Assert.Equal(12L * 8 * 4, manager.SurfacePixels);
            first.Close();
            Assert.Equal(0, manager.SurfacePixels);
            manager.Create(image).Close();
            Assert.Equal(0, manager.SurfacePixels);
        });
    }

    [Fact]
    public async Task PerWindowSurfaceLimitRejectsHugeZoomWithoutAllocatingIt()
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(640, 360));
            PixelRect before = pin.PhysicalBounds;
            double zoom = pin.Zoom;
            long allocated = manager.SurfacePixels;
            Assert.Throws<InvalidOperationException>(() => pin.SetZoom(16));
            Assert.Equal(before, pin.PhysicalBounds);
            Assert.Equal(zoom, pin.Zoom);
            Assert.Equal(allocated, manager.SurfacePixels);
            Assert.True(allocated <= PinManager.MaximumSurfacePixelsPerWindow);
        });
    }

    [Fact]
    public async Task PinCountAndPixelBudgetsRejectExcessAndReleaseCapacityOnClose()
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var countLimited = new PinManager(maxCount: 1);
            var image = CreateImage();
            var first = countLimited.Create(image);
            Assert.Throws<InvalidOperationException>(() => countLimited.Create(image));
            first.Close();
            countLimited.Create(image).Close();
            using var pixelsLimited = new PinManager(maxPixels: 12 * 8);
            pixelsLimited.Create(image);
            Assert.Throws<InvalidOperationException>(() => pixelsLimited.Create(image));
            pixelsLimited.CloseAll(); Assert.Equal(0, pixelsLimited.Count);
        });
    }

    [Theory]
    [InlineData("zoom-out")]
    [InlineData("rotate")]
    [InlineData("mirror")]
    [InlineData("restore")]
    public async Task SmallLayoutZoomDoesNotJumpUpDuringNormalPinOperations(string operation)
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(100, 3000));
            var before = pin.PhysicalBounds;
            var slot = new PinLayoutSlot(before.X, before.Y, .02, 1, false, true, false);
            manager.ApplyLayout([pin.Id], new("Small", new[] { slot }));
            Pump(); before = pin.PhysicalBounds;
            Assert.Equal(2, before.Width); Assert.Equal(60, before.Height);
            if (operation == "zoom-out") pin.SetZoom(pin.Zoom / 1.1, new(before.X, before.Y));
            else if (operation == "rotate") pin.Rotate90();
            else if (operation == "mirror") pin.Mirror();
            else pin.SetZoom(pin.GetSnapshot().Zoom, new(before.X, before.Y));
            Pump();
            double expected = operation == "zoom-out" ? .02 / 1.1 : .02;
            Assert.Equal(expected, pin.Zoom);
            Assert.Equal(operation == "rotate" ? 60 : 2, pin.PhysicalBounds.Width);
            Assert.Equal(operation == "rotate" ? 2 : (int)Math.Round(3000 * expected), pin.PhysicalBounds.Height);
            Assert.Equal((long)pin.PhysicalBounds.Width * pin.PhysicalBounds.Height, manager.SurfacePixels);
            Assert.Equal(operation == "rotate" ? 3000 : 100, pin.GetImage().PixelWidth);
            Assert.Equal(operation == "rotate" ? 100 : 3000, pin.GetImage().PixelHeight);
        });
    }

    [Fact]
    public async Task LongImageCanShrinkToOnePixelOnItsLongAxisWithoutUnboundedSurfaceAllocation()
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(100, 3000));
            pin.SetZoom(0); Pump();
            Assert.Equal(1d / 3000, pin.Zoom);
            Assert.True(pin.PhysicalBounds.Width == 1 && pin.PhysicalBounds.Height == 1,
                $"One-pixel request: physical={pin.PhysicalBounds}, WPF={pin.Width}x{pin.Height}, Actual={pin.ActualWidth}x{pin.ActualHeight}, budget={manager.SurfacePixels}");
            Assert.Equal(1, manager.SurfacePixels);
            pin.SetZoom(1); Pump();
            Assert.Equal(100, pin.PhysicalBounds.Width); Assert.Equal(3000, pin.PhysicalBounds.Height);
            pin.Close(); Assert.Equal(0, manager.SurfacePixels);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSizeAndRotationPreservePhysicalAspectBeyondTheDesktop(bool portrait)
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            var work = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            int width = portrait ? 100 : work.Width + 512;
            int height = portrait ? work.Height + 512 : 100;
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(width, height));
            pin.OriginalSize(); Pump();
            Assert.Equal(1, pin.Zoom);
            Assert.Equal(width, pin.PhysicalBounds.Width); Assert.Equal(height, pin.PhysicalBounds.Height);
            Assert.Equal((long)width * height, manager.SurfacePixels);
            pin.Rotate90(); Pump();
            Assert.Equal(height, pin.PhysicalBounds.Width); Assert.Equal(width, pin.PhysicalBounds.Height);
            Assert.Equal(1, pin.Zoom); Assert.Equal((long)width * height, manager.SurfacePixels);
            pin.Mirror(); Pump();
            Assert.Equal(height, pin.PhysicalBounds.Width); Assert.Equal(width, pin.PhysicalBounds.Height);
            Assert.Equal(height, pin.GetImage().PixelWidth); Assert.Equal(width, pin.GetImage().PixelHeight);
        });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 20)]
    [InlineData(20, 1)]
    public async Task SinglePixelImageAxesMatchNativeSizeAndSurfaceBudget(int width, int height)
    {
        await OnSta(() =>
        {
            using var dpi = new TestDpiScope();
            using var manager = new PinManager();
            var pin = manager.Create(CreateImage(width, height)); Pump();
            Assert.Equal(width, pin.PhysicalBounds.Width); Assert.Equal(height, pin.PhysicalBounds.Height);
            Assert.Equal((long)width * height, manager.SurfacePixels);
            pin.Rotate90(); Pump();
            Assert.Equal(height, pin.PhysicalBounds.Width); Assert.Equal(width, pin.PhysicalBounds.Height);
            pin.Hide(); pin.SetVisible(true); Pump();
            Assert.Equal(height, pin.PhysicalBounds.Width); Assert.Equal(width, pin.PhysicalBounds.Height);
            Assert.Equal((long)width * height, manager.SurfacePixels);
        });
    }

    [Fact]
    public Task MaximumResolutionPinsKeepFullPixelsAndReleaseCapacityOnClose() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var firstImage = CreateImage(8000, 4000); var secondImage = CreateImage(4000, 8000);
        var first = manager.Create(firstImage); first.Topmost = false;
        var second = manager.Create(secondImage); second.Topmost = false; Pump();
        Assert.Same(firstImage, first.GetImage()); Assert.Same(secondImage, second.GetImage());
        var workAreas = new DisplayGeometryService().GetDisplays().Select(x => x.WorkingArea).ToArray();
        Assert.Contains(workAreas, work => work.Contains(first.PhysicalBounds));
        Assert.Contains(workAreas, work => work.Contains(second.PhysicalBounds));
        Assert.InRange((long)first.PhysicalBounds.Width * first.PhysicalBounds.Height, 1, PinManager.MaximumSurfacePixelsPerWindow);
        Assert.InRange((long)second.PhysicalBounds.Width * second.PhysicalBounds.Height, 1, PinManager.MaximumSurfacePixelsPerWindow);
        long allocated = manager.SurfacePixels;
        Assert.Throws<InvalidOperationException>(() => manager.Create(CreateImage())); Assert.Equal(2, manager.Count); Assert.Equal(allocated, manager.SurfacePixels);
        nint handle = first.WindowHandle; first.Close(); Assert.False(IsWindow(handle));
        var replacement = manager.Create(firstImage); replacement.Topmost = false; Assert.Equal(2, manager.Count);
        manager.CloseAll(); Assert.Equal(0, manager.Count); Assert.Equal(0, manager.SurfacePixels);
    });

    [Theory]
    [InlineData(.5)]
    [InlineData(1.5)]
    public Task ResizeUsesOneNativeSizeChangeAndSynchronizesWpfDimensions(double zoom) => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage(640, 360)); pin.Topmost = false; Pump();
        var before = pin.PhysicalBounds; var anchor = new PixelPoint(before.X + 160, before.Y + 90);
        var observed = new List<PixelRect>(); var source = System.Windows.Interop.HwndSource.FromHwnd(pin.WindowHandle)!;
        nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        { if (message == 0x0005) observed.Add(pin.PhysicalBounds); return 0; }
        source.AddHook(Hook);
        try
        {
            pin.SetZoom(zoom, anchor); Pump();
            var bounds = pin.PhysicalBounds; var onlySize = Assert.Single(observed);
            Assert.Equal(bounds, onlySize); Assert.Equal((int)(640 * zoom), bounds.Width); Assert.Equal((int)(360 * zoom), bounds.Height);
            Assert.Equal(anchor.X - (int)(160 * zoom), bounds.X); Assert.Equal(anchor.Y - (int)(90 * zoom), bounds.Y);
            uint actualDpi = new DisplayGeometryService().GetDpiForWindow(pin.WindowHandle);
            Assert.Equal(bounds.Width * 96d / actualDpi, pin.Width, 6); Assert.Equal(bounds.Height * 96d / actualDpi, pin.Height, 6);
            Assert.Equal(pin.Width, pin.ActualWidth, 6); Assert.Equal(pin.Height, pin.ActualHeight, 6);
            Assert.Equal((long)bounds.Width * bounds.Height, manager.SurfacePixels);
        }
        finally { source.RemoveHook(Hook); }
    });

    [Theory]
    [InlineData(120, 1.1)]
    [InlineData(240, 1.21)]
    [InlineData(30, 1.0241136890844451)]
    [InlineData(-120, .9090909090909091)]
    [InlineData(-240, .8264462809917356)]
    [InlineData(0, 1)]
    public Task WheelUsesActualDeltaRatherThanOnlyDirection(int delta, double expected) => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage(640, 360)); pin.Topmost = false;
        pin.HandleWheel(delta, pin.PhysicalBounds.Origin, false);
        Assert.Equal(1, pin.Zoom); Assert.Equal(delta != 0, pin.IsWheelZoomPending);
        PumpFor(TimeSpan.FromMilliseconds(80));
        Assert.Equal(expected, pin.Zoom, 10); Assert.False(pin.IsWheelZoomPending);
    });

    [Fact]
    public Task WheelBurstAccumulatesFractionalStepsAndUsesLatestVisibleAnchorOnce() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage(640, 360)); pin.Topmost = false; Pump();
        var before = pin.PhysicalBounds; var latest = new PixelPoint(before.X + 200, before.Y + 110); int sizeMessages = 0;
        var source = System.Windows.Interop.HwndSource.FromHwnd(pin.WindowHandle)!;
        nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled) { if (message == 0x0005) sizeMessages++; return 0; }
        source.AddHook(Hook);
        try
        {
            for (int index = 0; index < 7; index++) pin.HandleWheel(30, before.Origin, false);
            pin.HandleWheel(30, latest, false); Assert.Equal(0, sizeMessages); Assert.Equal(before, pin.PhysicalBounds);
            PumpFor(TimeSpan.FromMilliseconds(80)); Assert.Equal(1, sizeMessages); Assert.Equal(1.21, pin.Zoom, 10);
            Assert.Equal(new PixelRect(latest.X - 242, latest.Y - 133, 774, 436), pin.PhysicalBounds);
            Assert.Equal(774L * 436, manager.SurfacePixels);
        }
        finally { source.RemoveHook(Hook); }
    });

    [Theory]
    [InlineData("close")]
    [InlineData("hide")]
    [InlineData("lock")]
    [InlineData("pass-through")]
    [InlineData("absolute-zoom")]
    [InlineData("move")]
    [InlineData("rotate")]
    [InlineData("mirror")]
    [InlineData("group")]
    [InlineData("layout")]
    [InlineData("display-change")]
    public Task PendingWheelCannotApplyAfterAReplacementInteraction(string operation) => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage(640, 360)); pin.Topmost = false;
        pin.HandleWheel(240, pin.PhysicalBounds.Origin, false); Assert.True(pin.IsWheelZoomPending);
        switch (operation)
        {
            case "close": pin.Close(); break;
            case "hide": manager.ToggleVisibility(); break;
            case "lock": pin.SetLocked(true); break;
            case "pass-through": pin.SetPassThrough(true); break;
            case "absolute-zoom": pin.SetZoom(.75); break;
            case "move": pin.MoveTo(new(100, 100)); break;
            case "rotate": pin.Rotate90(); break;
            case "mirror": pin.Mirror(); break;
            case "group": pin.SetGroup("分组切换"); break;
            case "layout": manager.ApplyLayout([pin.Id], manager.CaptureLayout([pin.Id], "Owned")); break;
            case "display-change": SendMessage(pin.WindowHandle, 0x007E, 0, 0); break;
        }
        Assert.False(pin.IsWheelZoomPending); double expectedZoom = pin.Zoom; var expectedBounds = pin.PhysicalBounds;
        PumpFor(TimeSpan.FromMilliseconds(80)); Assert.Equal(expectedZoom, pin.Zoom); Assert.Equal(expectedBounds, pin.PhysicalBounds);
        if (operation == "close") { Assert.Equal(0, manager.Count); return; }
        pin.SetLocked(false); pin.SetPassThrough(false); pin.SetVisible(true);
        pin.HandleWheel(-120, pin.PhysicalBounds.Origin, false); PumpFor(TimeSpan.FromMilliseconds(80));
        Assert.True(pin.Zoom < expectedZoom); Assert.False(pin.IsWheelZoomPending);
    });

    [Fact]
    public Task ControlWheelUsesFractionalOpacityWhilePositionIsLocked() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage()); pin.Topmost = false; pin.SetOpacity(.5); pin.SetLocked(true);
        pin.HandleWheel(30, pin.PhysicalBounds.Origin, true); Assert.Equal(.5125, pin.Opacity, 10);
        pin.HandleWheel(240, pin.PhysicalBounds.Origin, true); Assert.Equal(.6125, pin.Opacity, 10);
        pin.HandleWheel(-120, pin.PhysicalBounds.Origin, true); Assert.Equal(.5625, pin.Opacity, 10);
        pin.HandleWheel(120, pin.PhysicalBounds.Origin, false); Assert.False(pin.IsWheelZoomPending); Assert.Equal(1, pin.Zoom);
    });

    [Fact]
    public Task RejectedWheelBudgetKeepsOldImageAndAllowsNextInput() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager(maxSurfacePixels: 96);
        var bitmap = CreateImage(); var pin = manager.Create(bitmap); pin.Topmost = false; var before = pin.PhysicalBounds;
        pin.HandleWheel(240, before.Origin, false); PumpFor(TimeSpan.FromMilliseconds(80));
        Assert.Equal(1, pin.Zoom); Assert.Equal(before, pin.PhysicalBounds); Assert.Equal(96, manager.SurfacePixels); Assert.Same(bitmap, pin.GetImage());
        Assert.False(pin.IsWheelZoomPending); Assert.NotNull(pin.ToolTip);
        pin.HandleWheel(-120, before.Origin, false); PumpFor(TimeSpan.FromMilliseconds(80));
        Assert.True(pin.Zoom < 1); Assert.True(manager.SurfacePixels < 96);
    });

    [Fact]
    public Task ExtremeWheelDeltaRemainsBoundedAndOppositeBurstDoesNotResize() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); using var manager = new PinManager();
        var pin = manager.Create(CreateImage()); pin.Topmost = false; var before = pin.PhysicalBounds;
        pin.HandleWheel(120, before.Origin, false); pin.HandleWheel(-120, before.Origin, false);
        PumpFor(TimeSpan.FromMilliseconds(80)); Assert.Equal(1, pin.Zoom); Assert.Equal(before, pin.PhysicalBounds);
        pin.HandleWheel(int.MaxValue, before.Origin, false); PumpFor(TimeSpan.FromMilliseconds(80)); Assert.Equal(16, pin.Zoom);
        pin.HandleWheel(int.MinValue, pin.PhysicalBounds.Origin, false); PumpFor(TimeSpan.FromMilliseconds(80)); Assert.Equal(.05, pin.Zoom);
        Assert.Equal(1, manager.SurfacePixels);
    });

    [Fact]
    public Task QueuedWheelDoesNotKeepClosedWindowOrImageAlive() => OnSta(() =>
    {
        using var dpi = new TestDpiScope(); var references = CreateQueuedAndClose();
        SettleGraphics(collect: true);
        Assert.False(references.Window.TryGetTarget(out _)); Assert.False(references.Image.TryGetTarget(out _));
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<PinWindow> Window, WeakReference<BitmapSource> Image) CreateQueuedAndClose()
    {
        using var manager = new PinManager(); var bitmap = CreateImage(640, 360); var pin = manager.Create(bitmap); pin.Topmost = false;
        pin.HandleWheel(120, pin.PhysicalBounds.Origin, false); Assert.True(pin.IsWheelZoomPending);
        var result = (new WeakReference<PinWindow>(pin), new WeakReference<BitmapSource>(bitmap));
        pin.Close(); Assert.False(pin.IsWheelZoomPending); Assert.Equal(0, manager.SurfacePixels); return result;
    }

    private static BitmapSource CreateImage(int width = 12, int height = 8)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = (byte)(index % 251); pixels[index + 1] = 127; pixels[index + 2] = 31; pixels[index + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze(); return image;
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    private static void SettleGraphics(bool collect)
    {
        // ApplicationIdle drains the UI queue, not WPF's separate composition thread.
        PumpFor(TimeSpan.FromMilliseconds(150));
        DwmFlush(); Pump();
        if (!collect) return;
        // Test-only collection distinguishes retained references from deferred SafeHandle release.
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        PumpFor(TimeSpan.FromMilliseconds(150));
        DwmFlush(); Pump();
    }
    private static void PumpFor(TimeSpan interval)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    private sealed class TestDpiScope : IDisposable
    {
        private readonly nint previous = SetThreadDpiAwarenessContext(new nint(-4));
        public TestDpiScope() => Assert.NotEqual(nint.Zero, previous);
        public void Dispose() => SetThreadDpiAwarenessContext(previous);
    }
    private static async Task OnSta(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception error) { completed.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "SnapFusion real pin test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
