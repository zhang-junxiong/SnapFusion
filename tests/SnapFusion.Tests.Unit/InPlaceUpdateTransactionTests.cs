using SnapFusion.UpdateHelper;

namespace SnapFusion.Tests.Unit;

public sealed class InPlaceUpdateTransactionTests : IDisposable
{
    private readonly string target = Directory.CreateTempSubdirectory("SnapFusion-transaction-").FullName;
    private string CreateStaging()
    {
        string path = Path.Combine(target, ".snapfusion-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, "payload"));
        return path;
    }
    private static void Write(string directory, string name, string contents)
    {
        string file = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
    }
    private string Read(string name) => File.ReadAllText(Path.Combine(target, name));
    public void Dispose() => Directory.Delete(target, true);

    [Fact]
    public void CommitKeepsChangedAndAddedFilesAndLeavesUserDataAlone()
    {
        string staging = CreateStaging(), payload = Path.Combine(staging, "payload");
        Write(target, "main.exe", "old");
        Write(target, "untouched.dll", "same");
        Write(target, "notes.txt", "mine");
        Write(payload, "main.exe", "new");
        Write(payload, "untouched.dll", "same");
        Write(payload, "worker/new.dll", "added");
        UpdateTransaction.Apply(target, staging);
        UpdateTransaction.Commit(target, staging);
        UpdateTransaction.RecoverPending(target, CreateStaging());
        Assert.Equal("new", Read("main.exe"));
        Assert.Equal("added", Read("worker/new.dll"));
        Assert.Equal("mine", Read("notes.txt"));
        Assert.False(File.Exists(Path.Combine(staging, "backup", "untouched.dll")));
    }

    [Fact]
    public void NextUpdaterRecoversAnInterruptedTransactionAndCanRetry()
    {
        string staging = CreateStaging(), payload = Path.Combine(staging, "payload");
        Write(target, "app.dll", "old");
        Write(payload, "app.dll", "new");
        Write(payload, "added.dll", "created");
        UpdateTransaction.Apply(target, staging);
        string retry = CreateStaging();
        UpdateTransaction.RecoverPending(target, retry);
        UpdateTransaction.RecoverPending(target, retry);
        Assert.Equal("old", Read("app.dll"));
        Assert.False(File.Exists(Path.Combine(target, "added.dll")));
        Write(Path.Combine(retry, "payload"), "app.dll", "retry");
        UpdateTransaction.Apply(target, retry);
        UpdateTransaction.Commit(target, retry);
        Assert.Equal("retry", Read("app.dll"));
    }

    [Fact]
    public void LateFileLockRestoresAllEarlierReplacements()
    {
        if (!OperatingSystem.IsWindows()) return;
        string staging = CreateStaging(), payload = Path.Combine(staging, "payload");
        Write(target, "a.dll", "old");
        Write(payload, "a.dll", "new");
        Write(payload, "b.dll", "new only");
        Write(target, "z.dll", "locked");
        Write(payload, "z.dll", "new");
        using (File.Open(Path.Combine(target, "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => UpdateTransaction.Apply(target, staging));
        Assert.Equal("old", Read("a.dll"));
        Assert.False(File.Exists(Path.Combine(target, "b.dll")));
        Assert.Equal("locked", Read("z.dll"));
        Assert.False(File.Exists(Path.Combine(staging, "transaction.pending")));
    }

    [Fact]
    public void AUserChangeAfterReplacementIsPreservedAndRecoveryRemainsRetryable()
    {
        string staging = CreateStaging();
        Write(target, "changed.txt", "old");
        Write(Path.Combine(staging, "payload"), "changed.txt", "updated");
        UpdateTransaction.Apply(target, staging);
        Write(target, "changed.txt", "my later edit");
        Assert.Throws<IOException>(() => UpdateTransaction.Rollback(target, staging));
        Assert.Equal("my later edit", Read("changed.txt"));
        Assert.True(File.Exists(Path.Combine(staging, "transaction.pending")));
        Write(target, "changed.txt", "updated");
        UpdateTransaction.Rollback(target, staging);
        Assert.Equal("old", Read("changed.txt"));
    }
}