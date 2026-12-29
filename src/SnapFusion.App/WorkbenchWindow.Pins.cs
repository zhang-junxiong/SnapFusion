using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private PinEditWindow? pinEditor;

    private void EditPin(PinWindow pin)
    {
        if (exiting || applyingSettings || capturing || !pins.Windows.Contains(pin)) return;
        if (pinEditor is not null) { pinEditor.Activate(); return; }
        try
        {
            var original = pin.GetImage();
            var window = new PinEditWindow(original, async (replacement, another) =>
            {
                if (exiting || applyingSettings) throw new InvalidOperationException("当前正在保存设置或退出，请稍后重试。");
                if (another) pins.Create(replacement);
                else pins.ReplaceImage(pin, original, replacement);
                status.Text = another ? "已另贴一张。" : "已更新原贴图。";
                try { await pinSessions.CheckpointAsync(pins, force: true, unrestoredPins); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    diagnostics.Write(DiagnosticEventCode.PinSnapshotFailed, error);
                    return "屏幕上的贴图已更新，但恢复快照写入失败。重启可能恢复编辑前的图片，请在退出前检查贴图恢复设置。";
                }
                return null;
            }) { Topmost = pin.Topmost };
            pinEditor = window;
            window.Closed += (_, _) => { if (ReferenceEquals(window, pinEditor)) pinEditor = null; };
            window.Show();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            pinEditor = null;
            status.Text = "贴图编辑器未能打开，原图已保留。";
        }
    }

    private Task PinClipboardContentAsync()
    {
        if (exiting) return Task.CompletedTask;
        var bitmap = ClipboardPinContent.Read(out var text);
        pins.Create(bitmap, originalText: text);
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
