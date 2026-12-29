using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class WindowShadowSelectionTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NativeWindowMarginsPreviewAndExportTheOriginalFrozenSurroundings(bool includeBorders) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("configured-window-shadow");
            using var process = G02TestSupport.StartFixture("--g02-frames");
            nint backdrop = 0; CaptureOverlayWindow? overlay = null;
            var observations = new List<object>();
            try
            {
                var fixture = await G02TestSupport.ReadFixtureJsonAsync(process, token);
                backdrop = (nint)fixture.GetProperty("backdrop").GetProperty("handle").GetInt64();
                var desktop = new DisplayGeometryService().GetVirtualBounds();
                var margins = new WindowCaptureMargins(31, 23, 47, 79);
                var capture = new GdiCaptureProvider();
                foreach (string name in new[] { "standard", "borderless", "tool" })
                {
                    var info = fixture.GetProperty(name);
                    nint window = (nint)info.GetProperty("handle").GetInt64();
                    var original = ReadRect(info.GetProperty("windowRect"));
                    var center = new PixelPoint(original.X + original.Width / 2, original.Y + original.Height / 2);
                    G02TestSupport.RaiseTopmost(backdrop); G02TestSupport.RaiseTopmost(window);
                    await G02TestSupport.Settle(token);
                    var candidate = new Win32WindowLocator().FindCandidates(center, includeBorders).Single(item => item.Handle == window);
                    Assert.False(candidate.IsChild);
                    var captureBounds = PixelRect.FromEdges(Math.Max(desktop.X, candidate.Bounds.X - 96),
                        Math.Max(desktop.Y, candidate.Bounds.Y - 96), Math.Min(desktop.Right, candidate.Bounds.Right + 96),
                        Math.Min(desktop.Bottom, candidate.Bounds.Bottom + 96));
                    Assert.True(G02TestSupport.WindowRect(backdrop).Contains(captureBounds));
                    var frozen = await capture.CaptureAsync(new(captureBounds), token);
                    byte[] frozenHash = SHA256.HashData(frozen.Bgra32);
                    var expected = PixelRect.FromEdges(Math.Max(captureBounds.X, candidate.Bounds.X - 31),
                        Math.Max(captureBounds.Y, candidate.Bounds.Y - 23), Math.Min(captureBounds.Right, candidate.Bounds.Right + 47),
                        Math.Min(captureBounds.Bottom, candidate.Bounds.Bottom + 79));
                    Assert.NotEqual(candidate.Bounds, expected);
                    G02TestSupport.WriteNew(Path.Combine(directory, name + "-frozen.png"), ImageTransfer.EncodePng(ImageTransfer.ToBitmap(frozen)));

                    // Prove the source really changes before selection; confirmation must not recapture it.
                    ShowWindow(window, 0); await G02TestSupport.Settle(token);
                    var changed = await capture.CaptureAsync(new(captureBounds), token);
                    Assert.NotEqual(frozen.GetPixel(center), changed.GetPixel(center));
                    // Enter refreshes the pointer and can query a candidate again. Keep both inputs
                    // bound to the real pre-hide observation, including on that second lookup.
                    overlay = new CaptureOverlayWindow(captureBounds, includeBorders, regionOnly: includeBorders,
                        windowMargins: margins, locator: new FrozenHit(candidate), readCursor: () => center);
                    overlay.BindFrozenFrame(frozen);
                    Task<CaptureFrame?>? selected = includeBorders ? null : overlay.SelectAsync();
                    Task<PixelRect?>? region = includeBorders ? overlay.SelectRegionAsync() : null;
                    await G02TestSupport.UntilAsync(() => overlay.CandidateSnapshot.Count > 0, token);
                    Assert.Equal(candidate.Bounds, Assert.Single(overlay.CandidateSnapshot).Bounds);
                    Assert.Equal(expected, Hover(overlay));
                    Assert.Contains($"{expected.Width} × {expected.Height}", Field<TextBlock>(overlay, "selectionText").Text, StringComparison.Ordinal);

                    // Render the actual preview surface, omitting chrome/magnifier so a retained margin pixel is observable.
                    var surface = Field<FrameworkElement>(overlay, "surface");
                    var dpi = VisualTreeHelper.GetDpi(overlay);
                    var preview = new RenderTargetBitmap(frozen.Width, frozen.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                    preview.Render(surface);
                    G02TestSupport.WriteNew(Path.Combine(directory, name + "-preview.png"), ImageTransfer.EncodePng(preview));
                    var marginPoint = new PixelPoint(candidate.Bounds.X - 16, center.Y);
                    Assert.True(expected.Contains(marginPoint)); Assert.False(candidate.Bounds.Contains(marginPoint));
                    byte[] pixel = new byte[4];
                    preview.CopyPixels(new Int32Rect(marginPoint.X - frozen.Origin.X, marginPoint.Y - frozen.Origin.Y, 1, 1), pixel, 4, 0);
                    var expectedColor = frozen.GetPixel(marginPoint);
                    Assert.Equal(new[] { expectedColor.B, expectedColor.G, expectedColor.R, expectedColor.A }, pixel);

                    nint overlayHandle = new WindowInteropHelper(overlay).Handle;
                    G02TestSupport.SendKey(overlayHandle, G02TestSupport.VkReturn);
                    CaptureFrame result;
                    if (region is not null)
                    {
                        var bounds = await region.WaitAsync(TimeSpan.FromSeconds(3), token);
                        Assert.Equal(expected, bounds); result = frozen.Crop(bounds!.Value);
                    }
                    else result = Assert.IsType<CaptureFrame>(await selected!.WaitAsync(TimeSpan.FromSeconds(3), token));
                    Assert.Equal(expected, result.Bounds);
                    Assert.Equal(frozen.Crop(expected).Bgra32, result.Bgra32);
                    Assert.Equal(frozenHash, SHA256.HashData(frozen.Bgra32));
                    Assert.False(G02TestSupport.IsWindow(overlayHandle)); overlay = null;
                    G02TestSupport.WriteNew(Path.Combine(directory, name + "-output.png"), ImageTransfer.EncodePng(ImageTransfer.ToBitmap(result)));
                    int surroundingPixels = 0, nonBackgroundPixels = 0;
                    var background = new PixelColor(32, 64, 96, 255);
                    for (int y = expected.Y; y < expected.Bottom; y++)
                        for (int x = expected.X; x < expected.Right; x++)
                        {
                            var point = new PixelPoint(x, y); if (candidate.Bounds.Contains(point)) continue;
                            surroundingPixels++; if (frozen.GetPixel(point) != background) nonBackgroundPixels++;
                        }
                    observations.Add(new { name, includeBorders, candidate = candidate.Bounds, output = expected,
                        surroundingPixels, nonBackgroundPixels, firstFrozenPixelsPreserved = true, visiblePreviewPixelExact = true });
                }
                G02TestSupport.WriteJson(Path.Combine(directory, "report.json"), new
                {
                    passed = true, observations,
                    scope = "Real owned standard/borderless/tool windows and GDI frozen pixels. Only candidate/cursor model seeded after source hidden; Enter uses actual HWND. No physical pointer movement. Non-background margin pixels are observed, not an automatic shadow classifier; disabled system shadows may yield zero."
                });
                TestContext.Current.TestOutputHelper!.WriteLine($"windowShadow includeBorders={includeBorders};evidence={directory};{JsonSerializer.Serialize(observations)}");
            }
            finally { overlay?.Close(); G02TestSupport.EmergencyCleanup(process, backdrop); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task TabKeepsChildBoundsAndBaseHitTargetsWhileExpandingOnlyTopLevelOutput() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var frame = new CaptureFrame(new(100, 100), 480, 360, 480 * 4, Enumerable.Repeat((byte)127, 480 * 360 * 4).ToArray());
            var child = new WindowCandidate(11, new(220, 210, 80, 60), true);
            var top = new WindowCandidate(22, new(200, 190, 180, 130), false);
            var overlay = new CaptureOverlayWindow(frame, windowMargins: new(9, 13, 17, 21));
            try
            {
                var selected = overlay.SelectAsync();
                await PrepareCandidates(overlay, [child, top], new(240, 230), token);
                Assert.Equal(child.Bounds, Hover(overlay));
                var model = Field<SelectionModel>(overlay, "selection"); model.Select(child.Bounds); Set(overlay, "selectionFromWindow", true);
                nint handle = new WindowInteropHelper(overlay).Handle;
                G02TestSupport.SendKey(handle, G02TestSupport.VkTab);
                var expanded = new PixelRect(191, 177, 206, 164);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds == expanded, token);
                Assert.Equal(new[] { child, top }, overlay.CandidateSnapshot);
                G02TestSupport.SendKey(handle, G02TestSupport.VkTab);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds == child.Bounds, token);
                model.Clear(); Set(overlay, "candidateIndex", 1); Set(overlay, "cursor", new PixelPoint(195, 230));
                Assert.True(expanded.Contains(new PixelPoint(195, 230))); Assert.Null(Hover(overlay));
                G02TestSupport.SendKey(handle, G02TestSupport.VkEscape);
                Assert.Null(await selected.WaitAsync(TimeSpan.FromSeconds(3), token)); Assert.False(G02TestSupport.IsWindow(handle));
            }
            finally { overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    private sealed class FrozenHit(WindowCandidate candidate) : IWindowLocator
    {
        public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint point, bool includeInvisibleBorders = false) =>
            candidate.Bounds.Contains(point) ? [candidate] : [];
    }

    private static async Task PrepareCandidates(CaptureOverlayWindow overlay, IReadOnlyList<WindowCandidate> candidates, PixelPoint cursor, CancellationToken token)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Field<DispatcherTimer>(overlay, "pointerTimer").Stop();
        await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending"), token);
        Set(overlay, "candidates", candidates); Set(overlay, "candidateIndex", 0); Set(overlay, "cursor", cursor);
        Set(overlay, "sampleBitmap", null);
        typeof(CaptureOverlayWindow).GetMethod("RefreshSelectionVisuals", Private)!.Invoke(overlay, null);
        overlay.UpdateLayout();
    }
    private static PixelRect? Hover(CaptureOverlayWindow window) => (PixelRect?)typeof(CaptureOverlayWindow).GetProperty("HoverBounds", Private)!.GetValue(window);
    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Private)!.GetValue(value)!;
    private static void Set(object value, string name, object? field) => value.GetType().GetField(name, Private)!.SetValue(value, field);
    private static PixelRect ReadRect(JsonElement value) => new(value.GetProperty("x").GetInt32(), value.GetProperty("y").GetInt32(),
        value.GetProperty("width").GetInt32(), value.GetProperty("height").GetInt32());
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
}
