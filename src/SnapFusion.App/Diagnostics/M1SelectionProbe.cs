using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Diagnostics;

public static class M1SelectionProbe
{
    public static async Task<int> RunAsync(string reportPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        var results = new List<object>();
        object? cancelInputState = null;
        bool allPassed = true;
        void Check(string name, bool passed) { results.Add(new { name, passed }); allPassed &= passed; }
        var bounds = new DisplayGeometryService().GetVirtualBounds();
        var pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        for (int y = 0; y < bounds.Height; y++)
            for (int x = 0; x < bounds.Width; x++)
            {
                int offset = (y * bounds.Width + x) * 4;
                bool alternate = ((x / 32 + y / 32) & 1) == 0;
                pixels[offset] = alternate ? (byte)191 : (byte)150;
                pixels[offset + 1] = 113; pixels[offset + 2] = 57; pixels[offset + 3] = 255;
            }
        var frame = new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, bounds.Width * 4, pixels);
        var cancelOverlay = new CaptureOverlayWindow(frame);
        try
        {
            var canceled = cancelOverlay.SelectAsync();
            await IdleAsync(cancelOverlay);
            nint handle = new WindowInteropHelper(cancelOverlay).Handle;
            GetWindowRect(handle, out var rectangle);
            Check("Overlay HWND occupies physical virtual bounds", rectangle.Left == bounds.X && rectangle.Top == bounds.Y && rectangle.Right == bounds.Right && rectangle.Bottom == bounds.Bottom);
            var visual = new RenderTargetBitmap((int)Math.Ceiling(cancelOverlay.ActualWidth), (int)Math.Ceiling(cancelOverlay.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            visual.Render(cancelOverlay);
            ImageTransfer.Save(visual, Path.Combine(Path.GetDirectoryName(reportPath)!, "selection-fixture.png"));
            cancelInputState = new { cancelOverlay.IsActive, cancelOverlay.IsKeyboardFocusWithin, modifiers = System.Windows.Input.Keyboard.Modifiers.ToString() };
            SendKey(handle, 0x1B);
            bool completed = await Task.WhenAny(canceled, Task.Delay(3000)) == canceled;
            Check("Targeted native Escape cancels overlay", completed && await canceled is null);
            if (!completed) cancelOverlay.Close();
            Check("Canceled overlay HWND released", !IsWindow(handle));
        }
        finally { cancelOverlay.Close(); }

        var modifiedCancelOverlay = new CaptureOverlayWindow(frame);
        var keyboardState = new byte[256];
        bool restoreKeyboardState = false;
        try
        {
            var canceled = modifiedCancelOverlay.SelectAsync();
            await IdleAsync(modifiedCancelOverlay);
            if (!GetKeyboardState(keyboardState)) throw new System.ComponentModel.Win32Exception();
            var shifted = (byte[])keyboardState.Clone(); shifted[0x10] |= 0x80; shifted[0xA0] |= 0x80;
            // SetKeyboardState affects only this test thread's keyboard state, never physical/global input.
            if (!SetKeyboardState(shifted)) throw new System.ComponentModel.Win32Exception();
            restoreKeyboardState = true;
            bool shiftPresent = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
            SendKey(new WindowInteropHelper(modifiedCancelOverlay).Handle, 0x1B);
            bool completed = await Task.WhenAny(canceled, Task.Delay(3000)) == canceled;
            Check("Escape cancels while Shift is held in this thread", shiftPresent && completed && await canceled is null);
        }
        finally
        {
            if (restoreKeyboardState && !SetKeyboardState(keyboardState)) throw new System.ComponentModel.Win32Exception();
            modifiedCancelOverlay.Close();
        }

        var acceptOverlay = new CaptureOverlayWindow(frame);
        try
        {
            var accepted = acceptOverlay.SelectAsync();
            await IdleAsync(acceptOverlay);
            nint handle = new WindowInteropHelper(acceptOverlay).Handle;
            SendKey(handle, 0x27);
            await Task.Delay(100);
            var before = acceptOverlay.SelectedBounds;
            Check("Native arrow initializes physical selection", before is { IsEmpty: false });
            if (before is { } original)
            {
                SendKey(handle, 0x25);
                await Task.Delay(100);
                var expected = new PixelRect(original.X - 1, original.Y, original.Width, original.Height).ClampInside(bounds);
                Check("Native arrow applies clamped one-pixel movement", acceptOverlay.SelectedBounds == expected);
                SendKey(handle, 0x0D);
                bool completed = await Task.WhenAny(accepted, Task.Delay(3000)) == accepted;
                Check("Targeted native Enter confirms overlay", completed);
                if (completed)
                {
                    var result = await accepted;
                    Check("Selection crops frozen pixels at physical bounds", result?.Bounds == expected && result.GetPixel(expected.Origin) == frame.GetPixel(expected.Origin));
                }
                Check("Confirmed overlay HWND released", !IsWindow(handle));
            }
        }
        finally { acceptOverlay.Close(); }
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, fixture = "Generated checkerboard, not captured user desktop.",
            results, cancelInputState, limitations = "Native messages target this application's HWND only. No global input injection, cursor movement, manual mouse drag, mixed-DPI or external-application paste validation."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }

    private static async Task IdleAsync(Window window)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
    }
    private static void SendKey(nint target, int key)
    {
        PostMessage(target, 0x0100, key, 1);
        PostMessage(target, 0x0101, key, unchecked((nint)0xC0000001));
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetKeyboardState(byte[] state);
}
