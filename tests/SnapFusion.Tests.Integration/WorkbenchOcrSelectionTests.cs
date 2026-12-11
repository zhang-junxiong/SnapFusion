using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class AdvancedToolsWindowTests
{
    [Fact]
    public Task OcrSelectionLinksTextAndImageUntilTheTextIsEdited() => OnSta(async () =>
    {
        var window = new AdvancedToolsWindow(Fixture(100, 60), _ => false, _ => false);
        try
        {
            window.OcrReader = (_, _, _) => Task.FromResult<IReadOnlyList<RecognitionItem>>([
                new("first", new Int32Rect(1, 2, 30, 12)),
                new("second", new Int32Rect(2, 32, 45, 15))
            ]);
            window.Show(); await Idle();
            await Click(window, "开始文字识别");
            var text = Named<TextBox>(window, "可编辑的 OCR 识别结果");
            Assert.True(window.SelectOcrLineAt(new Point(3, 33)));
            Assert.Equal("second", text.SelectedText);
            text.Select(0, 2);
            var selected = Descendants<System.Windows.Shapes.Path>(window)
                .Select(p => p.Data).OfType<GeometryGroup>()
                .Single(g => g.Children.OfType<RectangleGeometry>().Any(r => r.Rect == new Rect(1, 2, 30, 12)));
            Assert.Equal(new Rect(1, 2, 30, 12), selected.Bounds);
            text.Text = "a corrected result";
            Assert.False(window.SelectOcrLineAt(new Point(3, 33)));
            Assert.True(Button(window, "复制文字结果").IsEnabled);
        }
        finally { window.Close(); }
    });
}
