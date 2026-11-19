using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Fact]
    public Task PinTopmostChangesNativeStyleAndSurvivesImageOperations() => OnSta(() =>
    {
        using var manager = new PinManager();
        var pin = manager.Create(CreateImage(48, 32), new PixelPoint(1500, 800));
        Pump();
        AssertNativeTopmost(pin, true);
        pin.Topmost = false; Pump();
        AssertNativeTopmost(pin, false);
        pin.SetZoom(1.5); pin.Rotate90(); pin.Mirror(); pin.SetOpacity(.8); Pump();
        AssertNativeTopmost(pin, false);
        pin.Topmost = true; Pump();
        AssertNativeTopmost(pin, true);
        pin.Hide(); pin.ShowPin(); Pump();
        AssertNativeTopmost(pin, true);
        pin.Topmost = false; Pump();
        AssertNativeTopmost(pin, false);
    });

    [Fact]
    public Task GroupTopmostChangesEveryNativeWindow() => OnSta(() =>
    {
        using var manager = new PinManager();
        var first = manager.Create(CreateImage(48, 32), new PixelPoint(1500, 800));
        var second = manager.Create(CreateImage(48, 32), new PixelPoint(1560, 800));
        Pump();
        manager.ToggleTopmost(); Pump();
        AssertNativeTopmost(first, false); AssertNativeTopmost(second, false);
        manager.ToggleTopmost(); Pump();
        AssertNativeTopmost(first, true); AssertNativeTopmost(second, true);
    });

    private static void AssertNativeTopmost(PinWindow pin, bool expected)
    {
        long style = GetWindowLongPtr(pin.WindowHandle, -20).ToInt64();
        Assert.Equal(expected, pin.Topmost);
        Assert.True(((style & 8) != 0) == expected, $"Managed Topmost={pin.Topmost}; native WS_EX_TOPMOST={(style & 8) != 0}; extended style=0x{style:X}");
    }
}
