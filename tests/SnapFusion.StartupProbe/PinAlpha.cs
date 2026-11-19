using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private sealed record PinRaster(int Width, int Height, byte[] Pixels)
    { public NativeRectangle MenuBounds { get; init; } }

    private static async Task<PinRaster> VerifyPinAlphaAsync(Process process, nint window, string output, Action<string, bool> check)
    {
        nint previous = PinWindows(process).Single();
        SendMessage(previous, 0x0010, 0, 0); // WM_CLOSE only to this probe's generated opaque pin.
        await Until(() => PinWindows(process).Length == 0 && !IsWindow(previous), "OPAQUE_PIN_CLOSED");
        check("normal-opacity-fixture-closed-before-alpha", true);
        byte[] source = AlphaFixturePixels();
        void AlphaCheck(string name, bool passed) => check("alpha-" + name, passed);
        await ImportAndPinFixtureAsync(process, window, output, AlphaCheck, source);
        nint pin = PinWindows(process).Single();
        var menuBounds = ReadRectangle(pin);
        await VerifyPinOpacityAsync(process, output, AlphaCheck, source);
        await InvokePinMenuAsync(process, pin, menuBounds, "顺时针旋转 90°");
        await Until(() => { var actual = ReadRectangle(pin); return actual.Right - actual.Left == FixtureHeight && actual.Bottom - actual.Top == FixtureWidth; }, "ALPHA_PIN_ROTATED");
        AlphaCheck("native-quarter-turn-swaps-physical-dimensions", true);
        await InvokePinMenuAsync(process, pin, menuBounds, "水平镜像");
        byte[] expected = new byte[source.Length];
        // Clockwise rotation followed by a visible horizontal mirror maps (x,y) to (y,x).
        for (int y = 0; y < FixtureHeight; y++)
            for (int x = 0; x < FixtureWidth; x++)
                Array.Copy(source, (y * FixtureWidth + x) * 4, expected, (x * FixtureHeight + y) * 4, 4);
        var transformed = new PinRaster(FixtureHeight, FixtureWidth, expected) { MenuBounds = menuBounds };
        await SavePinRasterAsync(process, pin, menuBounds, output, "transformed-alpha", transformed, check);
        AlphaCheck("transforms-keep-original-window", PinWindows(process).SequenceEqual(new[] { pin }));
        return transformed;
    }

    private static async Task VerifyRestoredAlphaAsync(Process process, nint pin, string output,
        string phase, PinRaster expected, Action<string, bool> check)
    {
        var originalBounds = ReadRectangle(pin);
        var monitor = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(pin, 2), ref monitor)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        int x = Math.Max(monitor.Work.Left, monitor.Work.Right - expected.Width - 20);
        int y = Math.Max(monitor.Work.Top, monitor.Work.Bottom - expected.Height - 20);
        var corner = new NativeRectangle { Left = x, Top = y, Right = x + expected.Width, Bottom = y + expected.Height };
        var points = new[] { new HitPoint(16, 16), new HitPoint(expected.Width / 2, expected.Height / 2), new HitPoint(expected.Width / 2, expected.Height - 16) };
        await using (var background = await LayerFixture.CreateAsync(corner))
        {
            await background.RaiseWithoutActivationAsync();
            check(phase + "-owned-background-is-foreground", await background.ActivateForLayerTestAsync(process.Id));
            await Until(() => points.All(point => ReadOwnedPixel(background.Handle, new HitPoint(x + point.X, y + point.Y)) == 0x008B0000), "RESTORED_ALPHA_BACKGROUND");
            await MovePinAsync(pin, corner);
            await Until(() =>
            {
                bool matches = true;
                var samples = points.Select(point =>
                {
                    int index = (point.Y * expected.Width + point.X) * 4;
                    byte alpha = expected.Pixels[index + 3];
                    double opacity = .5 * alpha / 255d; // Last user menu setting, independent of the saved manifest.
                    int[] rgb = [(int)Math.Round(expected.Pixels[index + 2] * opacity), (int)Math.Round(expected.Pixels[index + 1] * opacity),
                        (int)Math.Round(expected.Pixels[index] * opacity + 139 * (1 - opacity))];
                    uint? value = ReadOwnedPixel(alpha == 0 ? background.Handle : pin, new HitPoint(x + point.X, y + point.Y));
                    int[]? actual = value is uint color ? [(int)(color & 255), (int)((color >> 8) & 255), (int)((color >> 16) & 255)] : null;
                    bool valid = actual is not null && rgb.Zip(actual).All(pair => Math.Abs(pair.First - pair.Second) <= 3);
                    matches &= valid;
                    return new { x = point.X, y = point.Y, alpha, expected = rgb, actual, valid };
                }).ToArray();
                File.WriteAllText(Path.Combine(output, phase + "-rendered.json"), JsonSerializer.Serialize(samples));
                return matches;
            }, "RESTORED_ALPHA_COMPOSITED");
            check(phase + "-actual-content-and-half-opacity-restored", true);
            check(phase + "-restored-pin-keeps-other-window-foreground", GetForegroundWindow() == background.Handle);
            await MovePinAsync(pin, originalBounds);
        }
        await SavePinRasterAsync(process, pin, expected.MenuBounds, output, phase, expected, check);
    }

    private static async Task SavePinRasterAsync(Process process, nint pin, NativeRectangle menuBounds,
        string output, string phase, PinRaster expected, Action<string, bool> check)
    {
        var originalBounds = ReadRectangle(pin);
        string path = Path.Combine(output, phase + ".png");
        await InvokePinMenuAsync(process, pin, menuBounds, "保存图片…");
        nint dialog = await SetSaveDialogPathAsync(process, path);
        ClickDialogControl(process, dialog, 1);
        await Until(() => !IsWindow(dialog) && File.Exists(path), "PIN_RASTER_SAVE_" + phase);
        VerifyExport(path, false, phase, check, output, expected.Pixels, expected.Width, expected.Height);
        await MovePinAsync(pin, originalBounds);
    }

    private static byte[] AlphaFixturePixels()
    {
        byte[] pixels = new byte[FixtureWidth * FixtureHeight * 4];
        byte[] alpha = [255, 192, 128, 64, 0];
        for (int y = 0; y < FixtureHeight; y++)
            for (int x = 0; x < FixtureWidth; x++)
            {
                int band = Math.Min(x / 48, 4), index = (y * FixtureWidth + x) * 4;
                // Arbitrary channels expose premultiplication loss, including hidden RGB at alpha zero.
                pixels[index] = (byte)(3 * x + y);
                pixels[index + 1] = (byte)(5 * y + x / 3);
                pixels[index + 2] = (byte)(x + 7 * y);
                pixels[index + 3] = alpha[band];
            }
        return pixels;
    }
}
