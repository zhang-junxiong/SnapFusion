using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class PinWindowTests
{
    [Theory]
    [InlineData("#3aF", true)]
    [InlineData("#33aaff", true)]
    [InlineData("rgb(51, 170, 255)", true)]
    [InlineData("rgb(256, 170, 255)", false)]
    [InlineData("#GGGGGG", false)]
    [InlineData("BIOS 033AAF", false)]
    public void ClipboardPinOnlyRecognizesExplicitColorLiterals(string value, bool expected)
    {
        Assert.Equal(expected, ClipboardPinContent.TryParseColor(value, out var parsed));
        if (expected) Assert.Equal(Color.FromRgb(51, 170, 255), parsed);
    }

    [Fact]
    public Task ClipboardCreatesFrozenColorAndWrappedTextImages() => OnSta(() =>
    {
        var card = ClipboardPinContent.RenderText("#33aaff");
        Assert.True(card.IsFrozen);
        var pixel = new byte[4];
        card.CopyPixels(new Int32Rect(8, 8, 1, 1), pixel, 4, 0);
        Assert.Equal(new byte[] { 255, 170, 51, 255 }, pixel);
        var multiline = ClipboardPinContent.RenderText("错误码 0x80700000\n请核对驱动版本");
        Assert.True(multiline.IsFrozen);
        Assert.True(multiline.PixelHeight > ClipboardPinContent.RenderText("单行").PixelHeight);
        Assert.Throws<InvalidOperationException>(() => ClipboardPinContent.RenderText("   "));
    });

    [Fact]
    public Task PinTextSelectionUsesCurrentPixelsAndClearsOnTransform() => OnSta(() =>
    {
        var original = CreateImage(96, 48);
        BitmapSource? inspected = null;
        using var manager = new PinManager(selectText: (bitmap, _) =>
        {
            inspected = bitmap;
            return Task.FromResult<IReadOnlyList<PinTextLine>>([new("ERR 123", new Int32Rect(3, 4, 40, 12))]);
        });
        var pin = manager.Create(original, new PixelPoint(100, 100));
        pin.Rotate90();
        pin.BeginTextSelectionAsync().GetAwaiter().GetResult();
        Assert.True(pin.TextSelectionActive);
        Assert.Same(pin.GetImage(), inspected);
        var root = (Grid)pin.Content;
        var layer = Assert.IsType<Grid>(root.Children[root.Children.Count - 1]);
        var canvas = Assert.IsType<Canvas>(Assert.IsType<Viewbox>(layer.Children[0]).Child);
        var line = Assert.IsType<Viewbox>(canvas.Children[0]);
        var field = Assert.IsType<TextBox>(line.Child);
        field.Select(4, 3);
        Assert.Equal("123", field.SelectedText);
        Assert.Equal(3d, Canvas.GetLeft(line));
        Assert.Equal((double)inspected!.PixelWidth, canvas.Width);
        pin.SetZoom(.5);
        Assert.True(pin.TextSelectionActive);
        pin.Mirror();
        Assert.False(pin.TextSelectionActive);
        Assert.False(pin.Focusable);
    });
}
