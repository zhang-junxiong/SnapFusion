using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QuickCancellationBeforeShowClosesTheSessionWithoutAHwnd(bool startCancelled) => OnSta(async () =>
    {
        var session = InputSession();
        var quick = new QuickEditWindow(session, NoOutputServices());
        try
        {
            if (startCancelled)
            {
                using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
                Assert.Equal(InlineEditOutcomeKind.Cancelled, (await quick.RunAsync(cancellation.Token)).Kind);
            }
            else quick.CancelSession();
            await quick.CleanupTask;
            Assert.Equal(0, new WindowInteropHelper(quick).Handle);
            Assert.Equal(CaptureSessionState.Closed, session.State);
            Assert.False(quick.IsVisible);
        }
        finally { quick.CancelSession(); await quick.CleanupTask; }
    });

    [Fact]
    public Task OrdinaryRegionSelectionClosesBeforeReturningItsBounds() => OnSta(async () =>
    {
        var seed = InputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        try
        {
            var selection = overlay.SelectRegionAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint hwnd = new WindowInteropHelper(overlay).Handle;
            CommitHandoffSelection(overlay, seed.Selection);
            Assert.Equal(seed.Selection, await selection);
            Assert.False(overlay.IsVisible);
            Assert.False(G02TestSupport.IsWindow(hwnd));
        }
        finally { overlay.Close(); seed.Close(); }
    });

    [Fact]
    public Task RegionHandoffKeepsTheSuccessorActiveAndDestroysThePredecessor() => OnSta(async () =>
    {
        var session = InputSession();
        var overlay = new CaptureOverlayWindow(session.Source, regionOnly: true);
        var quick = new QuickEditWindow(session, NoOutputServices());
        try
        {
            Task<InlineEditOutcome>? editing = null;
            var selection = overlay.SelectRegionForQuickEditAsync(bounds =>
            {
                Assert.Equal(session.Selection, bounds);
                editing = overlay.HandoffRegion(() => quick.RunAsync());
            });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint hwnd = new WindowInteropHelper(overlay).Handle;
            CommitHandoffSelection(overlay, session.Selection);
            Assert.NotNull(editing); // The transfer ran inside confirmation, without pumping the dispatcher.
            Assert.Equal(session.Selection, await selection); // Closed must not overwrite it with null.
            Assert.False(G02TestSupport.IsWindow(hwnd));
            Assert.False(overlay.IsVisible);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(quick.IsVisible);
            Assert.True(quick.IsActive);
            Assert.False(editing.IsCompleted);
            NativeKey(quick, 0x1B);
            Assert.Equal(InlineEditOutcomeKind.Cancelled, (await editing).Kind);
            Assert.Equal(CaptureSessionState.Closed, session.State);
        }
        finally { overlay.Close(); quick.CancelSession(); await quick.CleanupTask; }
    });

    [Fact]
    public Task SelectionCallbackFailureIsObservedAndClosesTheOverlay() => OnSta(async () =>
    {
        var seed = InputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        try
        {
            var failure = new InvalidOperationException("selection callback fixture");
            var selection = overlay.SelectRegionForQuickEditAsync(_ => throw failure);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint hwnd = new WindowInteropHelper(overlay).Handle;
            CommitHandoffSelection(overlay, seed.Selection);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await selection));
            Assert.False(G02TestSupport.IsWindow(hwnd));
        }
        finally { overlay.Close(); seed.Close(); }
    });

    [Fact]
    public Task FailedHandoffCallbackAlwaysDestroysThePredecessor() => OnSta(async () =>
    {
        var seed = InputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        try
        {
            await PrepareHandoff(overlay, seed.Selection);
            nint hwnd = new WindowInteropHelper(overlay).Handle;
            var failure = new InvalidOperationException("handoff fixture");
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                overlay.HandoffRegion<int>(() => throw failure)));
            Assert.False(G02TestSupport.IsWindow(hwnd));
            Assert.False(overlay.HasPendingRegionHandoff);
        }
        finally { overlay.Close(); seed.Close(); }
    });

    [Fact]
    public Task FailedSuccessorShowReleasesBothWindowsAndTheSession() => OnSta(async () =>
    {
        var session = InputSession();
        var overlay = new CaptureOverlayWindow(session.Source, regionOnly: true);
        var quick = new QuickEditWindow(session, NoOutputServices());
        nint successor = 0;
        quick.SourceInitialized += (_, _) =>
        {
            successor = new WindowInteropHelper(quick).Handle;
            throw new InvalidOperationException("successor fixture");
        };
        try
        {
            await PrepareHandoff(overlay, session.Selection);
            nint predecessor = new WindowInteropHelper(overlay).Handle;
            Assert.Throws<InvalidOperationException>(() => { _ = overlay.HandoffRegion(() => quick.RunAsync()); });
            Assert.NotEqual(0, successor);
            Assert.False(G02TestSupport.IsWindow(predecessor));
            Assert.False(G02TestSupport.IsWindow(successor));
            Assert.Equal(CaptureSessionState.Closed, session.State);
        }
        finally { overlay.Close(); quick.CancelSession(); await quick.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancelledRegionCannotShowASuccessor(bool escape) => OnSta(async () =>
    {
        var seed = InputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        try
        {
            await PrepareHandoff(overlay, seed.Selection);
            if (escape) NativeKey(overlay, 0x1B); else overlay.Close();
            bool called = false;
            Assert.Throws<OperationCanceledException>(() => overlay.HandoffRegion(() => called = true));
            Assert.False(called);
            Assert.False(overlay.IsVisible);
        }
        finally { overlay.Close(); seed.Close(); }
    });

    [Fact]
    public Task UnrelatedActivationCancelsAPendingRegionHandoff() => OnSta(async () =>
    {
        var seed = InputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        var other = new Window { Width = 160, Height = 100, ShowInTaskbar = false, Topmost = true };
        try
        {
            await PrepareHandoff(overlay, seed.Selection);
            other.Show(); other.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(overlay.IsVisible);
            Assert.False(overlay.HasPendingRegionHandoff);
        }
        finally { overlay.Close(); other.Close(); seed.Close(); }
    });

    internal static async Task PrepareHandoff(CaptureOverlayWindow overlay, PixelRect bounds)
    {
        var selection = overlay.SelectRegionForQuickEditAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CommitHandoffSelection(overlay, bounds);
        Assert.Equal(bounds, await selection);
        Assert.True(overlay.IsVisible);
        Assert.True(overlay.HasPendingRegionHandoff);
    }

    // These tests isolate lifetime transitions. The UX probe independently uses
    // native mouse dragging, composited pixels, HWND hit testing and Button.Click.
    private static void CommitHandoffSelection(CaptureOverlayWindow overlay, PixelRect bounds)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        ((SelectionModel)typeof(CaptureOverlayWindow).GetField("selection", flags)!.GetValue(overlay)!).Select(bounds);
        typeof(CaptureOverlayWindow).GetMethod("Confirm", flags)!.Invoke(overlay, null);
    }
}
