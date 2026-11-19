using System.Reflection;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WorkbenchHandoffReleasesTheEditorOnCancellationOrExit(bool exit) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var workbench = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var seed = InlineOutputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            await ShowReadyAsync(workbench); workbench.Hide();
            await InlineCaptureEditingTests.PrepareHandoff(overlay, seed.Selection);
            nint predecessor = new WindowInteropHelper(overlay).Handle;
            var editing = workbench.RunInlineEdit(seed.Source, seed.Selection, cancellation.Token, selectionHandoff: overlay);
            var quick = GetInlineHandoffField<QuickEditWindow>(workbench, "activeQuickEdit");
            nint successor = new WindowInteropHelper(quick).Handle;
            Assert.True(quick.IsVisible);
            Assert.False(G02TestSupport.IsWindow(predecessor));
            if (exit) await workbench.CloseSessionAsync(); else cancellation.Cancel();
            Assert.Equal(InlineEditOutcomeKind.Cancelled, (await editing).Kind);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(G02TestSupport.IsWindow(successor));
            Assert.Equal(CaptureSessionState.Closed, quick.Session.State);
            Assert.Null(GetInlineHandoffField<QuickEditWindow?>(workbench, "activeQuickEdit"));
            Assert.True(GetInlineHandoffField<Task>(workbench, "quickEditCleanup").IsCompletedSuccessfully);
        }
        finally { overlay.Close(); seed.Close(); await workbench.CloseSessionAsync(); }
    });

    [Fact]
    public Task WorkbenchRejectsACancelledHandoffWithoutLeavingPendingCleanup() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var workbench = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var seed = InlineOutputSession();
        var overlay = new CaptureOverlayWindow(seed.Source, regionOnly: true);
        try
        {
            await ShowReadyAsync(workbench); workbench.Hide();
            await InlineCaptureEditingTests.PrepareHandoff(overlay, seed.Selection);
            overlay.Close();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                workbench.RunInlineEdit(seed.Source, seed.Selection, TestContext.Current.CancellationToken, selectionHandoff: overlay));
            Assert.Null(GetInlineHandoffField<QuickEditWindow?>(workbench, "activeQuickEdit"));
            Assert.True(GetInlineHandoffField<Task>(workbench, "quickEditCleanup").IsCompletedSuccessfully);
        }
        finally { overlay.Close(); seed.Close(); await workbench.CloseSessionAsync(); }
    });

    private static T GetInlineHandoffField<T>(WorkbenchWindow window, string name) =>
        (T)typeof(WorkbenchWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
}
