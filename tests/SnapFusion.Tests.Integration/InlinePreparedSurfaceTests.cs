using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetEditorCloak(nint window, int attribute, out uint value, int bytes);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static extern bool EditorNativeVisible(nint window);

    [Fact]
    public Task PreparedSurfaceRemainsHiddenAndCancellationReleasesItsHandle() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            window.PrepareNativeSurface();
            nint handle = new WindowInteropHelper(window).Handle;
            Assert.NotEqual((nint)0, handle); Assert.False(window.IsVisible);
            if (EditorNativeVisible(handle))
            {
                Assert.Equal(0, GetEditorCloak(handle, 14, out uint cloak, sizeof(uint)));
                Assert.NotEqual(0u, cloak & 1u);
            }
            window.CancelSession(); await window.CleanupTask;
            Assert.False(G02TestSupport.IsWindow(handle)); Assert.Equal(CaptureSessionState.Closed, session.State);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PreparedSurfaceBindsOnlyTheFinalFrozenSelectionBeforeShowing() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var seed = new CaptureSession(frame, new PixelRect(frame.Bounds.X, frame.Bounds.Y, 1, 1));
        var selected = new CaptureSession(frame, new PixelRect(20, 30, 120, 80));
        var window = new QuickEditWindow(seed, NoOutputServices());
        var overlay = new CaptureOverlayWindow(frame, regionOnly: true);
        bool copied = false;
        try
        {
            await PrepareHandoff(overlay, selected.Selection);
            window.PrepareNativeSurface(); nint handle = new WindowInteropHelper(window).Handle;
            // Preparation runs on the first selection input; confirmation is a later
            // input dispatch. Let WPF finish the hidden visibility/Loaded notifications.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(overlay.IsActive); Assert.False(window.IsVisible); Assert.False(window.IsActive);
            window.BindPreparedSession(selected, new QuickEditServices
            {
                CopyAsync = (_, _) => { copied = true; return Task.CompletedTask; },
                PinAsync = (_, _, _) => Task.CompletedTask,
                SaveAsync = (_, _) => Task.FromResult<string?>(null)
            });
            Assert.Equal(CaptureSessionState.Closed, seed.State); Assert.Same(selected, window.Session);
            Assert.False(window.IsVisible);
            var output = overlay.HandoffRegion(() => window.RunAsync());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PreviewReady;
            Assert.Equal(handle, new WindowInteropHelper(window).Handle); Assert.True(window.IsVisible);
            Assert.True(window.IsActive); Assert.False(overlay.IsVisible);
            Assert.Equal(0, GetEditorCloak(handle, 14, out uint cloak, sizeof(uint)));
            Assert.Equal(0u, cloak & 1u);
            var pixels = window.Compose();
            var actual = new byte[pixels.PixelWidth * pixels.PixelHeight * 4]; pixels.CopyPixels(actual, pixels.PixelWidth * 4, 0);
            Assert.Equal(selected.Region.Bgra32, actual);
            Assert.Throws<InvalidOperationException>(() => window.BindPreparedSession(selected, NoOutputServices()));
            Descendants<Button>(window).Single(b => AutomationProperties.GetName(b) == "复制")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(InlineEditOutcomeKind.Copied, (await output).Kind); Assert.True(copied);
        }
        finally { overlay.Close(); window.CancelSession(); await window.CleanupTask; selected.Close(); }
    });
}
