using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task CancellingBeforeEditorPreparationDoesNotCreateHiddenEditor() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var seed = InlineOutputSession();
        var window = new WorkbenchWindow(false, directory, new PreparedCapture(seed.Source)) { ShowActivated = false };
        Task? capture = null;
        try
        {
            await ShowReadyAsync(window);
            capture = window.CaptureAsync(true);
            await WaitForExitUiAsync(() => GetInlineHandoffField<CaptureOverlayWindow?>(window, "overlay")?.IsVisible == true);
            var overlay = GetInlineHandoffField<CaptureOverlayWindow>(window, "overlay");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, window.QuickEditorPreparationStartedQpc);
            Assert.Empty(window.OwnedWindows.OfType<QuickEditWindow>());
            overlay.Close();
            await capture.WaitAsync(TimeSpan.FromSeconds(5));
            // Let the former delayed callback become due; cancellation must disarm it.
            await Task.Delay(200);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, window.QuickEditorPreparationStartedQpc);
            Assert.Empty(window.OwnedWindows.OfType<QuickEditWindow>());
        }
        finally
        {
            GetInlineHandoffField<CaptureOverlayWindow?>(window, "overlay")?.Close();
            if (capture is not null) await capture;
            await window.CloseSessionAsync(); seed.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancellingSelectionOrExitingReleasesTheHiddenPreparedEditor(bool exit) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var seed = InlineOutputSession();
        var window = new WorkbenchWindow(false, directory, new PreparedCapture(seed.Source)) { ShowActivated = false };
        Task? capture = null;
        try
        {
            await ShowReadyAsync(window);
            capture = window.CaptureAsync(true);
            await WaitForExitUiAsync(() => GetInlineHandoffField<CaptureOverlayWindow?>(window, "overlay")?.IsVisible == true);
            G02TestSupport.SendKey(new WindowInteropHelper(GetInlineHandoffField<CaptureOverlayWindow>(window, "overlay")).Handle, G02TestSupport.VkRight);
            await WaitForExitUiAsync(() => window.OwnedWindows.OfType<QuickEditWindow>().Any(q => q.PreparedBeforeSelection));
            var prepared = window.OwnedWindows.OfType<QuickEditWindow>().Single();
            Assert.Equal(1, prepared.Session.Source.Width);
            Assert.Equal(1, prepared.Session.Source.Height);
            Assert.Equal(seed.Source.GetPixel(seed.Source.Origin), prepared.Session.Source.GetPixel(seed.Source.Origin));
            nint handle = new WindowInteropHelper(prepared).Handle;
            Assert.False(prepared.IsVisible); Assert.False(prepared.IsActive);
            if (exit) await window.CloseSessionAsync();
            else GetInlineHandoffField<CaptureOverlayWindow>(window, "overlay").Close();
            await capture.WaitAsync(TimeSpan.FromSeconds(5));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(G02TestSupport.IsWindow(handle));
            Assert.Equal(CaptureSessionState.Closed, prepared.Session.State);
            Assert.Empty(window.OwnedWindows.OfType<QuickEditWindow>());
        }
        finally
        {
            GetInlineHandoffField<CaptureOverlayWindow?>(window, "overlay")?.Close();
            if (capture is not null) await capture;
            await window.CloseSessionAsync(); seed.Close();
        }
    });

    private sealed class PreparedCapture(CaptureFrame frame) : ICaptureProvider
    {
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default) => Task.FromResult(frame);
    }
}
