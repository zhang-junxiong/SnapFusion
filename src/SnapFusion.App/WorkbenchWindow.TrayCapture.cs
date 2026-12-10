using System.IO;
using System.Windows.Interop;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private TrayCaptureChoiceWindow? trayCaptureChoice;

    private bool CaptureShortcutUnavailable => settings.CaptureHotkeyEnabled &&
        hotkeys.Current != new Hotkey(settings.CaptureModifiers, settings.CaptureKey);

    internal async Task RunTrayCaptureAsync(bool chooseMode = false)
    {
        if (exiting || applyingSettings || regionLibraryOpen) return;
        if (trayCaptureChoice is { } existing) { existing.Activate(); return; }
        if (capturing) { if (!chooseMode) await CaptureAsync(selectRegion: true); return; }
        var mode = settings.TrayCapture;
        string? saveWarning = null;
        if (chooseMode || mode is null)
        {
            var dialog = new TrayCaptureChoiceWindow(settings, CaptureShortcutUnavailable,
                settingsStore.IsReadOnly || !persistenceEnabled, ApplyTrayShortcut);
            if (IsVisible) dialog.Owner = this;
            new WindowInteropHelper(dialog).EnsureHandle();
            using var transitions = CaptureWindowTransitions.Disable(dialog);
            trayCaptureChoice = dialog;
            using var closeOnExit = lifetime.Token.Register(() => Dispatcher.InvokeAsync(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            try { if (dialog.ShowDialog() != true) return; }
            finally { trayCaptureChoice = null; }
            if (exiting || applyingSettings) return;
            mode = dialog.Mode;
            if (dialog.RememberMode && settings.TrayCapture != mode)
            {
                var changed = settings with { TrayCapture = mode };
                try { SaveTraySettings(changed); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    diagnostics.Write(DiagnosticEventCode.ConfigurationFailed, error);
                    saveWarning = "托盘截图偏好未能写入配置，本次运行已记住选择。";
                }
                settings = changed;
            }
        }
        await CaptureAsync(selectRegion: true, copyOnRelease: mode == TrayCaptureMode.Copy);
        if (saveWarning is not null && !exiting) status.Text += " " + saveWarning;
    }

    private string? ApplyTrayShortcut(Hotkey shortcut)
    {
        if (exiting || applyingSettings) return "正在保存其他设置，请稍后重试。";
        var changed = settings with { CaptureModifiers = shortcut.Modifiers, CaptureKey = shortcut.VirtualKey };
        try { changed.Validate(); }
        catch (InvalidDataException error) { return error.Message; }
        var previous = hotkeys.Current;
        if (!hotkeys.TrySet(shortcut)) return "这个组合仍被占用。请点击“录制”换一个组合，或直接选择上方的截图方式。";
        try
        {
            if (changed != settings) SaveTraySettings(changed);
            settings = changed;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            diagnostics.Write(DiagnosticEventCode.ConfigurationFailed, error);
            return hotkeys.TrySet(previous) ? "快捷键未能保存，已恢复之前的组合。" : "快捷键未能保存，之前的组合也已被占用。请重新录制。";
        }
        finally { UpdateHotkeyWarning(); }
    }

    private void SaveTraySettings(AppSettings changed)
    {
        if (persistenceEnabled && !settingsStore.IsReadOnly) settingsStore.Save(changed);
    }
}
