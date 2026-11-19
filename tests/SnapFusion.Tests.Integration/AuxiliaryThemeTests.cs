using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Theory]
    [InlineData("compare")]
    [InlineData("attachment")]
    [InlineData("recording")]
    public Task ToolExplanationsResolveBothThemePalettesWithoutReopening(string kind) => WithToolWindow(kind, async window =>
    {
        TextBlock[] texts = kind switch
        {
            "compare" => [ThemeField<TextBlock>(window, "hint")],
            "attachment" => [ThemeField<TextBlock>(window, "environmentPreview")],
            _ => [
                Descendants<TextBlock>(window).Single(text => text.Text.StartsWith("最长 10 分钟 ·", StringComparison.Ordinal)),
                Descendants<TextBlock>(window).Single(text => text.Text.StartsWith("关闭窗口停止录制并保留暂存", StringComparison.Ordinal))
            ]
        };
        Assert.NotEmpty(texts);
        foreach (string theme in new[] { "Light", "Dark" })
        {
            var palette = AuxiliaryPalette(theme); window.Resources = palette; await SecondaryIdle();
            foreach (var text in texts) Assert.Same(palette["MutedForegroundBrush"], text.Foreground);
        }
    });

    [Fact]
    public Task HistoryMetadataAndValidationErrorsFollowLiveThemeChanges() => WithSecondary("history", async window =>
    {
        var history = (HistoryWindow)window;
        var descriptions = Descendants<TextBlock>(window).Where(text => text.Text.Contains("KiB", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(descriptions);
        var feedback = Field<TextBlock>(history, "tagFeedback");
        Field<TextBox>(history, "tags").Text = new string('a', 65);
        Descendants<Button>(window).Single(button => Equals(button.Content, "保存标签")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SecondaryIdle(); Assert.Contains("最多 16 个", feedback.Text);
        foreach (string theme in new[] { "Light", "Dark" })
        {
            var palette = AuxiliaryPalette(theme); window.Resources = palette; await SecondaryIdle();
            foreach (var text in descriptions) Assert.Same(palette["MutedForegroundBrush"], text.Foreground);
            Assert.Same(palette["MutedForegroundBrush"], Field<TextBlock>(history, "previewFeedback").Foreground);
            Assert.Same(palette["DangerBrush"], feedback.Foreground);
        }
        Field<TextBox>(history, "tags").Text = "valid";
        Assert.Same(window.Resources["ForegroundBrush"], feedback.Foreground);
    });

    [Fact]
    public Task PinManagementShellDoesNotOverrideTheApplicationPalette() => WithSecondary("pins", async window =>
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            var palette = AuxiliaryPalette(theme); window.Resources = palette; await SecondaryIdle();
            Assert.Same(palette["BackgroundBrush"], window.Background);
            Assert.Same(palette["ForegroundBrush"], window.Foreground);
        }
    }, show: false);

    private static T ThemeField<T>(Window window, string name) =>
        (T)window.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static ResourceDictionary AuxiliaryPalette(string theme)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "src", "SnapFusion.App", "Themes", theme + ".xaml");
            if (File.Exists(path)) return (ResourceDictionary)XamlReader.Parse(File.ReadAllText(path));
        }
        throw new FileNotFoundException("The application's theme palette was not found.");
    }
}
