using System.Windows;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed class SettingsWindow : Window
{
    internal SettingsView View { get; }
    internal WindowWorkArea WorkAreaSizing { get; }
    public SettingsWindow(AppSettings current, Func<AppSettings, Task<string?>> apply, int initialTab = 0)
    {
        Title = "设置 · SnapFusion"; Width = 860; Height = 700; MinWidth = 620; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = View = new SettingsView(current, apply, initialTab);
        View.CloseRequested += saved => { if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) DialogResult = saved; else Close(); };
        Closing += (_, args) => { if (View.IsSaving) args.Cancel = true; };
        WorkAreaSizing = new WindowWorkArea(this, _ => { });
    }
}