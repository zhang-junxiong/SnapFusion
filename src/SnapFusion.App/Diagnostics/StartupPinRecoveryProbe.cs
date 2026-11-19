using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("RECOVERY_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>(); string? failure = null;
        var image = SecondaryWindowProbe.Pattern(); byte[] expected = ImageTransfer.EncodePng(image);
        try
        {
            foreach (string scenario in new[] { "exit", "exit-with-new", "normal-removal" })
            {
                string data = Path.Combine(directory, scenario), root = Path.Combine(data, "pins");
                new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
                {
                    CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
                    PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = false
                });
                var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(data, "probe-logs")));
                Guid oldId;
                using (var initial = new PinManager())
                {
                    var pin = initial.Create(image); oldId = pin.Id; pin.Topmost = false; pin.SetGroup("previous"); pin.SetLocked(true); pin.SetOpacity(.4); pin.Hide();
                    await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
                }
                var window = new WorkbenchWindow(false, data) { ShowActivated = false };
                SemaphoreSlim? gate = null; bool held = false;
                try
                {
                    if (scenario != "normal-removal")
                    {
                        // Observe only our own source-defined storage gate to make the startup race deterministic.
                        var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                        gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
                        await gate.WaitAsync(); held = true;
                    }
                    window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (scenario == "normal-removal")
                    {
                        await window.PersistenceReady; checks["normal-restores-previous"] = window.Pins.Count == 1;
                        window.Pins.CloseAll(); await window.CloseSessionAsync();
                        await saved.ConfigureAsync(true, false); checks["normal-removal-stays-removed"] = (await saved.LoadAsync()).Count == 0;
                    }
                    else
                    {
                        checks[scenario + "-startup-pending"] = !window.PersistenceReady.IsCompleted;
                        if (scenario == "exit-with-new") { var pin = window.Pins.Create(image); pin.Topmost = false; pin.Rotate90(); pin.SetGroup("new"); }
                        Task exit = window.CloseSessionAsync(); checks[scenario + "-exit-waits-for-storage"] = !exit.IsCompleted;
                        gate!.Release(); held = false; await exit;
                        await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
                        checks[scenario + "-snapshot-count"] = loaded.Count == (scenario == "exit" ? 1 : 2) && (scenario == "exit" || loaded.Any(p => p.State.GroupName == "new" && p.Image.PixelWidth == 180 && p.Image.PixelHeight == 320));
                        var previous = loaded.SingleOrDefault(p => p.State.Id == oldId);
                        checks[scenario + "-old-pixels-and-state"] = previous is not null && previous.State.GroupName == "previous" && previous.State.Locked && !previous.State.Visible && !previous.State.Topmost && previous.State.Opacity == .4 && ImageTransfer.EncodePng(previous.Image).SequenceEqual(expected);
                        checks[scenario + "-closed-cleanly"] = !window.IsVisible && window.Pins.Count == 0 && !File.Exists(Path.Combine(data, "session.running"));
                    }
                }
                finally
                {
                    if (held) gate!.Release();
                    await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
                }
            }
            await CheckFailedExitAsync(directory, checks);
            await CheckStartupFailureAsync(directory, checks);
            await CheckDiscardExitAsync(directory, checks);
            await CheckExitCleanupAsync(directory, checks);
            await CheckExitInteractionsAsync(directory, checks);
            await CheckCaptureExitAsync(directory, checks);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name; }
        bool passed = failure is null && checks.Count == 92 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, checks, scope = "Owned windows, generated images and isolated configuration/snapshots; held local storage gate. No user clipboard, global input, user data or external process manipulation." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }

    private static async Task CheckFailedExitAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (bool startup in new[] { false, true })
        {
            string scenario = startup ? "failed-startup-exit" : "failed-normal-exit";
            string data = Path.Combine(directory, scenario), root = Path.Combine(data, "pins");
            var bitmap = SecondaryWindowProbe.Pattern();
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            {
                CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
                PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = false
            });
            var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(data, "probe-logs")));
            using (var initial = new PinManager())
            {
                var pin = initial.Create(bitmap); pin.Topmost = false; pin.SetGroup("previous"); pin.Hide();
                await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
            }
            string manifest = Path.Combine(root, "session.json"); byte[] original = File.ReadAllBytes(manifest);
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            SemaphoreSlim? gate = null; bool held = false;
            try
            {
                if (startup)
                {
                    var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                    gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
                    await gate.WaitAsync(); held = true;
                }
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!startup) await window.PersistenceReady;
                window.SetImage(bitmap);
                var added = window.Pins.Create(bitmap); added.Topmost = false; added.Rotate90(); added.SetGroup("new");
                using (var locked = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Task exit = window.CloseSessionAsync();
                    if (held) { gate!.Release(); held = false; }
                    await exit;
                    checks[scenario + "-session-retained"] = window.IsVisible && window.IsEnabled && window.Pins.Count == 2 && File.Exists(Path.Combine(data, "session.running"));
                    checks[scenario + "-old-manifest-retained"] = File.ReadAllBytes(manifest).SequenceEqual(original);
                    checks[scenario + "-pixels-retained"] = ImageTransfer.EncodePng(window.Editor!.Export()).SequenceEqual(ImageTransfer.EncodePng(bitmap)) && window.Pins.Windows.Contains(added);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    SecondaryWindowProbe.Snapshot(window, Path.Combine(data, "cancelled-exit.png"));
                    await window.CloseSessionAsync();
                    checks[scenario + "-repeat-safe"] = window.IsEnabled && window.Pins.Count == 2;
                    string export = Path.Combine(data, "export-after-failure.png");
                    await window.SaveCurrentAsync(image => { ImageTransfer.Save(image, export); return true; });
                    checks[scenario + "-export-still-works"] = File.Exists(export) && File.ReadAllBytes(export).SequenceEqual(ImageTransfer.EncodePng(bitmap));
                }
                await window.CloseSessionAsync(); await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
                checks[scenario + "-retry-saves-both"] = !window.IsVisible && window.Pins.Count == 0 && loaded.Count == 2 && loaded.Any(item => item.State.GroupName == "previous" && !item.State.Visible) && loaded.Any(item => item.State.GroupName == "new" && item.Image.PixelWidth == 180 && item.Image.PixelHeight == 320) && !File.Exists(Path.Combine(data, "session.running"));
            }
            finally
            {
                if (held) gate!.Release();
                await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
            }
        }
    }
}
