using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Diagnostics;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class NativeScreenPixelReaderTests
{
    [Fact]
    public void NegativeOriginAndExclusiveEdgesMapToTheSameTopDownBgrPixels()
    {
        var owned = new PixelRect(-90, -60, 100, 80);
        PixelPoint[] points = [new(-80, -50), new(-20, 10), new(-90, -60)];
        var bounds = NativeScreenPixelReader.BoundingRectangle(owned, points);
        Assert.Equal(new PixelRect(-90, -60, 71, 71), bounds);
        Assert.Equal(0, NativeScreenPixelReader.PixelOffset(bounds, points[2]));
        Assert.Equal(20160, NativeScreenPixelReader.PixelOffset(bounds, points[1]));
        Assert.Equal(0x00563412u, NativeScreenPixelReader.BgrToColorRef(0xAB123456));
        Assert.Equal(0x00563412u, NativeScreenPixelReader.BgrToColorRef(0x00123456));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeScreenPixelReader.PixelOffset(bounds, new(bounds.Right, bounds.Y)));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeScreenPixelReader.BoundingRectangle(owned, [new(owned.Right, owned.Y)]));
        Assert.Throws<ArgumentException>(() => NativeScreenPixelReader.BoundingRectangle(owned, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeScreenPixelReader.BoundingRectangle(new(0, 0, 8000, 8000), [new(0, 0), new(7999, 7999)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeScreenPixelReader.BoundingRectangle(new(0, 0, int.MaxValue, int.MaxValue),
            [new(0, 0), new(int.MaxValue - 1, int.MaxValue - 1)]));
    }

    [Theory]
    [InlineData(2, 0u, 1)]
    [InlineData(1, 1u, 1)]
    [InlineData(1, uint.MaxValue, 1)]
    [InlineData(1, 0u, 0)]
    public void UnsupportedScreenMappingsFailInsteadOfChangingPixelCoordinates(int mode, uint layout, int caps) =>
        Assert.Throws<NotSupportedException>(() => NativeScreenPixelReader.ValidateScreenLayout(mode, layout, caps));

    [Fact]
    public void CancellationBeforeReadDoesNotTouchTheScreen()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => NativeScreenPixelReader.Read(new(0, 0, 20, 20), [new(4, 4)], cancelled.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OneScreenReadbackMatchesEveryGetPixelRgbIncludingLayeredWindows(bool layered) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("native-pixel-oracle-equivalence");
            var area = new DisplayGeometryService().GetDisplays()[0].WorkingArea;
            int width = Math.Min(600, area.Width - 32), height = Math.Min(400, area.Height - 32);
            Assert.True(width >= 160 && height >= 120, "The owned stable oracle scene must fit on the actual display.");
            var bounds = new PixelRect(area.X + 16, area.Y + 16, width, height);
            var scene = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true,
                Background = new SolidColorBrush(Color.FromRgb(24, 80, 136)), Width = width, Height = height
            };
            Window? overlay = null;
            try
            {
                scene.Show(); await Place(scene, bounds);
                if (layered)
                {
                    overlay = new Window
                    {
                        Owner = scene, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                        AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Topmost = true,
                        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(128, 232, 64, 32)), Margin = new Thickness(8) },
                        Width = width / 2, Height = height / 2
                    };
                    overlay.Show();
                    await Place(overlay, new(bounds.X + width / 4, bounds.Y + height / 4, width / 2, height / 2));
                    Assert.NotEqual(0, GetWindowLongPtr(new WindowInteropHelper(overlay).Handle, -20).ToInt64() & 0x80000);
                }
                await G02TestSupport.Settle(token);
                PixelPoint[] points = [new(bounds.X + 4, bounds.Y + 4), new(bounds.Right - 5, bounds.Y + 4),
                    new(bounds.X + width / 2, bounds.Y + height / 2), new(bounds.X + 4, bounds.Bottom - 5), new(bounds.Right - 5, bounds.Bottom - 5)];
                uint[] reference = ReadScalar(points);
                const uint baseColor = 24 | (80 << 8) | (136 << 16);
                Assert.Equal(baseColor, reference[0]); Assert.Equal(baseColor, reference[1]);
                Assert.Equal(baseColor, reference[3]); Assert.Equal(baseColor, reference[4]);
                if (layered) Assert.NotEqual(baseColor, reference[2]); else Assert.Equal(baseColor, reference[2]);
                var first = NativeScreenPixelReader.Read(bounds, points, token);
                Assert.Equal(reference, first.ColorRefs);
                Assert.Equal(reference, ReadScalar(points)); // The independently observed scene remained stable.
                using var process = Process.GetCurrentProcess();
                uint resourcesBefore = GetGuiResources(process.Handle, 0);
                Assert.True(resourcesBefore > 0);
                var reads = new List<NativePixelReadback> { first };
                for (int index = 0; index < 12; index++)
                {
                    var value = NativeScreenPixelReader.Read(bounds, points, token);
                    Assert.Equal(reference, value.ColorRefs);
                    Assert.True(value.StartedQpc <= value.BlitStartedQpc && value.BlitStartedQpc <= value.PixelsReadyQpc && value.PixelsReadyQpc <= value.FinishedQpc);
                    Assert.True(bounds.Contains(value.Bounds));
                    reads.Add(value);
                }
                uint resourcesAfter = GetGuiResources(process.Handle, 0);
                Assert.True(resourcesAfter <= resourcesBefore + 2, $"GDI handles grew across 12 fully disposed reads: {resourcesBefore} -> {resourcesAfter}.");
                Assert.Equal(reference, ReadScalar(points));
                G02TestSupport.WriteJson(Path.Combine(directory, "report.json"), new
                {
                    passed = true, layered, bounds, points, reference, resourcesBefore, resourcesAfter, reads,
                    scope = "One CAPTUREBLT/NOMIRRORBITMAP screen readback versus independent GetPixel for the same five physical points on a stable owned ordinary/alpha-layered scene. RGB is exact; reserved DIB alpha is intentionally not an RGB oracle. No latency threshold or product speed claim."
                });
                TestContext.Current.TestOutputHelper!.WriteLine($"nativePixelOracle layered={layered};evidence={directory}");
            }
            finally { overlay?.Close(); scene.Close(); }
        }, TestContext.Current.CancellationToken, null);

    private static async Task Place(Window window, PixelRect bounds)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(G02TestSupport.SetWindowPos(new WindowInteropHelper(window).Handle, -1,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(bounds, G02TestSupport.WindowRect(new WindowInteropHelper(window).Handle));
    }

    private static uint[] ReadScalar(IReadOnlyList<PixelPoint> points)
    {
        nint dc = GetDC(0); Assert.NotEqual(0, dc);
        try
        {
            var values = new uint[points.Count];
            for (int index = 0; index < points.Count; index++)
            {
                values[index] = GetPixel(dc, points[index].X, points[index].Y);
                Assert.NotEqual(uint.MaxValue, values[index]);
            }
            return values;
        }
        finally { ReleaseDC(0, dc); }
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flags);
}
