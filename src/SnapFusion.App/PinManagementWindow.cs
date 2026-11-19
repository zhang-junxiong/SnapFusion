using System.Windows;
using SnapFusion.App.Services;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App;

internal sealed class PinManagementWindow : Window
{
    internal PinManagementView View { get; }
    internal WindowWorkArea WorkAreaSizing { get; }
    internal Func<string, bool>? ConfirmOperation { get => View.ConfirmOperation; set => View.ConfirmOperation = value; }
    internal PinManagementWindow(PinManager pins, PinLayoutStore store)
    {
        Title = "SnapFusion · 贴图管理"; Width = 960; Height = 650; MinWidth = 800; MinHeight = 530;
        SetResourceReference(BackgroundProperty, "BackgroundBrush"); SetResourceReference(ForegroundProperty, "ForegroundBrush");
        Content = View = new PinManagementView(pins, store);
        WorkAreaSizing = new WindowWorkArea(this, _ => { });
        Closed += (_, _) => View.Close();
    }
    internal void Refresh() => View.Refresh();
}