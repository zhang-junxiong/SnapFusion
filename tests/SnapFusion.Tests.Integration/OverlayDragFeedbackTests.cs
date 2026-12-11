using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class OverlayDragFeedbackTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public Task CrossingTwoNativeProcessesThenReverseDraggingFromAChildKeepsTheManualRegion() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("cross-process-reverse-drag");
            var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
            using var left = G02TestSupport.StartFixture("--owned-window-locator-fixture");
            using var right = G02TestSupport.StartFixture("--owned-window-locator-fixture");
            nint leftRoot = 0, rightRoot = 0;
            CaptureOverlayWindow? overlay = null;
            try
            {
                var first = await G02TestSupport.ReadFixtureJsonAsync(left, token);
                leftRoot = (nint)first.GetProperty("parent").GetInt64();
                var second = await G02TestSupport.ReadFixtureJsonAsync(right, token);
                rightRoot = (nint)second.GetProperty("parent").GetInt64();
                nint rightChild = (nint)second.GetProperty("nested").GetInt64();
                var size = G02TestSupport.WindowRect(leftRoot);
                Assert.True(bounds.Width >= 2 * size.Width && bounds.Height >= size.Height);
                int x = bounds.X + (bounds.Width - 2 * size.Width) / 2;
                int y = bounds.Y + (bounds.Height - size.Height) / 2;
                G02TestSupport.MoveWindow(leftRoot, new(x, y));
                G02TestSupport.MoveWindow(rightRoot, new(x + size.Width, y));
                var leftPoint = new PixelPoint(x + size.Width / 3, y + size.Height / 2);
                var child = G02TestSupport.WindowRect(rightChild).Intersect(G02TestSupport.WindowRect(rightRoot));
                var rightPoint = new PixelPoint(child.X + child.Width / 2, child.Y + child.Height / 2);
                await G02TestSupport.EnsureOwnedTopWindowAsync(leftRoot, leftPoint, left.Id, token);
                await G02TestSupport.EnsureOwnedTopWindowAsync(rightRoot, rightPoint, right.Id, token);

                var frame = new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, bounds.Width * 4,
                    new byte[checked(bounds.Width * bounds.Height * 4)]);
                overlay = new CaptureOverlayWindow(frame);
                using var pointer = new OwnedPointer();
                var result = overlay.SelectAsync();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var handle = new WindowInteropHelper(overlay).Handle;
                var dpi = VisualTreeHelper.GetDpi(overlay).PixelsPerInchX;
                var readyMs = new List<double>();
                for (int i = 0; i < 6; i++)
                {
                    bool toLeft = i % 2 == 0;
                    var point = toLeft ? leftPoint : rightPoint;
                    nint root = toLeft ? leftRoot : rightRoot;
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    await pointer.MoveAsync(handle, point, token);
                    NativeMouse(overlay, point, G02TestSupport.WmMousemove, false);
                    await G02TestSupport.UntilAsync(() => overlay.CandidateSnapshot.Any(c => c.Handle == root) &&
                        (toLeft || overlay.CandidateSnapshot.Any(c => c.Handle == rightChild)), token);
                    readyMs.Add(timer.Elapsed.TotalMilliseconds);
                    Assert.Equal(root, overlay.CandidateSnapshot[overlay.CandidateIndex].Handle);
                }
                NativeMouse(overlay, rightPoint, G02TestSupport.WmLbuttondown, true);
                Assert.True(Field<SelectionModel>(overlay, "selection").IsDragging);
                await pointer.MoveAsync(handle, leftPoint, token);
                NativeMouse(overlay, leftPoint, G02TestSupport.WmMousemove, true);
                NativeMouse(overlay, leftPoint, G02TestSupport.WmLbuttonup, false);
                var expected = PixelRect.FromPoints(rightPoint, leftPoint);
                Assert.Equal<PixelRect?>(expected, overlay.SelectedBounds);
                G02TestSupport.SendKey(handle, G02TestSupport.VkReturn);
                Assert.Equal(expected, (await result.WaitAsync(TimeSpan.FromSeconds(3), token))!.Bounds);
                G02TestSupport.WriteJson(Path.Combine(directory, "report.json"), new
                {
                    leftPid = left.Id, rightPid = right.Id, bounds, leftPoint, rightPoint, readyMs, expected, dpi
                });
            }
            finally
            {
                overlay?.Close();
                G02TestSupport.EmergencyCleanup(left, leftRoot);
                G02TestSupport.EmergencyCleanup(right, rightRoot);
            }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task InitialLayoutReusePreservesPhysicalBoundsAndRepairsAChangedNativeWindow() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, progress) =>
        {
            var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
            var frame = new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, bounds.Width * 4,
                new byte[checked(bounds.Width * bounds.Height * 4)]);
            var overlay = new CaptureOverlayWindow(frame);
            try
            {
                _ = overlay.SelectAsync();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Field<DispatcherTimer>(overlay, "pointerTimer").Stop();
                overlay.UpdateLayout();
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.Equal(bounds, G02TestSupport.WindowRect(handle));
                // This attribute is set-only; DwmGetWindowAttribute rejects it.
                Assert.Equal(0, overlay.DisableTransitionsResult);
                var apply = typeof(CaptureOverlayWindow).GetMethod("ApplyPhysicalBounds", Private)!;
                int placements = overlay.NativePlacementCount, refreshes = overlay.LayoutRefreshCount, reused = overlay.ReusedLayoutCount;
                apply.Invoke(overlay, null);
                Assert.Equal(placements, overlay.NativePlacementCount);
                Assert.Equal(refreshes, overlay.LayoutRefreshCount);
                Assert.Equal(reused + 1, overlay.ReusedLayoutCount);
                Assert.True(G02TestSupport.SetWindowPos(handle, 0, bounds.X + 3, bounds.Y + 3,
                    Math.Max(1, bounds.Width - 6), Math.Max(1, bounds.Height - 6), 0x0014));
                Assert.NotEqual(bounds, G02TestSupport.WindowRect(handle));
                apply.Invoke(overlay, null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                token.ThrowIfCancellationRequested();
                overlay.UpdateLayout();
                Assert.Equal(bounds, G02TestSupport.WindowRect(handle));
                Assert.True(overlay.NativePlacementCount > placements);
                var dpi = VisualTreeHelper.GetDpi(overlay);
                Assert.Equal(bounds.Width, (int)Math.Round(overlay.ActualWidth * dpi.DpiScaleX));
                Assert.Equal(bounds.Height, (int)Math.Round(overlay.ActualHeight * dpi.DpiScaleY));
            }
            finally { overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    public void FeedbackUsesEachAvailableExteriorAtDifferentDpiAndNegativePhysicalOrigins(int dpi)
    {
        var physical = new PixelRect(-1920, -600, 1600, 1200);
        var origin = new PixelPoint(-3000, -1000);
        Rect Dip(PixelRect value)
        {
            var start = DisplayGeometryService.PhysicalToLocalDip(value.Origin, origin, (uint)dpi, (uint)dpi);
            return new Rect(start.X, start.Y, value.Width * 96d / dpi, value.Height * 96d / dpi);
        }
        var monitor = Dip(physical);
        PixelRect[] selections = [
            new(physical.X, physical.Y + 420, physical.Width, physical.Height - 420),
            new(physical.X, physical.Y, physical.Width, physical.Height - 420),
            new(physical.X + 640, physical.Y, physical.Width - 640, physical.Height),
            new(physical.X, physical.Y, physical.Width - 640, physical.Height)];
        foreach (var bounds in selections)
        {
            var selected = Dip(bounds);
            var placed = CaptureOverlayWindow.PlaceMagnifier(monitor, selected, new Size(238, 200), selected.TopLeft);
            Assert.True(monitor.Contains(placed), $"dpi={dpi}; monitor={monitor}; placed={placed}");
            Assert.False(placed.IntersectsWith(selected), $"dpi={dpi}; selected={selected}; placed={placed}");
            Assert.Equal(new Size(238, 200), placed.Size);
        }
    }

    [Fact]
    public void FullSelectionAndSmallViewportKeepFeedbackInsideTheFrozenViewport()
    {
        var tiny = new Rect(-12, -8, 100, 60);
        var placed = CaptureOverlayWindow.PlaceMagnifier(tiny, tiny, new Size(238, 200), new Point(2000, -2000));
        Assert.Equal(tiny, placed);
        var monitor = new Rect(-640, -360, 1280, 720);
        var full = CaptureOverlayWindow.PlaceMagnifier(monitor, monitor, new Size(238, 200), new Point(1000, 1000));
        Assert.True(monitor.Contains(full)); Assert.Equal(new Size(238, 200), full.Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NativeDragLeavesSelectedPixelsUncoveredAndRestoresConfirmation(bool loseCapture) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("overlay-drag-feedback");
            var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
            Assert.True(bounds.Width >= 640 && bounds.Height >= 480, "This native fixture needs a usable desktop, never a smaller substitute capture.");
            var pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
            for (int y = 0; y < bounds.Height; y++)
                for (int x = 0; x < bounds.Width; x++)
                {
                    int offset = (y * bounds.Width + x) * 4;
                    pixels[offset] = (byte)(x % 191 + 32); pixels[offset + 1] = (byte)(y % 191 + 32);
                    pixels[offset + 2] = 137; pixels[offset + 3] = 255;
                }
            var frame = new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, bounds.Width * 4, pixels);
            byte[] originalHash = SHA256.HashData(frame.Bgra32);
            var overlay = new CaptureOverlayWindow(frame);
            using var pointer = new OwnedPointer();
            byte[] originalKeys = new byte[256];
            Assert.True(G02TestSupport.GetKeyboardState(originalKeys));
            try
            {
                var result = overlay.SelectAsync();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); overlay.UpdateLayout();
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.Equal(bounds, G02TestSupport.WindowRect(handle));
                var toolbar = Field<Border>(overlay, "toolbar");
                Assert.True(toolbar.IsVisible);
                var start = new PixelPoint(bounds.X + 8, bounds.Y + bounds.Height / 10);
                var end = new PixelPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                var expected = PixelRect.FromEdges(start.X, start.Y, end.X, end.Y);
                await pointer.MoveAsync(handle, start, token);
                NativeMouse(overlay, start, 0x0200, false);
                byte[] draggingKeys = (byte[])originalKeys.Clone(); draggingKeys[1] |= 0x80;
                Assert.True(G02TestSupport.SetKeyboardState(draggingKeys));
                NativeMouse(overlay, start, 0x0201, true);
                Assert.True(Field<SelectionModel>(overlay, "selection").IsDragging);
                Assert.False(overlay.CanPrepareQuickEditor);
                await pointer.MoveAsync(handle, end, token);
                NativeMouse(overlay, end, 0x0200, true);
                // Moves now coalesce to a display frame. Await observable selection state,
                // then retain the existing full interior-pixel and release assertions.
                var feedbackDeadline = System.Diagnostics.Stopwatch.StartNew();
                while (overlay.SelectedBounds != expected && feedbackDeadline.Elapsed < TimeSpan.FromSeconds(1))
                    await Task.Delay(5, token);
                Assert.Equal(expected, overlay.SelectedBounds);
                Assert.Equal(Visibility.Collapsed, toolbar.Visibility);
                Assert.False(Field<Button>(overlay, "confirmButton").IsEnabled);
                overlay.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(overlay);
                var snapshot = new RenderTargetBitmap(bounds.Width, bounds.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                snapshot.Render(overlay);
                var selectedDip = new Rect(overlay.PointFromScreen(new Point(expected.X, expected.Y)),
                    new Size(expected.Width / dpi.DpiScaleX, expected.Height / dpi.DpiScaleY));
                Assert.False(overlay.LastMagnifierBounds.IsEmpty);
                Assert.True(new Rect(0, 0, overlay.ActualWidth, overlay.ActualHeight).Contains(overlay.LastMagnifierBounds));
                Assert.False(overlay.LastMagnifierBounds.IntersectsWith(selectedDip));
                // Check every interior pixel, not just the magnifier's reported geometry.
                // This also detects a large toolbar that was accidentally still rendered.
                byte[] actual = new byte[pixels.Length]; snapshot.CopyPixels(actual, frame.Stride, 0);
                for (int y = expected.Y - bounds.Y + 8; y < expected.Bottom - bounds.Y - 8; y++)
                {
                    int offset = y * frame.Stride + (expected.X - bounds.X + 8) * 4;
                    int length = (expected.Width - 16) * 4;
                    Assert.True(pixels.AsSpan(offset, length).SequenceEqual(actual.AsSpan(offset, length)), $"Selected row {y} was covered or resampled.");
                }
                G02TestSupport.WriteNew(Path.Combine(directory, "dragging.png"), ImageTransfer.EncodePng(snapshot));
                Rect dragFeedback = overlay.LastMagnifierBounds;
                if (loseCapture) overlay.ReleaseMouseCapture();
                NativeMouse(overlay, end, 0x0202, false);
                Assert.True(G02TestSupport.SetKeyboardState(originalKeys));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); overlay.UpdateLayout();
                Assert.False(Field<SelectionModel>(overlay, "selection").IsDragging);
                Assert.False(overlay.IsMouseCaptured);
                Assert.True(overlay.CanPrepareQuickEditor);
                Assert.True(toolbar.IsVisible);
                Assert.True(Field<Button>(overlay, "confirmButton").IsVisible);
                Assert.True(Field<Button>(overlay, "confirmButton").IsEnabled);
                Assert.Contains("可继续微调", Field<TextBlock>(overlay, "selectionText").Text, StringComparison.Ordinal);
                G02TestSupport.SendKey(handle, G02TestSupport.VkReturn);
                var captured = Assert.IsType<CaptureFrame>(await result.WaitAsync(TimeSpan.FromSeconds(3), token));
                Assert.Equal(expected, captured.Bounds);
                Assert.Equal(frame.Crop(expected).Bgra32, captured.Bgra32);
                Assert.Equal(originalHash, SHA256.HashData(frame.Bgra32));
                Assert.False(G02TestSupport.IsWindow(handle));
                G02TestSupport.WriteJson(Path.Combine(directory, "report.json"), new
                {
                    passed = true, loseCapture, bounds, expected, dpi = dpi.PixelsPerInchX, dragFeedback,
                    scope = "Actual HWND and rendered WPF surface; owned physical pointer and thread-local native mouse messages. Every selected interior BGRA pixel matches the generated frozen frame; Enter crop is exact. Not physical human input or a mixed-DPI hardware matrix."
                });
                TestContext.Current.TestOutputHelper!.WriteLine($"overlayDrag loseCapture={loseCapture};evidence={directory}");
            }
            finally { Assert.True(G02TestSupport.SetKeyboardState(originalKeys)); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Private)!.GetValue(value)!;

    private static void NativeMouse(Window window, PixelPoint point, uint message, bool pressed)
    {
        Point client = window.PointFromScreen(new Point(point.X, point.Y));
        Point device = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(client);
        byte[] saved = new byte[256]; Assert.True(G02TestSupport.GetKeyboardState(saved));
        byte[] keys = (byte[])saved.Clone(); keys[1] = (byte)((keys[1] & 0x7f) | (pressed ? 0x80 : 0));
        try
        {
            Assert.True(G02TestSupport.SetKeyboardState(keys));
            SendMessage(new WindowInteropHelper(window).Handle, message, pressed ? 1 : 0,
                G02TestSupport.MakeLParam((int)Math.Round(device.X), (int)Math.Round(device.Y)));
        }
        finally { Assert.True(G02TestSupport.SetKeyboardState(saved)); }
    }

    private sealed class OwnedPointer : IDisposable
    {
        private readonly PixelPoint original = G02TestSupport.Cursor();
        private PixelPoint? last;
        internal async Task MoveAsync(nint window, PixelPoint target, CancellationToken token)
        {
            var previous = last ?? original;
            Assert.Equal(previous, G02TestSupport.Cursor());
            Assert.Equal(window, G02TestSupport.WindowFromPoint(new G02TestSupport.NativePoint { X = target.X, Y = target.Y }));
            Assert.True(SetCursorPos(target.X, target.Y));
            await G02TestSupport.UntilAsync(() =>
            {
                var current = G02TestSupport.Cursor();
                if (current == target) { last = target; return true; }
                Assert.Equal(previous, current); return false;
            }, token);
        }
        public void Dispose()
        {
            if (last is { } owned && G02TestSupport.Cursor() == owned) SetCursorPos(original.X, original.Y);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
