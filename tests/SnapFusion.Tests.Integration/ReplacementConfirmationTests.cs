using System.Reflection;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class ReplacementFlowTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ConfirmationCannotApproveAnEditorChangedInItsNestedMessageLoop(bool capture, bool replace) => Sta(async () =>
    {
        var window = Create(new Provider(_ => Task.FromResult(Frame())));
        try
        {
            await Show(window); Dirty(window); EditorView? latest = null; string? latestDocument = null;
            bool Confirm()
            {
                PumpConfirmation(() =>
                {
                    if (replace) window.SetImage(Image(40, 30));
                    Dirty(window); latest = window.Editor; latestDocument = latest!.Document.ToJson();
                });
                return true;
            }
            if (capture) await window.CaptureAsync(false, new(0, 0, 16, 12), confirm: Confirm);
            else await window.OpenImageAsync(false, () => "owned.png", Confirm, (_, _) => Task.FromResult(Image(16, 12)));
            Assert.Same(latest, window.Editor); Assert.Equal(latestDocument, window.Editor!.Document.ToJson());
            Assert.True(window.ConfirmReplace(() => true)); // The next explicit attempt is allowed.
        }
        finally { await Close(window); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NestedReplacementCannotStartAnotherConfirmationOrBypassItWithACleanEditor(bool clean) => Sta(async () =>
    {
        var window = Create();
        try
        {
            await Show(window); Dirty(window); bool nestedAccepted = true; int nestedPrompts = 0;
            bool accepted = window.ConfirmReplace(() =>
            {
                PumpConfirmation(() =>
                {
                    if (clean) window.SetImage(Image());
                    nestedAccepted = window.ConfirmReplace(() => { nestedPrompts++; return true; });
                });
                return true;
            });
            Assert.False(nestedAccepted); Assert.Equal(0, nestedPrompts); Assert.Equal(!clean, accepted);
            Assert.True(window.ConfirmReplace(() => true));
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task FailedConfirmationReleasesItsGuardForRetry() => Sta(async () =>
    {
        var window = Create();
        try
        {
            await Show(window); Dirty(window);
            Assert.Throws<InvalidOperationException>(() => window.ConfirmReplace(() => throw new InvalidOperationException("Owned confirmation failure")));
            int calls = 0; Assert.True(window.ConfirmReplace(() => { calls++; return true; })); Assert.Equal(1, calls);
        }
        finally { await Close(window); }
    });

    [Fact]
    public Task CaptureCancellationDuringConfirmationPreservesTheEditor() => Sta(async () =>
    {
        var window = Create(new Provider(_ => Task.FromResult(Frame())));
        try
        {
            await Show(window); Dirty(window); var original = window.Editor;
            await window.CaptureAsync(false, new(0, 0, 16, 12), confirm: () =>
            {
                var cancellation = (CancellationTokenSource)typeof(WorkbenchWindow)
                    .GetField("captureCancellation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                PumpConfirmation(cancellation.Cancel); return true;
            });
            Assert.Same(original, window.Editor); Assert.Single(window.Editor!.Document.Items);
        }
        finally { await Close(window); }
    });

    private static void PumpConfirmation(Action action)
    {
        var frame = new DispatcherFrame(); Exception? failure = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        { try { action(); } catch (Exception error) { failure = error; } finally { frame.Continue = false; } }));
        Dispatcher.PushFrame(frame);
        if (failure is not null) throw failure;
    }
}
