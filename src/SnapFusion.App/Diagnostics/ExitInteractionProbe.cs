using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    private static async Task CheckExitInteractionsAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (bool fail in new[] { false, true })
        {
            string scenario = fail ? "interactions-failure" : "interactions-success", data = Path.Combine(directory, scenario);
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = true });
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
            var decoded = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? importing = null, exit = null; bool held = false; FileStream? locked = null;
            var inactive = new Window { ShowActivated = false, IsEnabled = false };
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
                inactive.Owner = window; inactive.Show(); inactive.Hide();
                var image = SecondaryWindowProbe.Pattern(); window.SetImage(image); var original = window.Editor;
                var pin = window.Pins.Create(image); pin.Topmost = false;
                typeof(WorkbenchWindow).GetMethod("OpenPinManagement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                var management = (PinManagementView)typeof(WorkbenchWindow).GetField("pinManagementPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                await sessions.CheckpointAsync(window.Pins, true);
                if (fail) locked = new(Path.Combine(data, "pins", "session.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
                importing = window.OpenImageAsync(true, () => "owned-fixture.png", load: (_, _) => decoded.Task);
                await gate.WaitAsync(); held = true;
                exit = window.CloseSessionAsync();
                checks[scenario + "-snapshot-pending"] = !exit.IsCompleted;
                checks[scenario + "-interaction-paused"] = !management.IsEnabled && !pin.IsEnabled && !inactive.IsEnabled;
                pin.Close(); checks[scenario + "-pin-close-blocked"] = window.Pins.Count == 1;
                decoded.SetResult(image); await importing;
                checks[scenario + "-late-import-ignored"] = window.Pins.Count == 1 && ReferenceEquals(original, window.Editor);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                SecondaryWindowProbe.Snapshot(window, Path.Combine(data, "management-paused.png"));
                gate.Release(); held = false; await exit;
                checks[scenario + "-completion-state"] = fail
                    ? window.IsEnabled && management.IsEnabled && pin.IsEnabled && !inactive.IsEnabled && !inactive.IsVisible
                    : !window.IsVisible && !management.IsVisible && window.Pins.Count == 0;
            }
            finally
            {
                decoded.TrySetResult(SecondaryWindowProbe.Pattern()); if (held) gate.Release();
                if (importing is not null) await importing; if (exit is not null) await exit;
                locked?.Dispose(); inactive.Close(); await window.CloseSessionAsync();
            }
        }
    }
}
