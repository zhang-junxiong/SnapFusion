using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class UiProbe
{
    public static async Task<int> RunAsync(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var window = new WorkbenchWindow(exitOnClose: false);
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            FrameworkElement visual = window;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            ImageTransfer.Save(bitmap, Path.Combine(outputDirectory, "workbench.png"));
            var settings = new SettingsWindow(new AppSettings(), _ => Task.FromResult<string?>(null)) { Owner = window };
            try
            {
                settings.Show();
                await settings.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var settingsBitmap = new RenderTargetBitmap((int)Math.Ceiling(settings.ActualWidth), (int)Math.Ceiling(settings.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                settingsBitmap.Render(settings);
                ImageTransfer.Save(settingsBitmap, Path.Combine(outputDirectory, "settings.png"));
            }
            finally { settings.Close(); }
            await File.WriteAllTextAsync(Path.Combine(outputDirectory, "ui-probe.json"), JsonSerializer.Serialize(new
            {
                timestampUtc = DateTimeOffset.UtcNow, launched = window.IsVisible,
                width = visual.ActualWidth, height = visual.ActualHeight,
                evidence = "Rendered actual WPF workbench content only; no desktop pixels. Keyboard/mouse workflows require separate tests."
            }, new JsonSerializerOptions { WriteIndented = true }));
            return window.IsVisible && visual.ActualWidth > 0 && visual.ActualHeight > 0 ? 0 : 1;
        }
        finally { window.Close(); }
    }
}
