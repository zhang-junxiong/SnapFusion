using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private static async Task VerifyEditedOutputAsync(Process process, AutomationElement root, string output, Action<string, bool> check)
    {
        var expander = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsExpandCollapsePatternAvailableProperty, true))
            .Cast<AutomationElement>().Single(item => item.Current.Name.StartsWith("辅助编辑："));
        ((ExpandCollapsePattern)expander.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        InvokeButton(root, "裁剪尺寸…");
        nint crop = 0;
        await Until(() => { crop = OwnedWindows(process).FirstOrDefault(handle => IsWindowVisible(handle) && WindowTitle(handle) == "裁剪尺寸（原图像素坐标）"); return crop != 0; }, "CROP_DIALOG");
        var cropRoot = AutomationElement.FromHandle(crop);
        foreach (var (name, value) in new[] { ("左 X", "20"), ("上 Y", "15"), ("宽", "120"), ("高", "80") })
        {
            var field = cropRoot.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.NameProperty, name))) ?? throw new InvalidOperationException("CROP_FIELD");
            ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        }
        InvokeButton(cropRoot, "应用");
        await Until(() => !IsWindow(crop), "CROP_APPLIED");
        InvokeButton(root, "顺时针旋转 90°");
        await SaveAndVerifyEditedAsync(process, root, output, "crop-rotate", true, check);
        await InvokeEnabledButtonAsync(root, "撤销  Ctrl+Z");
        await SaveAndVerifyEditedAsync(process, root, output, "undo-rotation", false, check);
        await InvokeEnabledButtonAsync(root, "撤销  Ctrl+Z");
        string original = Path.Combine(output, "edited-undo-crop.png");
        nint dialog = await OpenSaveDialogAsync(process, root, original);
        ClickDialogControl(process, dialog, 1);
        await WaitSavedAsync(root, dialog, original);
        VerifyExport(original, false, "undo-crop", check, output);
        await InvokeEnabledButtonAsync(root, "重做  Ctrl+Y");
        await InvokeEnabledButtonAsync(root, "重做  Ctrl+Y");
        await SaveAndVerifyEditedAsync(process, root, output, "redo-crop-rotate", true, check);
        var pin = ReadRectangle(PinWindows(process).Single());
        check("normal-editor-transforms-leave-existing-pin-unchanged", pin.Right - pin.Left == FixtureWidth && pin.Bottom - pin.Top == FixtureHeight);
    }

    private static async Task InvokeEnabledButtonAsync(AutomationElement root, string name)
    {
        await Until(() => FindButton(root, name)?.Current.IsEnabled == true, "EDITOR_COMMAND_ENABLED");
        InvokeButton(root, name);
    }

    private static async Task SaveAndVerifyEditedAsync(Process process, AutomationElement root, string output, string phase, bool rotate, Action<string, bool> check)
    {
        string path = Path.Combine(output, "edited-" + phase + ".png");
        nint dialog = await OpenSaveDialogAsync(process, root, path);
        ClickDialogControl(process, dialog, 1);
        await WaitSavedAsync(root, dialog, path);
        VerifyEditedPixels(path, output, phase, rotate, check);
    }

    private static void VerifyEditedPixels(string path, string output, string phase, bool rotate, Action<string, bool> check)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource image = decoder.Frames[0];
        int width = rotate ? 80 : 120, height = rotate ? 120 : 80;
        check("normal-edit-" + phase + "-png-and-size", decoder is PngBitmapDecoder && image.PixelWidth == width && image.PixelHeight == height);
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] actual = new byte[width * height * 4], expected = new byte[actual.Length], source = FixturePixels();
        image.CopyPixels(actual, width * 4, 0);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sourceX = 20 + (rotate ? y : x), sourceY = 15 + (rotate ? 79 - x : y);
                Array.Copy(source, (sourceY * FixtureWidth + sourceX) * 4, expected, (y * width + x) * 4, 4);
            }
        check("normal-edit-" + phase + "-exact-expected-pixels", actual.SequenceEqual(expected));
        File.WriteAllText(Path.Combine(output, "edited-" + phase + ".json"), JsonSerializer.Serialize(new
        { width, height, pixelSha256 = Convert.ToHexString(SHA256.HashData(actual)), byteExact = actual.SequenceEqual(expected) }));
    }
}
