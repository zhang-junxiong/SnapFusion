using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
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
