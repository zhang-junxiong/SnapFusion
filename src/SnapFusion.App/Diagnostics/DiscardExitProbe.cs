using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    private static async Task CheckDiscardExitAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (bool startup in new[] { false, true })
        {
            string scenario = startup ? "discard-startup" : "discard-snapshot", data = Path.Combine(directory, scenario);
            var image = SecondaryWindowProbe.Pattern();
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = false });
            var saved = new PinSessionService(Path.Combine(data, "pins"), new SafeDiagnosticsLog(Path.Combine(data, "probe-logs")));
            using (var initial = new PinManager())
            {
                var pin = initial.Create(image); pin.Topmost = false;
                await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
            }
            string manifest = Path.Combine(data, "pins", "session.json"), marker = Path.Combine(data, "session.running");
            byte[] original = File.ReadAllBytes(manifest);
            FileStream? locked = startup ? new(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.Read) : null;
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (startup) { try { await window.PersistenceReady; } catch (IOException) { } }
                else { await window.PersistenceReady; locked = new(manifest, FileMode.Open, FileAccess.Read, FileShare.Read); }
                window.Pins.Create(image).Topmost = false; window.SetImage(image);
                await window.CloseSessionAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = SecondaryWindowProbe.Children<Button>(window).Single(b => Equals(b.Content, "放弃本次保存并退出…"));
                checks[scenario + "-failure-action"] = window.IsVisible && button.IsVisible && button.IsEnabled;
                SecondaryWindowProbe.Snapshot(window, Path.Combine(data, "failed-exit.png"));
                int count = window.Pins.Count;
                var cancel = ChooseDiscardDialogAsync(window, false, Path.Combine(data, "keep-dialog.png"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand;
                checks[scenario + "-dialog-default-safe"] = await cancel;
                checks[scenario + "-cancel-keeps-session"] = window.IsVisible && window.IsEnabled && window.Pins.Count == count;
                var discard = ChooseDiscardDialogAsync(window, true, Path.Combine(data, "discard-dialog-compact.png"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand;
                checks[scenario + "-compact-confirmation"] = await discard;
                checks[scenario + "-closed"] = !window.IsVisible && window.Pins.Count == 0;
                checks[scenario + "-old-snapshot-marker-retained"] = File.ReadAllBytes(manifest).SequenceEqual(original) && File.Exists(marker);
            }
            finally { locked?.Dispose(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false); }
        }
    }

    private static async Task<bool> ChooseDiscardDialogAsync(WorkbenchWindow owner, bool discard, string screenshot)
    {
        var deadline = Stopwatch.StartNew(); DiscardSessionDialog? dialog;
        while ((dialog = owner.OwnedWindows.OfType<DiscardSessionDialog>().FirstOrDefault()) is null)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Owned discard dialog did not open.");
            await Task.Delay(10);
        }
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (discard) dialog.WorkAreaSizing.Apply(new(0, 0, 360, 240), 1);
            dialog.UpdateLayout();
            var scroll = (ScrollViewer)dialog.Content; scroll.ScrollToEnd();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            bool safe = dialog.KeepButton.IsDefault && dialog.KeepButton.IsCancel && !dialog.DiscardButton.IsDefault;
            var button = discard ? dialog.DiscardButton : dialog.KeepButton;
            Rect bounds = button.TransformToAncestor(scroll).TransformBounds(new Rect(button.RenderSize));
            bool reachable = bounds.Top >= 0 && bounds.Bottom <= scroll.ActualHeight && bounds.Left >= 0 && bounds.Right <= scroll.ActualWidth;
            SecondaryWindowProbe.Snapshot(dialog, screenshot);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return safe && reachable;
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }
}
