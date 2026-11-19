using System.Diagnostics;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class CoreCaptureDeadlineTests
{
    [Fact]
    public async Task HighResolutionDeadlineKeepsEightyMillisecondsAndReleasesAfterTimeout()
    {
        using var deadline = new CoreCaptureDeadline(TimeSpan.FromMilliseconds(80));
        var elapsed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var observed = deadline.Token.Register(() => elapsed.TrySetResult(Stopwatch.GetTimestamp()));
        long signaled = await elapsed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal("high-resolution", deadline.Mode);
        Assert.True(signaled >= deadline.DueQpc, "A more precise timer must not shorten the original 80 ms pause budget.");
        Assert.True(deadline.SignalQpc >= deadline.DueQpc);
        deadline.Dispose();
        AssertReleased(deadline);
    }

    [Fact]
    public async Task CompletedPauseReleasesTheTimerWithoutLateCancellation()
    {
        using var deadline = new CoreCaptureDeadline(TimeSpan.FromMilliseconds(80));
        CancellationToken token = deadline.Token;
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var observed = token.Register(() => canceled.TrySetResult());
        deadline.Dispose();
        AssertReleased(deadline);
        await Task.Delay(120, TestContext.Current.CancellationToken);
        Assert.False(token.IsCancellationRequested);
        Assert.False(canceled.Task.IsCompleted);
    }

    [Fact]
    public async Task ManagedFallbackKeepsTheOriginalDeadlineAndNeedsNoNativeHandle()
    {
        // Exercise the same managed remainder used when the native timer is unavailable.
        using var deadline = new CoreCaptureDeadline(TimeSpan.FromMilliseconds(80), enableHighResolution: false);
        var elapsed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var observed = deadline.Token.Register(() => elapsed.TrySetResult(Stopwatch.GetTimestamp()));
        long signaled = await elapsed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal("managed-fallback", deadline.Mode);
        Assert.True(signaled >= deadline.DueQpc);
        deadline.Dispose();
        AssertReleased(deadline);
    }

    [Fact]
    public async Task CancellationCallbackCanDisposeItsOwnDeadlineWithoutDeadlock()
    {
        using var deadline = new CoreCaptureDeadline(TimeSpan.FromMilliseconds(80));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var observed = deadline.Token.Register(() =>
        {
            deadline.Dispose();
            completed.TrySetResult();
        });
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        AssertReleased(deadline);
    }

    private static void AssertReleased(CoreCaptureDeadline deadline)
    {
        Assert.True(deadline.IsDisposed);
        Assert.True(deadline.NativeHandleOwnerDisposed);
        Assert.True(deadline.RegistrationOwnerReleased);
        if (deadline.Mode == "high-resolution") Assert.True(deadline.UnregisterSucceeded);
    }
}
