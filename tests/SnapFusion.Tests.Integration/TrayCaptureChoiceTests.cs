using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(TrayCaptureMode.Copy)]
    [InlineData(TrayCaptureMode.Annotate)]
    public Task TrayCaptureRemembersTheChosenPathAndLetsTheUserChangeIt(TrayCaptureMode first) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        var window = CreateTrayTestWindow();
        var second = first == TrayCaptureMode.Copy ? TrayCaptureMode.Annotate : TrayCaptureMode.Copy;
        try
        {
            await ShowReadyAsync(window);
            await UseTrayCapture(window, false, dialog => dialog.Close(), null);
            Assert.Null(store.Load().Settings.TrayCapture);
            await UseTrayCapture(window, false, dialog => ChooseTrayMode(dialog, first), first);
            Assert.Equal(first, store.Load().Settings.TrayCapture);
            await UseTrayCapture(window, false, null, first);
            await UseTrayCapture(window, true, dialog => ChooseTrayMode(dialog, second), second);
            Assert.Equal(second, store.Load().Settings.TrayCapture);
        }
        finally { await window.CloseSessionAsync(); }

        var reopened = CreateTrayTestWindow();
        try
        {
            await ShowReadyAsync(reopened);
            await UseTrayCapture(reopened, false, null, second);
        }
        finally { await reopened.CloseSessionAsync(); }
    });

    [Fact]
    public Task TrayCaptureConflictCanBeRetriedAndTestedWithoutLeavingTheChooser() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        await using var external = await HotkeyConflictFixture.StartAsync();
        var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        var original = store.Load().Settings with { CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = external.Key };
        store.Save(original);
        using var probe = new HotkeyService();
        var replacement = Enumerable.Range(0x7C, 12).Select(key => (uint)key)
            .FirstOrDefault(key => probe.TrySet(new Hotkey(7, key)));
        if (replacement == 0) Assert.Skip("A second free shortcut is required for remapping.");
        Assert.True(probe.TrySet(null));
        var window = CreateTrayTestWindow();
        try
        {
            await ShowReadyAsync(window);
            await UseTrayCapture(window, false, dialog =>
            {
                Assert.True(Descendants<Expander>(dialog).Single().IsExpanded);
                var test = TrayButton(dialog, "应用快捷键并试截");
                Click(test);
                Assert.True(dialog.IsVisible);
                Assert.Contains(Descendants<TextBlock>(dialog), value => value.Text.Contains("这个组合仍被占用"));
                Assert.Equal(original, store.Load().Settings);

                var record = TrayButton(dialog, "录制");
                Click(record);
                foreach (var key in new[] { Key.LeftCtrl, Key.LeftShift, Key.LeftAlt, KeyInterop.KeyFromVirtualKey((int)replacement) })
                    record.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!,
                        Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Click(test);
            }, TrayCaptureMode.Annotate);
            AssertRegistrationIsOwned(replacement);
            Assert.Equal(original with { CaptureKey = replacement }, store.Load().Settings);
            Assert.False(ExitField<Border>(window, "hotkeyBanner").IsVisible);
        }
        finally { await window.CloseSessionAsync(); }
    });

    private static async Task UseTrayCapture(WorkbenchWindow window, bool chooseMode,
        Action<TrayCaptureChoiceWindow>? choose, TrayCaptureMode? expected)
    {
        var interact = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = ExitField<TrayCaptureChoiceWindow?>(window, "trayCaptureChoice");
            try
            {
                Assert.Equal(choose is not null, dialog is not null);
                if (dialog is not null) { dialog.UpdateLayout(); choose!(dialog); }
            }
            finally { if (dialog?.IsVisible == true) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        var capture = window.RunTrayCaptureAsync(chooseMode);
        await interact.Task;
        if (expected is not null)
        {
            await WaitForExitUiAsync(() => capture.IsCompleted || ExitField<CaptureOverlayWindow?>(window, "overlay")?.IsVisible == true);
            if (capture.IsCompleted)
            {
                await capture;
                Assert.Fail($"Capture ended before the selector appeared. {window.LastCaptureFailure} {ExitField<TextBlock>(window, "status").Text}");
            }
            var overlay = ExitField<CaptureOverlayWindow>(window, "overlay");
            try
            {
                string name = AutomationProperties.GetName(ExitField<Button>(overlay, "confirmButton"));
                Assert.Equal(expected == TrayCaptureMode.Copy ? "复制当前选区" : "进入快捷标注", name);
            }
            finally { overlay.Close(); }
        }
        await capture.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    private static Button TrayButton(Window dialog, string text) =>
        Descendants<Button>(dialog).Single(button => Equals(button.Content, text));

    private static void ChooseTrayMode(Window dialog, TrayCaptureMode mode) =>
        Click(TrayButton(dialog, mode == TrayCaptureMode.Copy ? "框选后复制" : "框选后标注"));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private WorkbenchWindow CreateTrayTestWindow() => new(false, directory, new TrayTestProvider(), () => new(30, 30));

    private sealed class TrayTestProvider : ICaptureProvider
    {
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CaptureFrame(request.Bounds.Origin, 120, 90, 480, new byte[43200]));
    }
}
