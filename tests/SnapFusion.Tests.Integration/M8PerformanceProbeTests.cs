using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    [Fact]
    public Task PerformanceProbeFixtureUsesTheWholePhysicalDisplayAndExactScenePixels() => OnSta(async () =>
    {
        var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
        var fixture = M8PerformanceProbe.CreateFixture(bounds);
        try
        {
            fixture.Show();
            Assert.Equal(bounds, M8PerformanceProbe.PlacePhysicalFixture(fixture, bounds));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(PriorityDwmFlush());
            Assert.Equal(bounds, ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle));
            var dpi = VisualTreeHelper.GetDpi(fixture);
            Assert.Equal(bounds.Width, (int)Math.Round(fixture.ActualWidth * dpi.DpiScaleX));
            Assert.Equal(bounds.Height, (int)Math.Round(fixture.ActualHeight * dpi.DpiScaleY));
            var frame = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(bounds), TestContext.Current.CancellationToken);
            Assert.Equal(bounds.Width, frame.Width); Assert.Equal(bounds.Height, frame.Height);
            // Read the entire interior, especially the lower/right half that a DIP mismatch can leave unpainted.
            for (int y = 2; y < frame.Height - 2; y++)
                for (int x = 2; x < frame.Width - 2; x++)
                {
                    int offset = (y * frame.Width + x) * 4;
                    if (frame.Bgra32[offset] != 172 || frame.Bgra32[offset + 1] != 104 ||
                        frame.Bgra32[offset + 2] != 36 || frame.Bgra32[offset + 3] != 255)
                        Assert.Fail($"Owned scene differs at ({x},{y}); expected BGRA 172,104,36,255.");
                }
        }
        finally { fixture.Close(); }
    });

    [Theory]
    [InlineData(null, 30, 200, true)]
    [InlineData(null, 30, 200.001, false)]
    [InlineData(null, 29, 100, false)]
    [InlineData(null, 31, 100, false)]
    [InlineData("failure", 30, 100, false)]
    [InlineData(null, 30, double.NaN, false)]
    public void PerformanceProbeCannotPassWithMissingSamplesOrAnExceededPresentationLimit(string? failure, int warmSamples, double p95, bool expected) =>
        Assert.Equal(expected, M8PerformanceProbe.MeetsMeasuredSliceGate(failure, warmSamples, p95));
}
