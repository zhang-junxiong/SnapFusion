using System.ComponentModel;
using System.Windows;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Services;

/// <summary>Freezes the windows participating in one reversible exit attempt.</summary>
internal sealed class ExitInteractionBarrier : IDisposable
{
    private readonly List<(Window Window, bool Enabled)> windows = [];
    private bool released;

    internal ExitInteractionBarrier(IEnumerable<Window> auxiliary, IEnumerable<PinWindow> pins)
    {
        foreach (var window in auxiliary.Concat<Window>(pins).Distinct())
        {
            windows.Add((window, window.IsEnabled));
            if (window.ContextMenu is { } menu) menu.IsOpen = false;
            window.SetCurrentValue(UIElement.IsEnabledProperty, false);
            if (window is PinWindow) window.Closing += BlockPinClose;
        }
    }

    private static void BlockPinClose(object? sender, CancelEventArgs args) => args.Cancel = true;
    public void Dispose() => Release(restore: true);
    internal void Complete() => Release(restore: false);
    private void Release(bool restore)
    {
        if (released) return;
        released = true;
        foreach (var (window, enabled) in windows)
        {
            if (window is PinWindow) window.Closing -= BlockPinClose;
            if (restore) window.SetCurrentValue(UIElement.IsEnabledProperty, enabled);
        }
        windows.Clear();
    }
}
