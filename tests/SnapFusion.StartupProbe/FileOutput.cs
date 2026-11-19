using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private static async Task VerifyFileOutputAsync(Process process, nint window, string output, Action<string, bool> check)
    {
        var root = AutomationElement.FromHandle(window);
        string cancelled = Path.Combine(output, "cancelled-output.png");
        nint dialog = await OpenSaveDialogAsync(process, root, cancelled);
        ClickDialogControl(process, dialog, 2);
        await Until(() => !IsWindow(dialog) && FindButton(root, "保存…  Ctrl+S")?.Current.IsEnabled == true, "SAVE_CANCELLED");
        check("native-save-cancel-creates-no-file", !File.Exists(cancelled));
        check("native-save-cancel-preserves-editor-and-pin", FindButton(root, "贴出当前图")?.Current.IsEnabled == true && PinWindows(process).Length == 1);

        string png = Path.Combine(output, "saved-editor.png");
        dialog = await OpenSaveDialogAsync(process, root, png);
        ClickDialogControl(process, dialog, 1);
        await WaitSavedAsync(root, dialog, png);
        VerifyExport(png, false, "png", check, output);

        byte[] sentinel = "SnapFusion-owned-overwrite-fixture"u8.ToArray();
        File.WriteAllBytes(png, sentinel);
        dialog = await OpenSaveDialogAsync(process, root, png);
        ClickDialogControl(process, dialog, 1);
        await ConfirmOverwriteAsync(process, false);
        await Until(() => IsWindow(dialog) && AutomationElement.FromHandle(dialog).Current.IsEnabled, "OVERWRITE_DECLINED");
        check("native-overwrite-decline-preserves-existing-bytes", File.ReadAllBytes(png).SequenceEqual(sentinel));
        ClickDialogControl(process, dialog, 2);
        await Until(() => !IsWindow(dialog), "SAVE_CANCEL_AFTER_DECLINE");
        dialog = await OpenSaveDialogAsync(process, root, png);
        ClickDialogControl(process, dialog, 1);
        await ConfirmOverwriteAsync(process, true);
        await WaitSavedAsync(root, dialog, png);
        VerifyExport(png, false, "confirmed-overwrite", check, output);

        string jpeg = Path.Combine(output, "saved-editor.jpg");
        dialog = await OpenSaveDialogAsync(process, root, jpeg);
        ClickDialogControl(process, dialog, 1);
        await WaitSavedAsync(root, dialog, jpeg);
        VerifyExport(jpeg, true, "jpeg", check, output);
        check("native-save-leaves-existing-pin-alive", PinWindows(process).Length == 1);
        await VerifyLockedSaveAsync(process, root, output, check);
        await VerifyEditedOutputAsync(process, root, output, check);
        await VerifyLockedSaveAsync(process, root, output, check, edited: true);
    }

    private static async Task VerifyLockedSaveAsync(Process process, AutomationElement root, string output, Action<string, bool> check, bool edited = false)
    {
        string prefix = edited ? "native-edited-locked-save" : "native-locked-save";
        string path = Path.Combine(output, edited ? "locked-edited-output.png" : "locked-output.png");
        byte[] sentinel = "SnapFusion-owned-lock-fixture"u8.ToArray();
        File.WriteAllBytes(path, sentinel);
        // Allow read/write so the file picker can validate the target, but deny atomic replacement.
        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            nint dialog = await OpenSaveDialogAsync(process, root, path);
            ClickDialogControl(process, dialog, 1);
            await ConfirmOverwriteAsync(process, true);
            await Until(() => !IsWindow(dialog) && FindButton(root, "保存…  Ctrl+S")?.Current.IsEnabled == true, "LOCKED_SAVE_RETURNED");
            AutomationElement? feedback = null;
            await Until(() =>
            {
                feedback = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                    .Cast<AutomationElement>().FirstOrDefault(item => item.Current.Name.Contains("文件是否被占用") && item.Current.Name.Contains("当前图片已保留"));
                return feedback is not null;
            }, "LOCKED_SAVE_FEEDBACK");
            check(prefix + "-reports-safe-error", !feedback!.Current.Name.Contains(path));
            check(prefix + "-keeps-original-bytes", File.ReadAllBytes(path).SequenceEqual(sentinel));
            check(prefix + "-removes-temporary-output", !Directory.EnumerateFiles(output, Path.GetFileName(path) + ".*.tmp").Any());
            check(prefix + "-keeps-editor-and-pin", FindButton(root, "贴出当前图")?.Current.IsEnabled == true && PinWindows(process).Length == 1);
        }
        nint retry = await OpenSaveDialogAsync(process, root, path);
        ClickDialogControl(process, retry, 1);
        await ConfirmOverwriteAsync(process, true);
        await WaitSavedAsync(root, retry, path);
        if (edited) VerifyEditedPixels(path, output, "retry-edited-after-lock", true, check);
        else VerifyExport(path, false, "retry-after-lock", check, output);
    }

    private static async Task<nint> OpenSaveDialogAsync(Process process, AutomationElement root, string path)
    {
        await Until(() => FindButton(root, "保存…  Ctrl+S")?.Current.IsEnabled == true, "SAVE_BUTTON_ENABLED");
        InvokeButton(root, "保存…  Ctrl+S");
        return await SetSaveDialogPathAsync(process, path);
    }

    private static async Task<nint> SetSaveDialogPathAsync(Process process, string path)
    {
        nint dialog = 0;
        await Until(() => { dialog = OwnedWindows(process).FirstOrDefault(handle => IsWindowVisible(handle) && WindowClass(handle) == "#32770"); return dialog != 0; }, "SAVE_FILE_DIALOG");
        AutomationElement? input = null;
        var controls = AutomationElement.FromHandle(dialog).FindAll(TreeScope.Descendants, Condition.TrueCondition);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "save-dialog-controls.json"), JsonSerializer.Serialize(
            controls.Cast<AutomationElement>().Where(item => item.Current.ControlType is var type &&
                (type == ControlType.Edit || type == ControlType.ComboBox || type == ControlType.Button)).Select(item => new
                { type = item.Current.ControlType.ProgrammaticName, id = item.Current.AutomationId, nativeClass = item.Current.ClassName,
                    enabled = item.Current.IsEnabled, fileNameLabel = item.Current.Name.StartsWith("文件名") || item.Current.Name.StartsWith("File name") }), new JsonSerializerOptions { WriteIndented = true }));
        await Until(() =>
        {
            input = AutomationElement.FromHandle(dialog).FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "1001"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"))));
            return input is not null && input.Current.IsEnabled;
        }, "SAVE_FILE_NAME_READY");
        ((ValuePattern)input!.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
        return dialog;
    }

    private static void ClickDialogControl(Process process, nint dialog, int id)
    {
        nint control = GetDlgItem(dialog, id);
        GetWindowThreadProcessId(control, out uint pid);
        if (control == 0 || pid != process.Id) throw new InvalidOperationException("SAVE_DIALOG_CONTROL");
        // Posting allows the caller to handle an overwrite confirmation's nested modal loop.
        if (!PostMessage(control, 0x00F5, 0, 0)) throw new InvalidOperationException("SAVE_DIALOG_POST");
    }

    private static async Task ConfirmOverwriteAsync(Process process, bool accept)
    {
        AutomationElement? button = null;
        await Until(() =>
        {
            foreach (nint window in OwnedWindows(process).Where(IsWindowVisible))
            {
                var buttons = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                button = buttons.Cast<AutomationElement>().FirstOrDefault(item => item.Current.IsEnabled &&
                    (item.Current.Name.StartsWith(accept ? "是" : "否") || item.Current.Name.StartsWith(accept ? "Yes" : "No")));
                if (button is not null) return true;
            }
            return false;
        }, "OVERWRITE_CONFIRMATION_" + accept);
        ((InvokePattern)button!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    private static Task WaitSavedAsync(AutomationElement root, nint dialog, string path) => Until(() =>
        !IsWindow(dialog) && File.Exists(path) && FindButton(root, "保存…  Ctrl+S")?.Current.IsEnabled == true, "SAVE_COMPLETED");

    private static void VerifyExport(string path, bool lossy, string phase, Action<string, bool> check, string output, byte[]? expectedPixels = null, int expectedWidth = FixtureWidth, int expectedHeight = FixtureHeight)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        check("native-save-" + phase + "-has-correct-encoding", lossy ? decoder is JpegBitmapDecoder : decoder is PngBitmapDecoder);
        BitmapSource image = decoder.Frames[0];
        check("native-save-" + phase + "-has-correct-size", image.PixelWidth == expectedWidth && image.PixelHeight == expectedHeight);
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[expectedWidth * expectedHeight * 4];
        image.CopyPixels(pixels, expectedWidth * 4, 0);
        byte[] expected = expectedPixels ?? FixturePixels();
        double meanRgbError = Enumerable.Range(0, pixels.Length).Where(index => index % 4 != 3).Average(index => Math.Abs(pixels[index] - expected[index]));
        check("native-save-" + phase + "-retains-fixture-content", lossy ? meanRgbError < 15 : pixels.SequenceEqual(expected));
        File.WriteAllText(Path.Combine(output, "export-" + phase + ".json"), JsonSerializer.Serialize(new
        { image.PixelWidth, image.PixelHeight, lossy, meanRgbError, byteExact = pixels.SequenceEqual(expected) }));
    }
}
