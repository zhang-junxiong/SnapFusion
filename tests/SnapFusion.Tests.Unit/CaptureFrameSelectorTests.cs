using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Unit;

public sealed class CaptureFrameSelectorTests
{
    [Fact]
    public void FirstOutputPreservesFirstSourceFrameAndDoesNotConsumeTheSecond()
    {
        Captured first = Frame(11), next = Frame(22);
        var source = new Queue<Captured?>([first, next]);
        Captured? selected = CaptureFrameSelector.Read(source.Dequeue, true, TestContext.Current.CancellationToken);
        Assert.NotNull(selected); Assert.Same(first, selected); Assert.Equal(11, selected.Timestamp);
        Assert.Equal(new byte[] { 11, 11, 11, 255 }, first.Pixels);
        Assert.Single(source); Assert.Same(next, source.Peek());
    }

    [Fact]
    public void LaterOutputUsesTheLatestOfTwoAndClearsOnlyDiscardedPixels()
    {
        Captured older = Frame(11), latest = Frame(22), pending = Frame(33);
        var source = new Queue<Captured?>([older, latest, pending]);
        Captured? selected = CaptureFrameSelector.Read(source.Dequeue, false, TestContext.Current.CancellationToken);
        Assert.NotNull(selected); Assert.Same(latest, selected); Assert.Equal(22, selected.Timestamp);
        Assert.Equal(new byte[4], older.Pixels);
        Assert.Equal(new byte[] { 22, 22, 22, 255 }, latest.Pixels);
        Assert.Single(source); Assert.Same(pending, source.Peek());
    }

    [Fact]
    public void EmptyReadDoesNotAdvanceFirstOutputSelection()
    {
        Captured first = Frame(11), next = Frame(22);
        var source = new Queue<Captured?>([null, first, next]);
        Assert.Null(CaptureFrameSelector.Read(source.Dequeue, true, TestContext.Current.CancellationToken));
        Assert.Same(first, CaptureFrameSelector.Read(source.Dequeue, true, TestContext.Current.CancellationToken));
        Assert.Single(source); Assert.Same(next, source.Peek());
    }

    [Fact]
    public void SourceFailureClearsAcquiredPixelsAndDoesNotMutateSelectionState()
    {
        Captured abandoned = Frame(11); int reads = 0;
        Assert.Throws<IOException>(() => CaptureFrameSelector.Read(
            () => ++reads == 1 ? abandoned : throw new IOException("fixture read failure"), false,
            TestContext.Current.CancellationToken));
        Assert.Equal(new byte[4], abandoned.Pixels);
        Captured retry = Frame(22), pending = Frame(33);
        var source = new Queue<Captured?>([retry, pending]);
        Assert.Same(retry, CaptureFrameSelector.Read(source.Dequeue, true, TestContext.Current.CancellationToken));
        Assert.Single(source); Assert.Same(pending, source.Peek());
    }

    [Fact]
    public void CancellationBeforeReadDoesNotConsumeAnySourceFrame()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel(); int reads = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => CaptureFrameSelector.Read(() => { reads++; return Frame(11); }, true, cancellation.Token));
        Assert.Equal(0, reads);
    }

    [Fact]
    public void CancellationAfterReadClearsPixelsAndRetryStillSelectsOnlyItsFirstFrame()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Captured abandoned = Frame(11); int reads = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => CaptureFrameSelector.Read(() =>
        {
            reads++; cancellation.Cancel(); return abandoned;
        }, true, cancellation.Token));
        Assert.Equal(1, reads); Assert.Equal(new byte[4], abandoned.Pixels);
        Captured retry = Frame(22), pending = Frame(33);
        var source = new Queue<Captured?>([retry, pending]);
        Assert.Same(retry, CaptureFrameSelector.Read(source.Dequeue, true, TestContext.Current.CancellationToken));
        Assert.Single(source); Assert.Same(pending, source.Peek());
    }

    private static Captured Frame(byte value) => new(1, 1, value, [value, value, value, 255]);
}
