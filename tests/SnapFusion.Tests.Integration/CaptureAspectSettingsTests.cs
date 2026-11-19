using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class CaptureAspectSettingsTests
{
    [Theory]
    [InlineData("1:1 · 正方形", 1, 1)]
    [InlineData("4:3", 4, 3)]
    [InlineData("16:9", 16, 9)]
    public Task PresetSelectionIsAppliedAsLocalCaptureSettings(string label, int width, int height) => OnSta(async () =>
    {
        AppSettings? applied = null;
        var window = new SettingsWindow(new AppSettings(), settings => { applied = settings; return Task.FromResult<string?>("测试已读取设置"); }) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var ratio = Descendants<ComboBox>(window).Single(item => AutomationProperties.GetName(item) == "Shift 拖动固定比例");
            ratio.SelectedItem = ratio.Items.Cast<object>().Single(item => item.ToString() == label);
            Save(window);
            Assert.NotNull(applied);
            Assert.Equal(width, applied.CaptureAspectWidth);
            Assert.Equal(height, applied.CaptureAspectHeight);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("0", "7")]
    [InlineData("11", "1001")]
    [InlineData("abc", "7")]
    [InlineData("11", "-2")]
    public Task InvalidCustomRatioKeepsInputAndCanBeCorrectedWithoutLosingOtherSettings(string invalidWidth, string invalidHeight) => OnSta(async () =>
    {
        int calls = 0;
        AppSettings? applied = null;
        var window = new SettingsWindow(new AppSettings { CaptureAspectWidth = 11, CaptureAspectHeight = 7, AutoNumberFiles = true },
            settings => { calls++; applied = settings; return Task.FromResult<string?>("测试已读取设置"); }) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var ratio = Descendants<ComboBox>(window).Single(item => AutomationProperties.GetName(item) == "Shift 拖动固定比例");
            Assert.Equal("自定义", ratio.SelectedItem!.ToString());
            var width = Descendants<TextBox>(window).Single(item => AutomationProperties.GetName(item) == "固定比例宽");
            var height = Descendants<TextBox>(window).Single(item => AutomationProperties.GetName(item) == "固定比例高");
            Assert.Equal("11", width.Text); Assert.Equal("7", height.Text);
            width.Text = invalidWidth; height.Text = invalidHeight;
            Save(window);
            Assert.Equal(0, calls); Assert.True(window.IsVisible);
            Assert.Equal(invalidWidth, width.Text); Assert.Equal(invalidHeight, height.Text);
            Assert.Contains(Descendants<TextBlock>(window), item => item.Text.Contains("应为 1–1000 的整数", StringComparison.Ordinal));
            width.Text = "1000"; height.Text = "711";
            Save(window);
            Assert.Equal(1, calls); Assert.NotNull(applied);
            Assert.Equal(1000, applied.CaptureAspectWidth); Assert.Equal(711, applied.CaptureAspectHeight);
            Assert.True(applied.AutoNumberFiles);
        }
        finally { window.Close(); }
    });

    private static void Save(Window window) => Descendants<Button>(window).Single(button => Equals(button.Content, "保存设置")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(); completion.TrySetResult(); }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }));
                Dispatcher.Run();
            }
            catch (Exception error) { completion.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
