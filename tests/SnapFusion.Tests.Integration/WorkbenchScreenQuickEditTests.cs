using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task PinnedCaptureKeepsWorkbenchHiddenAndCanBeReopened() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new DelayedExitCapture(); provider.Release.SetResult(ExitCaptureFrame());
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window);
            Task capturing = window.CaptureAsync(false, inlineOutput: true);
            await WaitForExitUiAsync(() => GetInlineHandoffField<QuickEditWindow?>(window, "activeQuickEdit")?.IsVisible == true);
            var quick = GetInlineHandoffField<QuickEditWindow>(window, "activeQuickEdit");
            ScreenEntryChildren<Button>(quick).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "贴图")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await capturing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            var pins = GetInlineHandoffField<SnapFusion.Pin.Windows.PinManager>(window, "pins");
            var pin = Assert.Single(pins.Windows); Assert.True(pin.IsVisible);
            Assert.Equal(ExitCaptureFrame().Width, pin.GetImage().PixelWidth);
            window.Show(); await System.Windows.Threading.Dispatcher.Yield();
            Assert.True(window.IsVisible); Assert.True(pin.IsVisible);
        }
        finally { GetInlineHandoffField<QuickEditWindow?>(window, "activeQuickEdit")?.CancelSession(); await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task RecordingHasItsOwnPageAndPreservesTheEditingDocument() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture()); var editor = window.Editor;
            Assert.DoesNotContain(ScreenEntryChildren<Button>(window.ActivePageContent), b => b.Content is string s && s.StartsWith("录制"));
            window.NavigateTo(WorkbenchPage.Recording); await System.Windows.Threading.Dispatcher.Yield();
            foreach (string command in new[] { "录制区域…", "录制窗口…", "录制恢复…" })
                Assert.True(ScreenEntryChildren<Button>(window.ActivePageContent).Single(b => Equals(b.Content, command)).IsVisible);
            window.NavigateTo(WorkbenchPage.Home);
            Assert.Same(editor, window.Editor);
        }
        finally { await window.CloseSessionAsync(); }
    });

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
            var drawer = ScreenEntryChildren<Expander>(window).Single(e => e.Header is string header && header.StartsWith("截图选项"));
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
