using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class WindowShadowSettingsTests
{
    [Fact]
    public Task FourEdgesValidateIndependentlyAndCanResetWithoutLosingOtherSettings() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (_, _) =>
        {
            AppSettings? applied = null; int calls = 0;
            var window = new SettingsWindow(new AppSettings { CaptureAspectWidth = 16, CaptureAspectHeight = 9, AutoNumberFiles = true },
                value => { applied = value; calls++; return Task.FromResult<string?>("测试读取设置，不关闭窗口"); }) { ShowActivated = false };
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var advanced = Descendants<Expander>(window).Single(item => Equals(item.Header, "高级：窗口边缘与阴影"));
                Assert.False(advanced.IsExpanded);
                advanced.IsExpanded = true; window.UpdateLayout();
                var inputs = new[] { "左", "上", "右", "下" }.Select(edge => Descendants<TextBox>(window)
                    .Single(box => AutomationProperties.GetName(box) == "窗口阴影外扩" + edge)).ToArray();
                Assert.All(inputs, input => Assert.Equal("0", input.Text));
                string[] invalid = ["-1", "513", "x", ""];
                for (int index = 0; index < inputs.Length; index++)
                {
                    inputs[index].Text = invalid[index]; Click(window, "保存设置");
                    Assert.Equal(0, calls); Assert.Equal(invalid[index], inputs[index].Text); Assert.True(window.IsVisible);
                    Assert.Contains(Descendants<TextBlock>(window), item => item.Text.Contains("0–512 的整数", StringComparison.Ordinal));
                    inputs[index].Text = "0";
                }
                string[] valid = ["3", "11", "127", "512"];
                for (int index = 0; index < inputs.Length; index++) inputs[index].Text = valid[index];
                Click(window, "保存设置"); Assert.Equal(1, calls); Assert.NotNull(applied);
                Assert.Equal(new[] { 3, 11, 127, 512 }, new[] { applied.WindowShadowLeft, applied.WindowShadowTop, applied.WindowShadowRight, applied.WindowShadowBottom });
                Click(window, "不外扩"); Assert.All(inputs, input => Assert.Equal("0", input.Text));
                Click(window, "保存设置"); Assert.Equal(2, calls);
                Assert.Equal(new[] { 0, 0, 0, 0 }, new[] { applied.WindowShadowLeft, applied.WindowShadowTop, applied.WindowShadowRight, applied.WindowShadowBottom });
                Assert.True(applied.AutoNumberFiles); Assert.Equal(16, applied.CaptureAspectWidth); Assert.Equal(9, applied.CaptureAspectHeight);
            }
            finally { window.Close(); }
        }, TestContext.Current.CancellationToken, null);

    private static void Click(Window window, string text) => Descendants<Button>(window).Single(button => Equals(button.Content, text))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index); if (child is T found) yield return found;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
