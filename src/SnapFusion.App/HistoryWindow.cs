using System.Windows;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

// Standalone host used by isolated diagnostics; product navigation hosts the same view directly.
internal sealed class HistoryWindow : Window
{
    internal HistoryView View { get; }
    internal WindowWorkArea WorkAreaSizing { get; }
    internal Task CleanupTask => View.CleanupTask;
    public HistoryWindow(HistoryService service, Action<HistoryEntry, BitmapSource> open, Action<BitmapSource> pin,
        SafeDiagnosticsLog log, Action<HistoryEntry, BitmapSource, AnnotationDocument>? restore = null)
    {
        Title = "SnapFusion · 本地历史"; Width = 1120; Height = 800; MinWidth = 900; MinHeight = 640;
        Content = View = new HistoryView(service, open, pin, log, restore);
        WorkAreaSizing = new WindowWorkArea(this, error => log.Write(DiagnosticEventCode.WindowPlacementFailed, error));
        Closed += (_, _) => View.Close();
    }
    internal Task ExportSelectedAsync(Func<string?> chooseFile, Func<BitmapSource, string, CancellationToken, Task>? save = null)
        => View.ExportSelectedAsync(chooseFile, save);
}