using SnapFusion.Recording.Capture;

namespace SnapFusion.Tests.Unit;

public sealed class DesktopImageCacheTests
{
    [Fact]
    public void PointerOnlyStartupCannotProduceAnUninitializedDesktop()
    {
        using var cache = new DesktopImageCache();
        for (int index = 0; index < 3; index++)
            Assert.Null(cache.ReadFrame(0, () => throw new InvalidOperationException("Pointer-only resource must not be read."), TestContext.Current.CancellationToken));
        byte[] firstDesktop = [20, 40, 80, 255];
        Assert.Equal(firstDesktop, cache.ReadFrame(1, () => firstDesktop, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MovingAndHidingSeparatePointerPreservesDesktopWithoutTrails()
    {
        using var cache = new DesktopImageCache();
        byte[] desktop = [20, 40, 80, 255, 50, 60, 70, 255];
        byte[] original = desktop.ToArray();
        var first = Assert.IsType<byte[]>(cache.ReadFrame(1, () => desktop, TestContext.Current.CancellationToken));
        ComposePointer(first, 0);
        Assert.Equal(new byte[] { 255, 255, 255, 255, 50, 60, 70, 255 }, first);
        var moved = Assert.IsType<byte[]>(cache.ReadFrame(0, UnexpectedRead, TestContext.Current.CancellationToken));
        ComposePointer(moved, 1);
        Assert.Equal(new byte[] { 20, 40, 80, 255, 255, 255, 255, 255 }, moved);
        Assert.Equal(original, cache.ReadFrame(0, UnexpectedRead, TestContext.Current.CancellationToken)); // Pointer hidden.
        Assert.Equal(original, desktop);
    }

    [Fact]
    public void RealBlackDesktopIsAcceptedAndReplacesPreviousContent()
    {
        using var cache = new DesktopImageCache();
        byte[] previous = [20, 40, 80, 255];
        var output = Assert.IsType<byte[]>(cache.ReadFrame(1, () => previous, TestContext.Current.CancellationToken));
        byte[] black = [0, 0, 0, 255];
        Assert.Equal(black, cache.ReadFrame(2, () => black, TestContext.Current.CancellationToken));
        Assert.All(previous, value => Assert.Equal(0, value));
        Assert.Equal(new byte[] { 20, 40, 80, 255 }, output);
        Assert.Equal(black, cache.ReadFrame(0, UnexpectedRead, TestContext.Current.CancellationToken));
        cache.Dispose();
        Assert.All(black, value => Assert.Equal(0, value));
        Assert.Null(cache.ReadFrame(0, UnexpectedRead, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CanceledReadDoesNotReplaceOrExposeDesktop()
    {
        using var cache = new DesktopImageCache();
        byte[] desktop = [20, 40, 80, 255];
        cache.ReadFrame(1, () => desktop, TestContext.Current.CancellationToken);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => cache.ReadFrame(2, UnexpectedRead, canceled.Token));
        Assert.Equal(desktop, cache.ReadFrame(0, UnexpectedRead, TestContext.Current.CancellationToken));
    }

    private static byte[] UnexpectedRead() => throw new InvalidOperationException("Pointer-only resource must not be read.");
    private static void ComposePointer(byte[] pixels, int left) => DesktopPointerCompositor.Composite(
        pixels, 2, 1, 8, DesktopPointerShapeType.Color, 1, 1, 4, [255, 255, 255, 255], left, 0);
}
