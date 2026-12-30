using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed class HistoryBatchRemovalTests
{
    [Theory]
    [InlineData("retry")]
    [InlineData("edit")]
    [InlineData("privacy")]
    [InlineData("delete")]
    public async Task OverflowRetryIsOnlyForTheLatestApprovedComposition(string action)
    {
        using var directory = new TestDirectory();
        await using var history = CreateService(directory);
        await history.ConfigureAsync(true, 128L * 1024 * 1024);
        var fixture = Fixture();
        Guid id = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;
        await history.ReadAsync(r =>
        {
            var entry = r.Save(ImageTransfer.EncodePng(fixture), new HistoryMetadata(Id: id));
            return r.SaveOcr(id, entry.Sha256, "before");
        }, ct);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = history.ReadAsync(_ => { entered.SetResult(); release.Wait(ct); return true; }, ct);
        try
        {
            await entered.Task.WaitAsync(ct);
            // The writer removes one item from the 12-slot queue before waiting on
            // storage. Wait for that in-flight write and fill the freed slot so the
            // overflow below cannot race the first dequeue.
            for (int i=0;i<12;i++) Assert.True(history.TryEnqueue(Guid.NewGuid(),fixture,"capture"));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            Guid last=Guid.NewGuid();
            while (!history.TryEnqueue(last,fixture,"capture"))
                await Task.Delay(5,timeout.Token);
            Assert.False(history.TryEnqueue(id, fixture, "capture", original: fixture, annotationsJson: "{}"));
            Assert.Equal((id, true), history.WriteIssue);
        }
        finally { release.Set(); await blocker; }
        await history.DrainAsync();
        if (action == "edit") history.InvalidatePending(id);
        if (action == "privacy") await history.ConfigureAsync(false, 128L * 1024 * 1024);
        if (action == "delete") await history.RemoveAsync(id, true, ct);
        Assert.Equal(action == "retry", history.RetryWrite());
        await history.DrainAsync();
        Assert.False(history.WriteIssue.CanRetry);
        if (action == "retry")
        {
            Assert.False((await history.ReadAsync(r => r.Get(id)!, ct)).HasEditableData);
            Assert.Empty(await history.ReadAsync(r => r.List(10, 0, false, "before", false, true), ct));
        }
        if (action == "delete") Assert.Null(await history.ReadAsync(r => r.Get(id), ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchRemovalDeduplicatesSelectionAndPreservesUnselectedHistoryAndExports(bool permanently)
    {
        using var directory = new TestDirectory();
        await using var service = CreateService(directory);
        byte[] png = ImageTransfer.EncodePng(Fixture());
        var entries = await service.ReadAsync(repository => new[]
        {
            repository.Save(png, new HistoryMetadata(Favorite: true), editableData: new(png, new AnnotationDocument(8, 8).ToJson())),
            repository.Save(png), repository.Save(png, new HistoryMetadata(Favorite: true))
        }, TestContext.Current.CancellationToken);
        string export = Path.Combine(directory.Path, "user-export.png");
        File.WriteAllBytes(export, png);
        Guid missing = Guid.NewGuid();

        var result = await service.RemoveManyAsync([entries[0].Id, entries[1].Id, entries[0].Id, missing], permanently,
            TestContext.Current.CancellationToken);

        Assert.Equal([entries[0].Id, entries[1].Id], result.RemovedIds);
        Assert.Equal([missing], result.MissingIds);
        Assert.Empty(result.FailedIds); Assert.False(result.Canceled);
        Assert.Equal(entries[2].Id, Assert.Single(await service.ReadAsync(repository => repository.List(), TestContext.Current.CancellationToken)).Id);
        var all = await service.ReadAsync(repository => repository.List(includeRemoved: true), TestContext.Current.CancellationToken);
        Assert.Equal(permanently ? 1 : 3, all.Count);
        Assert.Equal(png, File.ReadAllBytes(export));
        foreach (var entry in entries.Take(2))
        {
            Assert.Equal(!permanently, File.Exists(OwnedPath(directory, "images", entry.Id, ".png")));
            Assert.Equal(!permanently, File.Exists(OwnedPath(directory, "manifests", entry.Id, ".json")));
            if (!permanently) Assert.NotNull(all.Single(item => item.Id == entry.Id).RemovedAtUtc);
        }
        Assert.Equal(!permanently, File.Exists(OwnedPath(directory, "editables", entries[0].Id, ".edit")));
        Assert.True(Assert.Single(all, item => item.Id == entries[2].Id).Favorite);
    }

    [Fact]
    public async Task BatchRemovalContinuesAfterLockedImageAndRetriesItsTombstoneInTheSameRepository()
    {
        using var directory = new TestDirectory();
        await using var service = CreateService(directory);
        byte[] png = ImageTransfer.EncodePng(Fixture());
        var entries = await service.ReadAsync(repository => new[]
        {
            repository.Save(png, editableData: new(png, new AnnotationDocument(8, 8).ToJson())), repository.Save(png)
        }, TestContext.Current.CancellationToken);
        Guid locked = entries[0].Id;
        using (var block = new FileStream(OwnedPath(directory, "images", locked, ".png"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var first = await service.RemoveManyAsync([locked, entries[1].Id], true, TestContext.Current.CancellationToken);
            Assert.Equal([entries[1].Id], first.RemovedIds);
            Assert.Equal([locked], first.FailedIds);
            Assert.Empty(first.MissingIds); Assert.False(first.Canceled);
            Assert.Empty(await service.ReadAsync(repository => repository.List(includeRemoved: true), TestContext.Current.CancellationToken));
            Assert.True(File.Exists(OwnedPath(directory, "images", locked, ".png")));
            Assert.True(File.Exists(OwnedPath(directory, "editables", locked, ".edit")));
            Assert.True(File.Exists(OwnedPath(directory, "manifests", locked, ".json")));
        }

        var retry = await service.RemoveManyAsync([locked], true, TestContext.Current.CancellationToken);
        Assert.Equal([locked], retry.RemovedIds);
        Assert.Empty(retry.FailedIds); Assert.Empty(retry.MissingIds); Assert.False(retry.Canceled);
        Assert.False(File.Exists(OwnedPath(directory, "images", locked, ".png")));
        Assert.False(File.Exists(OwnedPath(directory, "editables", locked, ".edit")));
        Assert.False(File.Exists(OwnedPath(directory, "manifests", locked, ".json")));
        Assert.False(File.Exists(OwnedPath(directory, "manifests", locked, ".pending.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchRemovalInvalidatesAllOlderQueuedImages(bool permanently)
    {
        using var directory = new TestDirectory();
        await using var service = CreateService(directory);
        await service.ConfigureAsync(true, 8 * 1024 * 1024);
        var image = Fixture(); byte[] png = ImageTransfer.EncodePng(image);
        var ids = await service.ReadAsync(repository => new[] { repository.Save(png).Id, repository.Save(png).Id }, TestContext.Current.CancellationToken);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task blocker = service.ReadAsync(_ =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            return 0;
        }, TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            foreach (Guid id in ids) Assert.True(service.TryEnqueue(id, image, "capture"));
            Task<HistoryRemovalResult> removal = service.RemoveManyAsync(ids, permanently, TestContext.Current.CancellationToken);
            release.Set(); await blocker;
            var result = await removal; await service.DrainAsync();
            Assert.Equal(ids, result.RemovedIds); Assert.Empty(result.FailedIds);
            Assert.Empty(await service.ReadAsync(repository => repository.List(), TestContext.Current.CancellationToken));
            var all = await service.ReadAsync(repository => repository.List(includeRemoved: true), TestContext.Current.CancellationToken);
            Assert.Equal(permanently ? 0 : ids.Length, all.Count);
            Assert.All(all, entry => Assert.NotNull(entry.RemovedAtUtc));
        }
        finally { release.Set(); await blocker; }
    }

    [Fact]
    public async Task BatchRemovalCanceledWhileWaitingReturnsUnprocessedIdsWithoutDeleting()
    {
        using var directory = new TestDirectory();
        await using var service = CreateService(directory);
        byte[] png = ImageTransfer.EncodePng(Fixture());
        var id = await service.ReadAsync(repository => repository.Save(png).Id, TestContext.Current.CancellationToken);
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task blocker = service.ReadAsync(_ =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            return 0;
        }, TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Task<HistoryRemovalResult> removal = service.RemoveManyAsync([id], true, cancellation.Token);
            await cancellation.CancelAsync();
            var result = await removal.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(result.Canceled);
            Assert.Empty(result.RemovedIds); Assert.Empty(result.MissingIds); Assert.Empty(result.FailedIds);
        }
        finally { release.Set(); await blocker; }
        Assert.Equal(id, Assert.Single(await service.ReadAsync(repository => repository.List(), TestContext.Current.CancellationToken)).Id);
    }

    [Fact]
    public async Task BatchRemovalReportsEveryIdWhenStoreInitializationFails()
    {
        using var directory = new TestDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "history"), "not a history directory");
        await using var service = CreateService(directory);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        var result = await service.RemoveManyAsync(ids, true, TestContext.Current.CancellationToken);
        Assert.Equal(ids, result.FailedIds);
        Assert.Empty(result.RemovedIds); Assert.Empty(result.MissingIds); Assert.False(result.Canceled);
        Assert.Equal("not a history directory", File.ReadAllText(Path.Combine(directory.Path, "history")));
    }

    private static HistoryService CreateService(TestDirectory directory) => new(Path.Combine(directory.Path, "history"),
        new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs")), _ => { });

    private static string OwnedPath(TestDirectory directory, string folder, Guid id, string suffix) =>
        Path.Combine(directory.Path, "history", folder, id.ToString("N") + suffix);

    private static BitmapSource Fixture()
    {
        byte[] pixels = new byte[8 * 8 * 4];
        for (int index = 0; index < pixels.Length; index += 4) { pixels[index] = 127; pixels[index + 3] = 255; }
        var image = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null, pixels, 8 * 4);
        image.Freeze(); return image;
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapFusionHistoryBatch", Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
