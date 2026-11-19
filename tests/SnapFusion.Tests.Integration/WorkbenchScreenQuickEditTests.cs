using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData("当前屏幕")]
    [InlineData("全部屏幕")]
    [InlineData("截取指定屏幕")]
    public Task ScreenCaptureButtonsEnterQuickEditingAndCancelPreservesExistingDocument(string caption) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new DelayedExitCapture(); provider.Release.SetResult(ExitCaptureFrame());
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            var original = window.Editor;
            var drawer = ScreenEntryChildren<Expander>(window).Single(e => e.Header is string header && header.StartsWith("截图与录制选项"));
            drawer.IsExpanded = true; window.UpdateLayout();
            ScreenEntryChildren<Button>(window).Single(b => Equals(b.Content, caption)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForExitUiAsync(() => GetInlineHandoffField<QuickEditWindow?>(window, "activeQuickEdit")?.IsVisible == true);
            var quick = GetInlineHandoffField<QuickEditWindow>(window, "activeQuickEdit");
            Assert.Same(original, window.Editor);
            Assert.False(window.IsVisible);
            Assert.Equal(ExitCaptureFrame().Bounds, quick.Session.Selection);
            quick.CancelSession(); await quick.CleanupTask;
            await WaitForExitUiAsync(() => window.IsVisible && GetInlineHandoffField<QuickEditWindow?>(window, "activeQuickEdit") is null);
            Assert.Same(original, window.Editor);
        }
        finally { GetInlineHandoffField<QuickEditWindow?>(window, "activeQuickEdit")?.CancelSession(); await window.CloseSessionAsync(); }
    });

    private static IEnumerable<T> ScreenEntryChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T value) yield return value;
            foreach (var nested in ScreenEntryChildren<T>(child)) yield return nested;
        }
    }
}
