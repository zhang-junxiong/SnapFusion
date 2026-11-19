using SnapFusion.Recording.Journal;

namespace SnapFusion.Tests.Unit;

public sealed partial class RecordingJournalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AbandonedExportCleanupPreservesConfirmedFramesAndOtherFiles(bool recover)
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Stop(1_000_000); writer.Dispose();
        string temporary = CreateExportTemporary(writer);
        string[] protectedNames = ["recording.gif", "recording.mp4", "unknown.encoding.tmp",
            Guid.NewGuid().ToString("D") + ".encoding.tmp", "ABCDEF0123456789ABCDEF0123456789.encoding.tmp",
            Guid.Empty.ToString("N") + ".encoding.tmp", Guid.NewGuid().ToString("N") + ".tmp"];
        foreach (string name in protectedNames) File.WriteAllBytes(Path.Combine(writer.JobDirectory, name), Png);
        byte[] manifest = File.ReadAllBytes(ManifestPath(writer));
        if (recover) Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
        else Assert.False(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Active);
        Assert.False(File.Exists(temporary));
        Assert.Equal(manifest, File.ReadAllBytes(ManifestPath(writer)));
        Assert.Equal(Png, File.ReadAllBytes(FramePath(writer, 0)));
        foreach (string name in protectedNames) Assert.Equal(Png, File.ReadAllBytes(Path.Combine(writer.JobDirectory, name)));
    }

    [Fact]
    public void ActiveLeaseProtectsExportAndReleasedLeaseAllowsCleanup()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); string temporary = CreateExportTemporary(writer);
        Assert.True(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Active);
        Assert.True(File.Exists(temporary)); writer.Dispose();
        Assert.False(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Active);
        Assert.False(File.Exists(temporary));
        using (var frames = RecordingJournal.OpenRecoverableFrames(root, writer.Id, cancellationToken: Token))
        {
            temporary = CreateExportTemporary(writer);
            Assert.True(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Active);
            Assert.True(File.Exists(temporary)); Assert.Equal(Png, frames.ReadPng(0, Token));
        }
        RecordingJournal.ListJobs(root, cancellationToken: Token); Assert.False(File.Exists(temporary));
    }

    [Fact]
    public void LockedAbandonedExportDoesNotBlockRecoveryAndRetriesLater()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Dispose(); string temporary = CreateExportTemporary(writer);
        using (var held = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token));
            Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
            Assert.True(File.Exists(temporary));
        }
        RecordingJournal.ListJobs(root, cancellationToken: Token); Assert.False(File.Exists(temporary));
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData(".owner")]
    [InlineData(".discarded")]
    public void UntrustedOrDiscardedJobNeverCleansExport(string invalidFile)
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Dispose(); string temporary = CreateExportTemporary(writer);
        File.WriteAllText(Path.Combine(writer.JobDirectory, invalidFile), "invalid");
        RecordingJournal.ListJobs(root, cancellationToken: Token);
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
        Assert.True(File.Exists(temporary)); Assert.Equal(Png, File.ReadAllBytes(FramePath(writer, 0)));
    }

    [Fact]
    public async Task ExportNamedDirectoryLinkAndItsTargetRemainUntouched()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Dispose();
        string target = Root(); Directory.CreateDirectory(target);
        string sentinel = Path.Combine(target, "keep.txt"); File.WriteAllText(sentinel, "SYNTHETIC_SENTINEL");
        string link = Path.Combine(writer.JobDirectory, Guid.NewGuid().ToString("N") + ".encoding.tmp");
        await CreateDirectoryLink(link, target);
        try
        {
            string temporary = CreateExportTemporary(writer);
            RecordingJournal.ListJobs(root, cancellationToken: Token);
            Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
            Assert.False(File.Exists(temporary));
            Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
            Assert.Equal("SYNTHETIC_SENTINEL", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void ExportCleanupIsBoundedAndRefreshMakesFurtherProgress()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Dispose();
        for (int i = 0; i < 40; i++) CreateExportTemporary(writer);
        RecordingJournal.ListJobs(root, cancellationToken: Token);
        int remaining = Directory.GetFiles(writer.JobDirectory, "*.encoding.tmp").Length;
        Assert.InRange(remaining, 1, 39);
        for (int i = 0; i < 40 && remaining > 0; i++)
        {
            RecordingJournal.ListJobs(root, cancellationToken: Token);
            int next = Directory.GetFiles(writer.JobDirectory, "*.encoding.tmp").Length;
            Assert.True(next < remaining); remaining = next;
        }
        Assert.Equal(0, remaining); Assert.Equal(Png, File.ReadAllBytes(FramePath(writer, 0)));
    }

    [Fact]
    public void CanceledRefreshDoesNotRemoveAbandonedExport()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); writer.Dispose(); string temporary = CreateExportTemporary(writer);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => RecordingJournal.ListJobs(root, cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: canceled.Token));
        Assert.True(File.Exists(temporary));
    }

    private static string CreateExportTemporary(RecordingJournal writer)
    {
        string path = Path.Combine(writer.JobDirectory, Guid.NewGuid().ToString("N") + ".encoding.tmp");
        File.WriteAllBytes(path, [1, 2, 3]); return path;
    }
}
