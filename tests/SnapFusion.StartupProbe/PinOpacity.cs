using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.StartupProbe;

internal static partial class Program
{
    private static async Task VerifyPinOpacityAsync(Process process, string output, Action<string, bool> check, byte[]? alphaSource = null)
    {
        nint pin = PinWindows(process).Single();
        var menuBounds = ReadRectangle(pin);
        check("normal-pin-opacity-original-size", menuBounds.Right - menuBounds.Left == FixtureWidth && menuBounds.Bottom - menuBounds.Top == FixtureHeight);
        var monitor = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(pin, 2), ref monitor)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        int left = Math.Max(monitor.Work.Left, monitor.Work.Right - FixtureWidth - 20);
        int top = Math.Max(monitor.Work.Top, monitor.Work.Bottom - FixtureHeight - 20);
        var bounds = new NativeRectangle { Left = left, Top = top, Right = left + FixtureWidth, Bottom = top + FixtureHeight };
        var locations = alphaSource is null
            ? new[] { new HitPoint(64, 40), new HitPoint(128, 80), new HitPoint(192, 120) }
            : new[] { new HitPoint(24, 80), new HitPoint(72, 80), new HitPoint(120, 80), new HitPoint(168, 80), new HitPoint(216, 80) };
        string prefix = alphaSource is null ? "pin-opacity" : "pin-alpha-opacity";
        var observations = new List<object>();
        byte[] source = alphaSource ?? FixturePixels();
        await using var background = await LayerFixture.CreateAsync(bounds);
        await background.RaiseWithoutActivationAsync();
        bool foreground = await background.ActivateForLayerTestAsync(process.Id);
        File.WriteAllText(Path.Combine(output, prefix + "-foreground.json"), JsonSerializer.Serialize(background.ActivationEvidence));
        check("normal-pin-opacity-owned-background-is-foreground", foreground);
        await Until(() => locations.All(location =>
        {
            uint? pixel = ReadOwnedPixel(background.Handle, new HitPoint(left + location.X, top + location.Y));
            return pixel == 0x008B0000; // COLORREF for the fixture's DarkBlue (RGB 0,0,139).
        }), "OPACITY_BACKGROUND_RENDERED");
        check("normal-pin-opacity-background-pixels-verified", true);
        try
        {
            foreach (var (phase, opacity) in new[] { ("initial-opaque", 1d), ("quarter", .25), ("half", .5), ("three-quarters", .75), ("restored-opaque", 1d), ("save-half", .5) })
            {
                await InvokePinMenuAsync(process, pin, menuBounds, $"透明度 {opacity:P0}");
                await MovePinAsync(pin, bounds);
                object[] samples = [];
                await Until(() =>
                {
                    bool matches = true;
                    samples = locations.Select(location =>
                    {
                        int index = (location.Y * FixtureWidth + location.X) * 4;
                        int[] expected = [Blend(source[index + 2], 0), Blend(source[index + 1], 0), Blend(source[index], 139)];
                        byte alpha = source[index + 3];
                        uint? value = ReadOwnedPixel(alpha == 0 ? background.Handle : pin, new HitPoint(left + location.X, top + location.Y));
                        int[]? actual = value is uint color ? [(int)(color & 255), (int)((color >> 8) & 255), (int)((color >> 16) & 255)] : null;
                        bool valid = actual is not null && expected.Zip(actual).All(pair => Math.Abs(pair.First - pair.Second) <= 3);
                        matches &= valid;
                        return (object)new { x = location.X, y = location.Y, alpha, expected, actual, valid };
                        int Blend(byte front, byte back) => (int)Math.Round(front * opacity * source[index + 3] / 255d + back * (1 - opacity * source[index + 3] / 255d));
                    }).ToArray();
                    File.WriteAllText(Path.Combine(output, prefix + "-current-samples.json"), JsonSerializer.Serialize(new { phase, opacity, samples }));
                    return matches;
                }, "OPACITY_COMPOSITED_" + phase);
                observations.Add(new { phase, opacity, samples });
                check("normal-pin-opacity-" + phase + "-composited-pixels", true);
                await Until(() => GetForegroundWindow() == background.Handle, "OPACITY_FOCUS_RETURN");
                check("normal-pin-opacity-" + phase + "-keeps-foreground", true);
            }
            string path = Path.Combine(output, prefix + "-at-half.png");
            await InvokePinMenuAsync(process, pin, menuBounds, "保存图片…");
            nint dialog = await SetSaveDialogPathAsync(process, path);
            ClickDialogControl(process, dialog, 1);
            await Until(() => !IsWindow(dialog) && File.Exists(path), "PIN_OPACITY_SAVE_COMPLETED");
            VerifyExport(path, false, prefix + "-half", check, output, source);
            await MovePinAsync(pin, bounds);
            check("normal-pin-opacity-keeps-original-window", PinWindows(process).SequenceEqual(new[] { pin }));
            check("normal-pin-opacity-keeps-topmost-and-noactivate", (GetWindowLongPtr(pin, -20).ToInt64() & 0x08000008) == 0x08000008);
        }
        finally
        {
            File.WriteAllText(Path.Combine(output, prefix + "-samples.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static uint? ReadOwnedPixel(nint expected, HitPoint point)
    {
        if (WindowFromPoint(point) != expected) return null;
        nint dc = GetDC(0);
        if (dc == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            uint pixel = GetPixel(dc, point.X, point.Y);
            return pixel != uint.MaxValue && WindowFromPoint(point) == expected ? pixel : null;
        }
        finally { ReleaseDC(0, dc); }
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
