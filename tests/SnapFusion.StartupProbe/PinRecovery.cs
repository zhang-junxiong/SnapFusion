using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private const int FixtureWidth = 256, FixtureHeight = 160;
    private sealed record PinEvidence(int X, int Y, int Width, int Height, double Zoom, double Opacity, string PixelSha256);

    private static byte[] FixturePixels()
    {
        byte[] pixels = new byte[FixtureWidth * FixtureHeight * 4];
        for (int y = 0; y < FixtureHeight; y++)
            for (int x = 0; x < FixtureWidth; x++)
            {
                int index = (y * FixtureWidth + x) * 4;
                pixels[index] = (byte)(3 * x + y); pixels[index + 1] = (byte)(5 * y + x / 3);
                pixels[index + 2] = (byte)(x + 7 * y); pixels[index + 3] = 255;
            }
        return pixels;
    }

    private static async Task ImportAndPinFixtureAsync(Process process, nint window, string output, Action<string, bool> check, byte[]? sourcePixels = null)
    {
        string path = Path.Combine(output, sourcePixels is null ? "generated-pin-source.png" : "generated-alpha-pin-source.png");
        var bitmap = BitmapSource.Create(FixtureWidth, FixtureHeight, 96, 96, PixelFormats.Bgra32, null, sourcePixels ?? FixturePixels(), FixtureWidth * 4);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) encoder.Save(file);
        var root = AutomationElement.FromHandle(window);
        if (root.Current.ProcessId != process.Id) throw new InvalidOperationException("IMPORT_UIA_PROCESS");
        InvokeButton(root, "打开图片…");
        nint dialog = 0;
        await Until(() => { dialog = OwnedWindows(process).FirstOrDefault(handle => WindowClass(handle) == "#32770"); return dialog != 0 && IsWindowVisible(dialog); }, "OPEN_FILE_DIALOG");
        var dialogRoot = AutomationElement.FromHandle(dialog);
        var fileName = dialogRoot.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"))) ?? throw new InvalidOperationException("FILE_NAME_EDIT");
        ((ValuePattern)fileName.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
        nint open = GetDlgItem(dialog, 1); // Public dialog IDOK control, rather than assuming its UIA control type.
        GetWindowThreadProcessId(open, out uint openPid);
        File.WriteAllText(Path.Combine(output, "file-dialog-confirm-control.json"), JsonSerializer.Serialize(new
        { found = open != 0, sameProcess = openPid == process.Id, nativeClass = open == 0 ? null : WindowClass(open) }));
        if (open == 0 || openPid != process.Id) throw new InvalidOperationException("NATIVE_OPEN_DIALOG_CONTROL");
        SendMessage(open, 0x00F5, 0, 0); // BM_CLICK follows the dialog's real validation/open path.
        await Until(() => !IsWindow(dialog), "OPEN_DIALOG_FINISHED");
        check("native-file-dialog-opened-generated-image", true);
        await Until(() => FindButton(root, "贴出当前图")?.Current.IsEnabled == true, "PIN_BUTTON_ENABLED");
        InvokeButton(root, "贴出当前图");
        await Until(() => PinWindows(process).Length == 1, "PIN_CREATED_FROM_EDITOR");
        check("normal-editor-created-one-real-pin", true);
    }

    private static PinEvidence ValidateSnapshot(string profile, string output, string phase, Action<string, bool> check, PinRaster? expectedImage = null)
    {
        expectedImage ??= new PinRaster(FixtureWidth, FixtureHeight, FixturePixels());
        string directory = Path.Combine(profile, "pins");
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "session.json")));
        var root = json.RootElement;
        var pin = root.GetProperty("Pins").EnumerateArray().Single();
        string path = Path.Combine(directory, "generation-" + root.GetProperty("Generation").GetGuid().ToString("N"), pin.GetProperty("Id").GetGuid().ToString("N") + ".png");
        byte[] png = File.ReadAllBytes(path);
        check(phase + "-snapshot-file-hash-valid", Convert.ToHexString(SHA256.HashData(png)) == pin.GetProperty("Sha256").GetString());
        using var stream = new MemoryStream(png);
        BitmapSource image = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (image.Format != PixelFormats.Bgra32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        check(phase + "-snapshot-retains-exact-generated-pixels", image.PixelWidth == expectedImage.Width && image.PixelHeight == expectedImage.Height && pixels.SequenceEqual(expectedImage.Pixels));
        var evidence = new PinEvidence(pin.GetProperty("X").GetInt32(), pin.GetProperty("Y").GetInt32(),
            pin.GetProperty("Width").GetInt32(), pin.GetProperty("Height").GetInt32(), pin.GetProperty("Zoom").GetDouble(),
            pin.GetProperty("Opacity").GetDouble(), Convert.ToHexString(SHA256.HashData(pixels)));
        File.WriteAllBytes(Path.Combine(output, "snapshot-" + phase + ".png"), png);
        File.WriteAllText(Path.Combine(output, "snapshot-" + phase + ".json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        return evidence;
    }

    private static bool SnapshotHasPosition(string profile, int x, int y)
    {
        string path = Path.Combine(profile, "pins", "session.json");
        if (!File.Exists(path)) return false;
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var pins = json.RootElement.GetProperty("Pins").EnumerateArray().ToArray();
        return pins.Length == 1 && pins[0].GetProperty("X").GetInt32() == x && pins[0].GetProperty("Y").GetInt32() == y;
    }

    private static async Task<nint> VerifyRestoredPinAsync(Process process, PinEvidence saved, string phase, Action<string, bool> check)
    {
        await Until(() => PinWindows(process).Length == 1, "RESTORED_PIN_" + phase);
        nint pin = PinWindows(process).Single();
        var rectangle = ReadRectangle(pin);
        check(phase + "-restored-pin-position-and-physical-size", rectangle.Left == saved.X && rectangle.Top == saved.Y &&
            rectangle.Right - rectangle.Left == Math.Round(saved.Width * saved.Zoom) && rectangle.Bottom - rectangle.Top == Math.Round(saved.Height * saved.Zoom));
        check(phase + "-restored-pin-is-not-pass-through", (GetWindowLongPtr(pin, -20).ToInt64() & 0x20) == 0);
        return pin;
    }

    private static async Task EnablePinPassThroughAsync(Process process, nint pin)
    {
        await InvokePinMenuAsync(process, pin, ReadRectangle(pin), "鼠标穿透（从托盘恢复）");
        await Until(() => (GetWindowLongPtr(pin, -20).ToInt64() & 0x20) != 0, "PIN_PASS_THROUGH_STYLE");
    }

    private static AutomationElement? FindButton(AutomationElement root, string name) => root.FindFirst(TreeScope.Descendants,
        new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.NameProperty, name)));
    private static void InvokeButton(AutomationElement root, string name) =>
        ((InvokePattern)(FindButton(root, name) ?? throw new InvalidOperationException("BUTTON:" + name)).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    private static nint[] PinWindows(Process process) => OwnedWindows(process).Where(handle => IsWindowVisible(handle) && WindowTitle(handle) == "SnapFusion · 贴图").ToArray();
    private static nint[] OwnedWindows(Process process)
    {
        var windows = new List<nint>();
        if (!EnumWindows((window, _) => { GetWindowThreadProcessId(window, out uint pid); if (pid == process.Id) windows.Add(window); return true; }, 0))
            throw new System.ComponentModel.Win32Exception();
        return windows.ToArray();
    }
    private static string WindowTitle(nint window) { var value = new StringBuilder(256); GetWindowText(window, value, value.Capacity); return value.ToString(); }
    private static string WindowClass(nint window) { var value = new StringBuilder(256); GetClassName(window, value, value.Capacity); return value.ToString(); }
    private static NativeRectangle ReadRectangle(nint window)
    { if (!GetWindowRect(window, out var value)) throw new System.ComponentModel.Win32Exception(); return value; }
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRectangle { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder value, int count);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder value, int count);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out NativeRectangle rectangle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
