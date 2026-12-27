using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class PreparedCaptureOverlayTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HiddenPreparationNeverReadsThePointerUntilTheFrameIsBound(bool pickColor) => Run(token =>
    {
        var bounds = new PixelRect(12, 20, 96, 64);
        var actualPointer = new PixelPoint(bounds.X + 35, bounds.Y + 27);
        bool mayRead = false;
        int reads = 0;
        PixelPoint ReadPointer()
        {
            Assert.True(mayRead, "The input desktop was queried while the shell was unbound.");
            reads++;
            return actualPointer;
        }

        var overlay = new CaptureOverlayWindow(bounds, pickColor: pickColor, readCursor: ReadPointer);
        try
        {
            overlay.PrepareNativeSurface();
            Assert.Equal(0, reads);
            mayRead = true;
            overlay.BindFrozenFrame(PatternFrame(bounds));
            Assert.Equal(1, reads);
            Assert.Equal(actualPointer, Field<PixelPoint>(overlay, "cursor"));
            var selected = Field<SelectionModel>(overlay, "selection").Selection;
            if (pickColor) Assert.Equal(new PixelRect(actualPointer.X, actualPointer.Y, 1, 1), selected);
            else Assert.Null(selected);
            return Task.CompletedTask;
        }
        finally { overlay.ReleasePreparedSurface(); }
    });

    [Fact]
    public Task ReleasingBoundOverlayPreservesClosedStateAndSharedPixelsButDropsDrawingReferences() => Run(token =>
    {
        var frame = PatternFrame(new PixelRect(0, 0, 1024, 768));
        byte[] expected = frame.Bgra32.ToArray();
        var overlay = new CaptureOverlayWindow(frame);
        var surface = Field<FrameworkElement>(overlay, "surface");
        int closedEvents = 0;
        bool boundDuringClosed = false, frameDuringClosed = false, bitmapDuringClosed = false;
        overlay.Closed += (_, _) =>
        {
            closedEvents++;
            boundDuringClosed = overlay.IsFrameBound;
            frameDuringClosed = ReferenceEquals(frame, Field<CaptureFrame?>(overlay, "frozenFrame"));
            bitmapDuringClosed = Field<BitmapSource?>(overlay, "frozenBitmap") is not null;
        };
        try
        {
            overlay.ReleasePreparedSurface();
            Assert.Equal(1, closedEvents);
            Assert.True(boundDuringClosed); Assert.True(frameDuringClosed); Assert.True(bitmapDuringClosed);
            Assert.False(overlay.IsFrameBound);
            Assert.Null(Field<CaptureFrame?>(overlay, "frozenFrame"));
            Assert.Null(Field<BitmapSource?>(overlay, "frozenBitmap"));
            Assert.Null(Field<BitmapSource?>(overlay, "sampleBitmap"));
            Assert.Null(Field<byte[]?>(overlay, "samplePixels"));
            Assert.Null(Field<FrameworkElement?>(overlay, "surface"));
            Assert.Null(VisualTreeHelper.GetParent(surface));
            Assert.Equal(expected, frame.Bgra32);
            overlay.ReleasePreparedSurface();
            Assert.Equal(1, closedEvents);
            return Task.CompletedTask;
        }
        finally { overlay.ReleasePreparedSurface(); }
    });

    [Fact]
    public Task UnboundPreparationNeverShowsOrTakesFocusAndCloseReleasesItsHandle() => Run(async token =>
    {
        var input = new TextBox { Text = "owned focus fixture" };
        var owner = new Window { Width = 320, Height = 200, Content = input };
        var overlay = new CaptureOverlayWindow(new DisplayGeometryService().GetDisplays()[0].Bounds);
        try
        {
            owner.Show(); owner.Activate(); input.Focus();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint foreground = G02TestSupport.GetForegroundWindow();
            var focused = Keyboard.FocusedElement;
            bool everVisible = false;
            int renderedEvents = 0;
            overlay.ContentRendered += (_, _) => renderedEvents++;
            overlay.IsVisibleChanged += (_, _) => everVisible |= overlay.IsVisible;
            overlay.PrepareNativeSurface();
            nint handle = new WindowInteropHelper(overlay).Handle;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            token.ThrowIfCancellationRequested();
            Assert.NotEqual((nint)0, handle); Assert.True(G02TestSupport.IsWindow(handle));
            Assert.False(everVisible); Assert.False(IsWindowVisible(handle)); Assert.False(overlay.IsActive);
            Assert.Null(HwndSource.FromHwnd(handle)!.RootVisual);
            Assert.Equal(0, renderedEvents);
            VerifyDetachedContentLayout(overlay, handle, new DisplayGeometryService().GetDisplays()[0].Bounds);
            Assert.Equal(foreground, G02TestSupport.GetForegroundWindow()); Assert.Same(focused, Keyboard.FocusedElement);
            Assert.False(overlay.IsFrameBound); Assert.False(overlay.IsReadyForInitialPresentation);
            Assert.Null(Field<CaptureFrame?>(overlay, "frozenFrame"));
            Assert.False(Field<DispatcherTimer>(overlay, "pointerTimer").IsEnabled);
            Assert.Throws<InvalidOperationException>(() => { _ = overlay.SelectAsync(); });
            Assert.Throws<InvalidOperationException>(() => { _ = overlay.SelectRegionAsync(); });
            overlay.ReleasePreparedSurface();
            Assert.False(G02TestSupport.IsWindow(handle));
        }
        finally { overlay.ReleasePreparedSurface(); owner.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FirstVisiblePreparedSurfaceUsesOnlyTheBoundFrameAndEscapeReleasesIt(bool pickColor) => Run(async token =>
    {
        var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
        var planned = new PixelRect(bounds.X + 7, bounds.Y + 11, Math.Max(1, bounds.Width - 20), Math.Max(1, bounds.Height - 24));
        var frame = PatternFrame(bounds);
        var overlay = new CaptureOverlayWindow(planned, pickColor: pickColor);
        var firstVisible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int hiddenRenderedEvents = 0;
        try
        {
            overlay.ContentRendered += (_, _) =>
            {
                if (!overlay.IsVisible) hiddenRenderedEvents++;
                if (!overlay.IsReadyForInitialPresentation || firstVisible.Task.IsCompleted) return;
                try
                {
                    Assert.Same(frame, Field<CaptureFrame>(overlay, "frozenFrame"));
                    Assert.Equal(frame.Bounds, G02TestSupport.WindowRect(new WindowInteropHelper(overlay).Handle));
                    VerifyEverySourcePixel(Field<BitmapSource>(overlay, "frozenBitmap"), frame);
                    VerifyVisibleSurface(overlay, frame, pickColor);
                    firstVisible.SetResult();
                }
                catch (Exception error) { firstVisible.TrySetException(error); }
            };
            overlay.PrepareNativeSurface(); nint handle = new WindowInteropHelper(overlay).Handle;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(firstVisible.Task.IsCompleted); Assert.False(IsWindowVisible(handle));
            Assert.Null(HwndSource.FromHwnd(handle)!.RootVisual);
            Assert.Equal(0, hiddenRenderedEvents);
            VerifyDetachedContentLayout(overlay, handle, planned);
            overlay.BindFrozenFrame(frame);
            Assert.False(overlay.IsVisible); Assert.False(IsWindowVisible(handle));
            Assert.Null(HwndSource.FromHwnd(handle)!.RootVisual);
            Assert.Equal(bounds, G02TestSupport.WindowRect(handle));
            Assert.Throws<InvalidOperationException>(() => overlay.BindFrozenFrame(frame));
            if (!pickColor) Field<SelectionModel>(overlay, "selection").Select(bounds);
            Task<CaptureFrame?> selected = overlay.SelectAsync();
            await firstVisible.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(0, hiddenRenderedEvents);
            Assert.True(overlay.IsActive); Assert.True(Field<DispatcherTimer>(overlay, "pointerTimer").IsEnabled);
            Assert.Equal(handle, new WindowInteropHelper(overlay).Handle);
            G02TestSupport.SendKey(handle, G02TestSupport.VkEscape);
            Assert.Null(await selected.WaitAsync(TimeSpan.FromSeconds(3), token));
            Assert.False(G02TestSupport.IsWindow(handle));
        }
        finally { overlay.ReleasePreparedSurface(); }
    });

    private static void VerifyEverySourcePixel(BitmapSource source, CaptureFrame frame)
    {
        Assert.Equal(frame.Width, source.PixelWidth); Assert.Equal(frame.Height, source.PixelHeight);
        var pixels = new byte[frame.Stride * frame.Height]; source.CopyPixels(pixels, frame.Stride, 0);
        int mismatches = 0;
        for (int offset = 0; offset < pixels.Length; offset += 4)
            for (int channel = 0; channel < 3; channel++)
                if (frame.Bgra32[offset + channel] != pixels[offset + channel]) mismatches++;
        Assert.Equal(0, mismatches);
    }

    private static void VerifyDetachedContentLayout(CaptureOverlayWindow overlay, nint handle, PixelRect bounds)
    {
        var content = Assert.IsAssignableFrom<FrameworkElement>(overlay.Content);
        double scale = new DisplayGeometryService().GetDpiForWindow(handle) / 96d;
        Assert.True(overlay.PreparedContentLayout);
        Assert.Null(VisualTreeHelper.GetParent(content));
        Assert.True(content.IsMeasureValid); Assert.True(content.IsArrangeValid);
        Assert.Equal(scale, VisualTreeHelper.GetDpi(content).DpiScaleX);
        Assert.Equal(scale, VisualTreeHelper.GetDpi(content).DpiScaleY);
        Assert.Equal(bounds.Width, (int)Math.Round(content.ActualWidth * scale));
        Assert.Equal(bounds.Height, (int)Math.Round(content.ActualHeight * scale));
    }

    private static void VerifyVisibleSurface(CaptureOverlayWindow overlay, CaptureFrame frame, bool pickColor)
    {
        var surface = Field<FrameworkElement>(overlay, "surface");
        var dpi = VisualTreeHelper.GetDpi(overlay);
        Assert.Equal(frame.Width, (int)Math.Round(surface.ActualWidth * dpi.DpiScaleX));
        Assert.Equal(frame.Height, (int)Math.Round(surface.ActualHeight * dpi.DpiScaleY));
        var image = new RenderTargetBitmap(frame.Width, frame.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(surface);
        var pixels = new byte[frame.Stride * frame.Height]; image.CopyPixels(pixels, frame.Stride, 0);
        Rect magnifier = overlay.LastMagnifierBounds;
        if (!magnifier.IsEmpty) magnifier.Inflate(4, 4);
        var selected = overlay.SelectedBounds;
        int compared = 0, mismatches = 0;
        // Exclude only the selection outline and magnifier. Every remaining canvas
        // pixel must be the current pattern, with the ordinary selection mask in color mode.
        for (int y = 8; y < frame.Height - 8; y++)
            for (int x = 8; x < frame.Width - 8; x++)
            {
                if (magnifier.Contains(new Point((x + 0.5) / dpi.DpiScaleX, (y + 0.5) / dpi.DpiScaleY))) continue;
                if (pickColor && selected is { } sample && Math.Abs(frame.Origin.X + x - sample.X) < 8 &&
                    Math.Abs(frame.Origin.Y + y - sample.Y) < 8) continue;
                int offset = y * frame.Stride + x * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    int original = frame.Bgra32[offset + channel];
                    int expected = pickColor ? (original * 120 + 127) / 255 : original;
                    if (Math.Abs(pixels[offset + channel] - expected) > 1) mismatches++;
                }
                if (pixels[offset + 3] != 255) mismatches++;
                compared++;
            }
        Assert.Equal(0, mismatches);
        Assert.True(compared > frame.Width * frame.Height / 4, "The first visible frame must expose a substantial independently checked canvas.");
    }

    private static CaptureFrame PatternFrame(PixelRect bounds)
    {
        var pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        for (int y = 0; y < bounds.Height; y++)
            for (int x = 0; x < bounds.Width; x++)
            {
                int offset = (y * bounds.Width + x) * 4;
                pixels[offset] = (byte)(32 + x % 192); pixels[offset + 1] = (byte)(32 + y % 192);
                pixels[offset + 2] = 173; pixels[offset + 3] = 255;
            }
        return new CaptureFrame(bounds.Origin, bounds.Width, bounds.Height, bounds.Width * 4, pixels);
    }

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;
    private static Task Run(Func<CancellationToken, Task> action) => G02TestSupport.RunOnStaDispatcherAsync(
        (token, _) => action(token), TestContext.Current.CancellationToken, null);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
}

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData("failure", false)]
    [InlineData("cancel", false)]
    [InlineData("exit", false)]
    [InlineData("display-change", false)]
    [InlineData("failure", true)]
    [InlineData("cancel", true)]
    [InlineData("exit", true)]
    [InlineData("display-change", true)]
    public Task PendingReadbackFailureCancellationOrExitReleasesTheHiddenPreparedOverlay(string outcome, bool pickColor) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var provider = new PreparedOverlayCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        Task? capture = null;
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture()); var original = window.Editor;
            capture = window.CaptureAsync(true, pickColor: pickColor);
            await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var overlay = ExitField<CaptureOverlayWindow>(window, "overlay");
            nint handle = new WindowInteropHelper(overlay).Handle;
            Assert.True(overlay.PreparedBeforeCapture); Assert.False(overlay.IsFrameBound);
            Assert.False(overlay.IsVisible); Assert.True(G02TestSupport.IsWindow(handle));
            bool everVisible = false; overlay.IsVisibleChanged += (_, _) => everVisible |= overlay.IsVisible;
            if (outcome == "failure") provider.Release.TrySetException(new InvalidOperationException("owned readback failure"));
            else if (outcome == "cancel") ExitField<CancellationTokenSource>(window, "captureCancellation").Cancel();
            else if (outcome == "display-change")
                Assert.True(G02TestSupport.PostMessage(handle, 0x007E, 0, 0)); // Owned HWND only; no real display configuration change.
            else await window.CloseSessionAsync();
            await capture.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            // An intentionally late provider result must not resurrect the old hidden shell.
            provider.Release.TrySetResult(ExitCaptureFrame());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(everVisible); Assert.False(G02TestSupport.IsWindow(handle));
            Assert.Null(ExitField<CaptureOverlayWindow?>(window, "overlay"));
            Assert.Same(original, window.Editor);
        }
        finally
        {
            ExitField<CancellationTokenSource?>(window, "captureCancellation")?.Cancel();
            ExitField<CaptureOverlayWindow?>(window, "overlay")?.ReleasePreparedSurface();
            provider.Release.TrySetResult(ExitCaptureFrame());
            if (capture is not null) await capture;
            await window.CloseSessionAsync();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FirstRegionUsesIdleShellWithoutReadingPixelsUntilRequested(bool invalidateDisplay) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new PreparedOverlayCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        Task? capture = null;
        try
        {
            await ShowReadyAsync(window);
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            var idle = ExitField<CaptureOverlayWindow>(window, "idleCaptureOverlay");
            Assert.NotNull(idle);
            nint idleHandle = new WindowInteropHelper(idle).Handle;
            Assert.True(G02TestSupport.IsWindow(idleHandle));
            Assert.True(idle.PreparedBeforeCapture);
            Assert.False(idle.IsVisible);
            Assert.False(idle.IsFrameBound);
            Assert.False(provider.Entered.Task.IsCompleted);

            if (invalidateDisplay)
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                idle.Closed += (_, _) => closed.TrySetResult();
                Assert.True(G02TestSupport.PostMessage(idleHandle, 0x007E, 0, 0));
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }
            capture = window.CaptureAsync(true);
            await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var active = ExitField<CaptureOverlayWindow>(window, "overlay");
            if (invalidateDisplay) Assert.NotSame(idle, active);
            else Assert.Same(idle, active);
            Assert.Null(ExitField<CaptureOverlayWindow?>(window, "idleCaptureOverlay"));
            Assert.False(active.IsVisible);
            Assert.False(active.IsFrameBound);
            ExitField<CancellationTokenSource>(window, "captureCancellation").Cancel();
            await capture.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(G02TestSupport.IsWindow(idleHandle));
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            var replacement = ExitField<CaptureOverlayWindow>(window, "idleCaptureOverlay");
            Assert.NotNull(replacement);
            Assert.NotSame(active, replacement);
            Assert.True(replacement.PreparedBeforeCapture);
            Assert.False(replacement.IsFrameBound);
            Assert.False(replacement.IsVisible);
            Assert.Equal(1, provider.Calls);
            nint nextHandle = new WindowInteropHelper(replacement).Handle;
            Assert.True(G02TestSupport.IsWindow(nextHandle));
            await window.CloseSessionAsync();
            Assert.False(G02TestSupport.IsWindow(nextHandle));
        }
        finally
        {
            ExitField<CancellationTokenSource?>(window, "captureCancellation")?.Cancel();
            provider.Release.TrySetResult(ExitCaptureFrame());
            if (capture is not null) await capture;
            await window.CloseSessionAsync();
        }
    });

    [Fact]
    public Task ClosingWorkbenchReleasesUnusedIdleShellWithoutCapturing() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var provider = new PreparedOverlayCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        nint handle;
        try
        {
            await ShowReadyAsync(window);
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            handle = new WindowInteropHelper(ExitField<CaptureOverlayWindow>(window, "idleCaptureOverlay")).Handle;
            Assert.True(G02TestSupport.IsWindow(handle));
        }
        finally { await window.CloseSessionAsync(); }
        Assert.False(G02TestSupport.IsWindow(handle));
        Assert.False(provider.Entered.Task.IsCompleted);
    });

    private sealed class PreparedOverlayCapture : ICaptureProvider
    {
        internal int Calls { get; private set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CaptureFrame> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        { Calls++; Entered.TrySetResult(); return Release.Task; }
    }
}
