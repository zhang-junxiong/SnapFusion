using System.IO;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    private static async Task CheckStartupFailureAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (string action in new[] { "exit", "settings", "sensitive" })
        {
            string scenario = "startup-storage-" + action, data = Path.Combine(directory, scenario);
            var image = SecondaryWindowProbe.Pattern();
            var store = new AppSettingsStore(Path.Combine(data, "config.json"));
            store.Save(new AppSettings { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false,
                PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = false });
            var saved = new PinSessionService(Path.Combine(data, "pins"), new SafeDiagnosticsLog(Path.Combine(data, "probe-logs")));
            using (var initial = new PinManager())
            {
                var old = initial.Create(image); old.Topmost = false; old.SetGroup("previous");
                await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
            }
            string marker = Path.Combine(data, "session.running");
            FileStream? locked = new(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                try { await window.PersistenceReady; } catch (IOException) { }
                checks[scenario + "-initial-failure"] = window.PersistenceReady.IsFaulted;
                window.SetImage(image); var added = window.Pins.Create(image); added.Topmost = false; added.SetGroup("new");
                await window.CloseSessionAsync();
                checks[scenario + "-failed-exit-retains-session"] = window.IsVisible && window.IsEnabled && window.Pins.Count == 1;
                if (action != "sensitive") { locked.Dispose(); locked = null; }
                if (action == "exit")
                    checks[scenario + "-image-retained"] = ImageTransfer.EncodePng(window.Editor!.Export()).SequenceEqual(ImageTransfer.EncodePng(image));
                else
                {
                    string? error = await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = action == "sensitive" });
                    checks[scenario + "-settings-recover"] = error is null && window.Pins.Count == (action == "sensitive" ? 1 : 2) && store.Load().Settings.SensitiveMode == (action == "sensitive");
                }
                locked?.Dispose(); locked = null;
                await window.CloseSessionAsync();
                checks[scenario + "-retry-exits"] = !window.IsVisible && window.Pins.Count == 0;
                await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
                checks[scenario + "-snapshot-policy"] = action == "sensitive" ? loaded.Count == 0 : loaded.Count == 2 && loaded.Any(item => item.State.GroupName == "previous" && ImageTransfer.EncodePng(item.Image).SequenceEqual(ImageTransfer.EncodePng(image))) && loaded.Any(item => item.State.GroupName == "new");
                checks[scenario + "-marker-clean"] = !File.Exists(marker);
            }
            finally { locked?.Dispose(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false); }
        }
    }
}
