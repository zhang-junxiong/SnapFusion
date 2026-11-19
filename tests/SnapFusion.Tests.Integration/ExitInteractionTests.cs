using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedExitRestoresAuxiliaryAndPinInteractionStates(bool cancelDiscard) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = ExitField<PinSessionService>(window, "pinSessions"); var gate = ExitField<SemaphoreSlim>(sessions, "storage");
        bool held = false; Task? exit = null; FileStream? locked = null;
        var inactive = new Window { ShowActivated = false, IsEnabled = false };
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            inactive.Owner = window; inactive.Show(); inactive.Hide();
            var pin = window.Pins.Create(Fixture()); pin.Topmost = false;
            typeof(WorkbenchWindow).GetMethod("OpenPinManagement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            var management = ExitField<PinManagementView>(window, "pinManagementPage");
            await sessions.CheckpointAsync(window.Pins, true);
            locked = new(Path.Combine(directory, "pins", "session.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            double zoom = pin.Zoom;
            pin.HandleWheel(120, new(pin.PhysicalBounds.X + 2, pin.PhysicalBounds.Y + 2), false);
            exit = window.CloseSessionAsync();
            Assert.False(management.IsEnabled); Assert.False(pin.IsEnabled);
            pin.Close(); Assert.Single(window.Pins.Windows);
            await Task.Delay(60); Assert.Equal(zoom, pin.Zoom);
            gate.Release(); held = false; await exit;
            Assert.True(management.IsEnabled); Assert.True(pin.IsEnabled);
            Assert.False(inactive.IsEnabled); Assert.False(inactive.IsVisible);
            if (cancelDiscard)
            {
                await window.DiscardFailedExitAsync(() =>
                {
                    Assert.False(management.IsEnabled); Assert.False(pin.IsEnabled);
                    pin.Close(); Assert.Single(window.Pins.Windows); return false;
                });
                Assert.True(management.IsEnabled); Assert.True(pin.IsEnabled); Assert.False(inactive.IsEnabled);
            }
            locked.Dispose(); locked = null;
            pin.Close(); Assert.Empty(window.Pins.Windows); // The temporary close guard was removed.
            await window.CloseSessionAsync(); Assert.False(management.IsVisible);
        }
        finally
        {
            if (held) gate.Release(); if (exit is not null) await exit;
            locked?.Dispose(); inactive.Close(); await window.CloseSessionAsync();
        }
    });

    [Theory]
    [InlineData("import-image")]
    [InlineData("import-pin")]
    [InlineData("history-open")]
    [InlineData("history-pin")]
    public Task LateResultsCannotMutateTheSessionDuringFinalSnapshot(string action) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        using var releaseHistory = new ManualResetEventSlim(); Task<bool>? reader = null; Task? operation = null; Task? exit = null;
        var decoded = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sessions = ExitField<PinSessionService>(window, "pinSessions");
        var gate = ExitField<SemaphoreSlim>(sessions, "storage"); bool held = false;
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            window.SetImage(Fixture()); var original = window.Editor; window.Pins.Create(Fixture()).Topmost = false;
            await sessions.CheckpointAsync(window.Pins, true);
            if (action.StartsWith("history", StringComparison.Ordinal))
            {
                Assert.True(window.History.TryEnqueue(Guid.NewGuid(), Fixture(), "capture", null)); await window.History.DrainAsync();
                typeof(WorkbenchWindow).GetMethod("OpenHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                var history = ExitField<HistoryView>(window, "historyPage");
                await WaitForExitUiAsync(() => Descendants<ListBox>(history).SingleOrDefault()?.Items.Count == 1 && !ExitField<bool>(history, "busy"));
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                reader = window.History.ReadAsync(_ => { entered.SetResult(); releaseHistory.Wait(TestContext.Current.CancellationToken); return true; });
                await entered.Task;
                Descendants<Button>(history).Single(b => Equals(b.Content, action == "history-open" ? "打开编辑" : "贴图")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else operation = window.OpenImageAsync(action == "import-pin", () => "owned-fixture.png", load: (_, _) => decoded.Task);
            await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            exit = window.CloseSessionAsync(); Assert.False(exit.IsCompleted);
            decoded.TrySetResult(Fixture()); releaseHistory.Set();
            if (operation is not null) await operation;
            if (reader is not null)
            {
                await reader; await window.History.ReadAsync(_ => true);
                await WaitForExitUiAsync(() => !ExitField<bool>(ExitField<HistoryView>(window, "historyPage"), "busy"));
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Same(original, window.Editor); Assert.Single(window.Pins.Windows);
        }
        finally
        {
            decoded.TrySetResult(Fixture()); releaseHistory.Set(); if (held) gate.Release();
            if (operation is not null) await operation; if (reader is not null) await reader;
            if (exit is not null) await exit; await window.CloseSessionAsync();
        }
    });

    private static T ExitField<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static async Task WaitForExitUiAsync(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(20, deadline.Token);
    }
}
