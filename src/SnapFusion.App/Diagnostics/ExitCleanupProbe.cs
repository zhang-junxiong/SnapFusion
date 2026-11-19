using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    private static async Task CheckExitCleanupAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (bool discard in new[] { false, true })
        {
            string scenario = discard ? "cleanup-discard" : "cleanup-normal", data = Path.Combine(directory, scenario);
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, HistoryEnabled = true });
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            using var release = new ManualResetEventSlim(); Task<bool>? reader = null; Task? exit = null; FileStream? locked = null;
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
                var image = SecondaryWindowProbe.Pattern(); var pin = window.Pins.Create(image); pin.Topmost = false;
                nint handle = new WindowInteropHelper(window).Handle, pinHandle = new WindowInteropHelper(pin).Handle;
                if (discard)
                {
                    await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
                    string manifest = Path.Combine(data, "pins", "session.json"); Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                    locked = new(manifest, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                    await window.CloseSessionAsync();
                }
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                reader = window.History.ReadAsync(_ => { entered.SetResult(); release.Wait(); return true; });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Guid id = Guid.NewGuid(); bool queued = window.History.TryEnqueue(id, image, "capture", null);
                exit = discard ? window.DiscardFailedExitAsync(() => true) : window.CloseSessionAsync();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                checks[scenario + "-waits-for-history"] = queued && !exit.IsCompleted;
                int heartbeat = 0; await window.Dispatcher.InvokeAsync(() => heartbeat++);
                checks[scenario + "-dispatcher-responsive"] = heartbeat == 1;
                window.Close(); window.Close();
                checks[scenario + "-repeat-close-retains-windows"] = window.IsVisible && IsCleanupWindow(handle) && IsCleanupWindow(pinHandle);
                SecondaryWindowProbe.Snapshot(window, Path.Combine(data, "waiting-for-cleanup.png"));
                release.Set(); await reader; await exit;
                checks[scenario + "-release-completes-exit"] = !IsCleanupWindow(handle) && !IsCleanupWindow(pinHandle) && File.Exists(Path.Combine(data, "session.running")) == discard;
                await using var verify = new HistoryService(Path.Combine(data, "history"), new SafeDiagnosticsLog(Path.Combine(data, "verify-log")), _ => { });
                checks[scenario + "-accepted-history-saved"] = await verify.ReadAsync(repository => repository.Get(id)) is not null;
            }
            finally
            {
                release.Set(); if (reader is not null) await reader; if (exit is not null) await exit;
                locked?.Dispose(); await window.CloseSessionAsync();
            }
        }
    }

    [DllImport("user32.dll", EntryPoint = "IsWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsCleanupWindow(nint window);
}
