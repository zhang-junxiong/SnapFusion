using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private Task PinClipboardContentAsync()
    {
        if (exiting) return Task.CompletedTask;
        var bitmap = ClipboardPinContent.Read();
        pins.Create(bitmap);
        RecordOutput(bitmap, Guid.NewGuid(), "clipboard");
        status.Text = "已从剪贴板创建贴图。";
        return Task.CompletedTask;
    }

    private static async Task<IReadOnlyList<PinTextLine>> SelectPinTextAsync(BitmapSource image, CancellationToken token)
    {
        var lines = await LocalRecognitionService.RecognizeTextAsync(image, token).ConfigureAwait(false);
        return lines.Where(line => line.Bounds.HasValue)
            .Select(line => new PinTextLine(line.Text, line.Bounds!.Value)).ToArray();
    }
}
