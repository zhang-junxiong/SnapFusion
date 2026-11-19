using System.IO;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private DataExtensionsWindow? extensionsWindow;
    private Task extensionsCleanup = Task.CompletedTask;

    internal void OpenDataExtensions()
    {
        if (exiting || capturing) return;
        if (extensionsWindow is { } current) { current.Show(); current.Activate(); return; }
        var opened = new DataExtensionsWindow(Path.Combine(dataDirectory, "extensions", "catalog.json"),
            ApplyOutputStylePreset, () => !exiting && !capturing && !IsOutputPending && editor is not null) { Owner = this };
        extensionsWindow = opened;
        opened.Closed += (_, _) =>
        {
            extensionsCleanup = Task.WhenAll(extensionsCleanup, opened.CleanupTask);
            if (ReferenceEquals(extensionsWindow, opened)) extensionsWindow = null;
        };
        opened.Show();
    }

    internal bool ApplyOutputStylePreset(OutputStylePreset preset)
    {
        if (exiting || capturing || IsOutputPending || editor is null) return false;
        bool applied = editor.SetBackground(preset.Padding, preset.BackgroundColor, preset.BorderWidth, preset.BorderColor);
        if (applied) status.Text = "已应用本地扩展预设，可在编辑器撤销。";
        return applied;
    }
}
