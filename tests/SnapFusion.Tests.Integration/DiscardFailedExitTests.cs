using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task FailedExitCanBeCancelledOrExplicitlyDiscarded(bool startupFailure, bool discard) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var pin = initial.Create(Fixture()); pin.Topmost = false; pin.SetGroup("previous");
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        string manifest = Path.Combine(directory, "pins", "session.json"), marker = Path.Combine(directory, "session.running");
        byte[] original = File.ReadAllBytes(manifest);
        FileStream? locked = startupFailure ? new(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.Read) : null;
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (startupFailure) await Assert.ThrowsAsync<IOException>(() => window.PersistenceReady);
            else { await window.PersistenceReady; locked = new(manifest, FileMode.Open, FileAccess.Read, FileShare.Read); }
            var added = window.Pins.Create(Fixture()); added.Topmost = false; added.SetGroup("new"); window.SetImage(Fixture());
            window.NavigateTo(discard ? WorkbenchPage.Settings : WorkbenchPage.Tools);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await window.CloseSessionAsync(); Assert.True(window.IsVisible);
            Assert.Equal(discard ? WorkbenchPage.Settings : WorkbenchPage.Tools, window.CurrentPage);
            Assert.Contains(Descendants<Button>(window), button => Equals(button.Content, "放弃本次保存并退出…") && button.IsVisible);
            int count = window.Pins.Count;
            await window.DiscardFailedExitAsync(() => { window.Close(); Assert.True(window.IsVisible); return false; });
            Assert.True(window.IsVisible); Assert.True(window.IsEnabled); Assert.Equal(count, window.Pins.Count);
            Assert.Equal(original, File.ReadAllBytes(manifest));
            if (discard)
            {
                // The explicit confirmation covers edits made after the failed normal exit.
                window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 12, 12) });
                await window.DiscardFailedExitAsync(() => true);
                Assert.Equal(original, File.ReadAllBytes(manifest)); Assert.True(File.Exists(marker));
            }
            else
            {
                locked!.Dispose(); locked = null; await window.CloseSessionAsync();
                await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
                Assert.Equal(2, loaded.Count); Assert.Contains(loaded, pin => pin.State.GroupName == "new");
                Assert.False(File.Exists(marker));
            }
            Assert.False(window.IsVisible); Assert.Empty(window.Pins.Windows);
        }
        finally { locked?.Dispose(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false); }
    });

    [Fact]
    public Task DiscardRequiresAnActualFailedExit() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); bool asked = false;
            await window.DiscardFailedExitAsync(() => { asked = true; return true; });
            Assert.False(asked); Assert.True(window.IsVisible);
            Assert.DoesNotContain(Descendants<Button>(window), button => Equals(button.Content, "放弃本次保存并退出…") && button.IsVisible);
        }
        finally { await window.CloseSessionAsync(); }
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("escape")]
    [InlineData("discard")]
    public Task DiscardDialogDefaultsToKeepingTheSession(string choice) => OnSta(() =>
    {
        var dialog = new DiscardSessionDialog { ShowActivated = false };
        Exception? failure = null;
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                Assert.True(dialog.KeepButton.IsDefault); Assert.True(dialog.KeepButton.IsCancel);
                Assert.False(dialog.DiscardButton.IsDefault); Assert.False(dialog.DiscardButton.IsCancel);
                Assert.Contains(Descendants<TextBlock>(dialog), text => text.Text.Contains("尚未另存") && text.Text.Contains("上次成功保存"));
                if (choice == "close") dialog.Close();
                else if (choice == "escape")
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    dialog.RaiseEvent(args); Assert.True(args.Handled);
                }
                else (choice == "discard" ? dialog.DiscardButton : dialog.KeepButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error) { failure = error; dialog.Close(); }
        }));
        bool? result = dialog.ShowDialog();
        if (failure is not null) throw failure;
        Assert.Equal(choice == "discard", result == true); Assert.False(dialog.IsVisible);
        return Task.CompletedTask;
    });
}
