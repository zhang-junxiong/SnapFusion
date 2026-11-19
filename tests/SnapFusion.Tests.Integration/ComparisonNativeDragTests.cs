using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class ComparisonTests
{
    [Fact]
    public Task NativePreviewDragMovesTheSplitAndChangesRenderedPixels() => OnSta(async () =>
    {
        var window = new ComparisonWindow { Width = 1100, Height = 850, Topmost = true, ShowActivated = true };
        using var pointer = new ComparisonOwnedPointer();
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            var geometry = new DisplayGeometryService();
            var cursor = geometry.GetCursorPosition();
            window.Show(); window.Activate(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            var display = geometry.GetDisplays().OrderByDescending(item => item.Bounds.Contains(cursor)).First();
            var area = display.WorkingArea;
            for (int pass = 0; pass < 2; pass++)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                window.Width = Math.Min(1100, (area.Width - 32) / dpi.DpiScaleX);
                window.Height = Math.Min(850, (area.Height - 32) / dpi.DpiScaleY);
                window.UpdateLayout();
                Assert.True(G02TestSupport.SetWindowPos(new WindowInteropHelper(window).Handle, new nint(-1),
                    area.X + 16, area.Y + 16, (int)Math.Round(window.Width * dpi.DpiScaleX),
                    (int)Math.Round(window.Height * dpi.DpiScaleY), 0x0010));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            Assert.True(area.Contains(G02TestSupport.WindowRect(new WindowInteropHelper(window).Handle)));
            byte[] a = Solid(200, 100, 255, 0, 0), b = Solid(200, 100, 0, 128, 0);
            await window.SetImageAsync(true, Bitmap(a, 200, 100));
            await window.SetImageAsync(false, Bitmap(b, 200, 100));
            Named<ComboBox>(window, "查看").SelectedIndex = 2;
            await window.PendingOperation; window.UpdateLayout();
            var preview = Named<Image>(window, "实际图片对比预览");
            var split = Named<Slider>(window, "A 占比");
            Assert.NotNull(preview.Source);
            Assert.True(split.ActualWidth > 10);
            Assert.True(split.IsEnabled, $"splitEnabled={split.IsEnabled}, mode={Named<ComboBox>(window, "查看").SelectedIndex}");
            Point center = split.TranslatePoint(new Point(split.ActualWidth / 2, split.ActualHeight / 2), window);
            object? hit = window.InputHitTest(center);
            Assert.True(hit is DependencyObject dependency && IsInside(dependency, split),
                $"The split slider is not hit-testable: hit={hit?.GetType().Name ?? "null"}, point={center}, size={split.ActualWidth}x{split.ActualHeight}");
            byte[] before = PreviewPixels(preview);
            nint handle = new WindowInteropHelper(window).Handle;
            var thumb = Descendants(split).OfType<Thumb>().FirstOrDefault()
                ?? throw new InvalidOperationException("The split slider has no thumb.");
            Point thumbCenter = thumb.TranslatePoint(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), window);
            Point target = split.TranslatePoint(new Point(split.ActualWidth * .75, split.ActualHeight / 2), window);
            void Mouse(uint message, Point client, int buttons)
            {
                Point point = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(client);
                int packed = ((int)Math.Round(point.X) & 0xffff) | ((int)Math.Round(point.Y) << 16);
                byte[] saved = new byte[256];
                Assert.True(G02TestSupport.GetKeyboardState(saved));
                byte[] keys = (byte[])saved.Clone();
                keys[1] = (byte)((keys[1] & 0x7f) | ((buttons & 1) != 0 ? 0x80 : 0));
                try
                {
                    Assert.True(G02TestSupport.SetKeyboardState(keys));
                    if (message == 0x0201) SendMessage(handle, 0x0200, 0, packed);
                    SendMessage(handle, message, buttons, packed);
                }
                finally { Assert.True(G02TestSupport.SetKeyboardState(saved)); }
            }
            await pointer.MoveAsync(window, thumbCenter);
            byte[] originalKeys = new byte[256];
            Assert.True(G02TestSupport.GetKeyboardState(originalKeys));
            byte[] draggingKeys = (byte[])originalKeys.Clone(); draggingKeys[1] |= 0x80;
            try
            {
                // SetCursorPos can enqueue mouse movement while MoveAsync yields. Keep the
                // native thread button state pressed across the complete owned drag.
                Assert.True(G02TestSupport.SetKeyboardState(draggingKeys));
                Mouse(0x0201, thumbCenter, 1);
                Assert.True(thumb.IsDragging, "A real routed native press must start the split thumb drag.");
                await pointer.MoveAsync(window, target);
                Mouse(0x0200, target, 1);
                Mouse(0x0202, target, 0);
            }
            finally { Assert.True(G02TestSupport.SetKeyboardState(originalKeys)); }
            Assert.False(thumb.IsDragging);
            Assert.InRange(split.Value, 65, 85);
            await window.PendingOperation;
            byte[] after = PreviewPixels(preview);
            Assert.False(before.SequenceEqual(after), "Dragging the split must change the actual rendered comparison pixels.");
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    [Fact]
    public Task DifferentSizedSourcesUseManualIntegerOffsetAndExportAtFullCanvasResolution() => OnSta(async () =>
    {
        var window = new ComparisonWindow { Width = 1100, Height = 850, ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
            await window.SetImageAsync(true, Bitmap(Solid(6, 4, 255, 0, 0), 6, 4));
            await window.SetImageAsync(false, Bitmap(Solid(4, 3, 0, 0, 255), 4, 3));
            Named<ComboBox>(window, "查看").SelectedIndex = 3; // Difference.
            Named<ComboBox>(window, "对齐").SelectedIndex = 2; // Manual integer offset.
            Named<TextBox>(window, "B 的 X").Text = "2";
            Named<TextBox>(window, "Y").Text = "1";
            await Click(window, "应用偏移");
            await window.PendingOperation;
            Assert.NotNull(window.CurrentMetrics);
            Assert.True(window.CurrentMetrics!.ComparedPixels > 0);
            Assert.Equal(6, window.CurrentMetrics.CanvasWidth);
            Assert.Equal(4, window.CurrentMetrics.CanvasHeight);
            string output = Path.Combine(Path.GetTempPath(), "SnapFusion-compare-different-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                await window.ExportDifferenceAsync(output, TestContext.Current.CancellationToken);
                var image = ImageTransfer.LoadFile(output);
                Assert.Equal(window.CurrentMetrics.CanvasWidth, image.PixelWidth);
                Assert.Equal(window.CurrentMetrics.CanvasHeight, image.PixelHeight);
            }
            finally { if (File.Exists(output)) File.Delete(output); }
        }
        finally { window.Close(); await window.CleanupTask; }
    });

    private static bool IsInside(DependencyObject? candidate, DependencyObject ancestor)
    {
        for (var current = candidate; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static byte[] Solid(int width, int height, byte b, byte g, byte r)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int index = 0; index < pixels.Length; index += 4) { pixels[index] = b; pixels[index + 1] = g; pixels[index + 2] = r; pixels[index + 3] = 255; }
        return pixels;
    }

    private static byte[] PreviewPixels(Image preview)
    {
        var source = (BitmapSource)preview.Source;
        if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    private sealed class ComparisonOwnedPointer : IDisposable
    {
        private readonly NativePoint original;
        private NativePoint last;
        public ComparisonOwnedPointer()
        {
            Assert.True(GetCursorPos(out original));
            last = original;
        }
        public async Task MoveAsync(Window window, Point client)
        {
            Assert.True(GetCursorPos(out var current));
            Assert.Equal(last, current);
            Point screen = window.PointToScreen(client);
            var target = new NativePoint((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
            Assert.Equal(new WindowInteropHelper(window).Handle, WindowFromPoint(target));
            NativePoint previous = last;
            Assert.True(SetCursorPos(target.X, target.Y));
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                Assert.True(GetCursorPos(out current));
                if (current == target) { last = target; return; }
                Assert.Equal(previous, current); // Stop if the user moves the pointer.
                Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2), "Owned pointer movement did not become observable.");
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        }
        public void Dispose()
        {
            if (GetCursorPos(out var current) && current == last) SetCursorPos(original.X, original.Y);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
