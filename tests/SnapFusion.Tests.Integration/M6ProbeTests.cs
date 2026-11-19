using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class M6ProbeTests
{
    [Fact]
    public Task RecordingProbeFixtureKeepsItsPhysicalPixelOracleAtDesktopDpi() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (cancellationToken, _) =>
        {
            var fixture = new Window
            {
                Title = "Owned M6 physical-size regression", Width = 640, Height = 360,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                ShowActivated = false, ShowInTaskbar = false, Background = Brushes.CornflowerBlue
            };
            try
            {
                fixture.Show();
                var expected = M6Probe.PlacePhysicalFixture(fixture);
                await fixture.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, cancellationToken);
                var actual = ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle);
                Assert.Equal(640, expected.Width);
                Assert.Equal(360, expected.Height);
                Assert.Equal(expected, actual);
                DpiScale dpi = VisualTreeHelper.GetDpi(fixture);
                Assert.Equal(640, (int)Math.Round(fixture.ActualWidth * dpi.DpiScaleX));
                Assert.Equal(360, (int)Math.Round(fixture.ActualHeight * dpi.DpiScaleY));
            }
            finally { fixture.Close(); }
        }, TestContext.Current.CancellationToken, null);
}
