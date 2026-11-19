using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SnapFusion.Recording.Journal;

namespace SnapFusion.Tests.Unit;

public sealed partial class RecordingJournalTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionRecordingJournalTests", Guid.NewGuid().ToString("N"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static byte[] Png => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAYAAACp8Z5+AAAAT0lEQVR4AQKMQVCQ4b+QoPx/YUG7/yKCsf8ZBIUY/wsJKfwXFrL/LyIU959BUJjpv5Cw4n9hYYf/IsLx/xkERZj/C4ko/RcWcfwvIpLwHwCvIhVBxjByEQAAAABJRU5ErkJggg==");

    [Fact]
    public void StopAndReopenPreserveExactPngAndActiveTimestamps()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4, nominalFps: 10);
        writer.AppendPng(Png, 0, Token); writer.AppendPng(Png, 1_000_000, Token); writer.Stop(3_000_000); writer.Dispose();
        using var frames = RecordingJournal.OpenRecoverableFrames(root, writer.Id, cancellationToken: Token);
        Assert.Equal(2, frames.Frames.Count); Assert.Equal(3_000_000, frames.Recovery.DurationTicks);
        Assert.Equal(1_000_000, frames.Frames[1].TimestampTicks); Assert.True(frames.Recovery.Stopped);
        Assert.Null(frames.Recovery.Warning); Assert.Equal(Png, frames.ReadPng(0, Token));
    }

    [Fact]
    public void PausedWallTimeNeverAppearsInActiveRecordingClock()
    {
        var time = new ManualTime(); var clock = new ActiveRecordingClock(time);
        clock.Resume(); time.Timestamp += 1_000_000; clock.Pause();
        time.Timestamp += 100_000_000; Assert.Equal(1_000_000, clock.Ticks);
        clock.Resume(); time.Timestamp += 2_000_000; clock.Pause(); Assert.Equal(3_000_000, clock.Ticks);
        Assert.False(clock.IsRunning); Assert.Throws<InvalidOperationException>(clock.Pause);
    }

    [Fact]
    public void LimitsCannotBeRaisedAndInvalidStartCreatesNoDirectory()
    {
        RecordingJournalLimits[] invalid = [new(MaxFrames: 18001), new(MaxPngBytes: 2L * 1024 * 1024 * 1024 + 1),
            new(MaxManifestBytes: 4 * 1024 * 1024 + 1), new(MaxDurationTicks: 600 * TimeSpan.TicksPerSecond + 1)];
        foreach (var limits in invalid)
        { string root = Root(); Assert.Throws<ArgumentOutOfRangeException>(() => RecordingJournal.Start(root, 4, 4, limits: limits)); Assert.False(Directory.Exists(root)); }
        string absent = Root(); Assert.Throws<ArgumentOutOfRangeException>(() => RecordingJournal.Start(absent, 4097, 4096)); Assert.False(Directory.Exists(absent));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FrameAndByteQuotasRejectBeforePublishingAnotherFrame(bool frameQuota)
    {
        string root = Root(); var limits = frameQuota ? new RecordingJournalLimits(MaxFrames: 2) : new(MaxPngBytes: Png.Length * 2);
        using var writer = RecordingJournal.Start(root, 4, 4, limits: limits);
        writer.AppendPng(Png, 0, Token); writer.AppendPng(Png, 1, Token);
        Assert.Throws<IOException>(() => writer.AppendPng(Png, 2, Token)); Assert.False(File.Exists(FramePath(writer, 2)));
        writer.Dispose(); Assert.Equal(2, RecordingJournal.Recover(root, writer.Id, limits, Token).Frames.Count);
    }

    [Fact]
    public void ManifestLimitAndCancellationDoNotCommitAnyPng()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4, limits: new(MaxManifestBytes: 256));
        Assert.Throws<IOException>(() => writer.AppendPng(Png, 0, Token)); Assert.False(File.Exists(FramePath(writer, 0)));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => writer.AppendPng(Png, 0, cancelled.Token));
        writer.Dispose(); Assert.Empty(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
    }

    [Fact]
    public void ActiveWriterAndEncodingReaderPreventDeletion()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token);
        Assert.Throws<IOException>(() => RecordingJournal.Delete(root, writer.Id));
        Assert.Throws<IOException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
        Assert.True(Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Active);
        Assert.Equal(Png.Length, Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).StoredBytes);
        writer.Dispose();
        using (var frames = RecordingJournal.OpenRecoverableFrames(root, writer.Id, cancellationToken: Token))
        { Assert.Throws<IOException>(() => RecordingJournal.Delete(root, writer.Id)); Assert.Equal(Png, frames.ReadPng(0, Token)); }
        RecordingJournal.Delete(root, writer.Id); Assert.False(Directory.Exists(writer.JobDirectory));
    }

    [Fact]
    public void LockedManifestLeavesOldConfirmedPrefixAndNoTemporaryFile()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token);
        using (var locked = new FileStream(ManifestPath(writer), FileMode.Open, FileAccess.Read, FileShare.None))
            AssertStorageFailure(() => writer.AppendPng(Png, 1, Token));
        Assert.Throws<InvalidOperationException>(() => writer.AppendPng(Png, 2, Token)); writer.Dispose();
        Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
        Assert.True(File.Exists(FramePath(writer, 1)));
        Assert.Empty(Directory.EnumerateFiles(writer.JobDirectory, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidMiddleFrameStopsRecoveryBeforeLaterValidFrames(bool missing)
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4);
        for (int index = 0; index < 3; index++) writer.AppendPng(Png, index, Token);
        writer.Stop(10); writer.Dispose();
        if (missing) File.Delete(FramePath(writer, 1)); else File.WriteAllBytes(FramePath(writer, 1), [1, 2, 3]);
        var recovered = RecordingJournal.Recover(root, writer.Id, cancellationToken: Token);
        Assert.Single(recovered.Frames); Assert.False(recovered.Stopped); Assert.Equal("INCOMPLETE_CONFIRMED_PREFIX", recovered.Warning);
    }

    [Fact]
    public void UnconfirmedPngAndPartialTemporaryFileAreNeverRecovered()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        File.WriteAllBytes(FramePath(writer, 1), Png); File.WriteAllBytes(FramePath(writer, 2) + ".partial.tmp", Png[..20]);
        Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    public void BadManifestCannotRecoverButOwnerStillAllowsExplicitDeletion(string content)
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        File.WriteAllText(ManifestPath(writer), content);
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
        Assert.Equal("INVALID_MANIFEST", Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token)).Warning);
        Assert.Equal(Png, File.ReadAllBytes(FramePath(writer, 0))); RecordingJournal.Delete(root, writer.Id); Assert.False(Directory.Exists(writer.JobDirectory));
    }

    [Theory]
    [InlineData("\"Version\":1")]
    [InlineData("\"ExternalPath\":\"../outside\"")]
    public void DuplicateOrUnknownManifestPropertiesAreRejected(string extraProperty)
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.Dispose();
        string json = File.ReadAllText(ManifestPath(writer)); File.WriteAllText(ManifestPath(writer), json[..^1] + "," + extraProperty + "}");
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
    }

    [Fact]
    public void FrameTraversalIsRejectedWithoutTouchingOutsideSentinel()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        string sentinel = Path.Combine(directory, "outside.txt"); File.WriteAllText(sentinel, "SYNTHETIC_SENTINEL");
        EditManifest(writer, value => value["Frames"]![0]!["File"] = "../../outside.txt");
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
        RecordingJournal.Delete(root, writer.Id); Assert.Equal("SYNTHETIC_SENTINEL", File.ReadAllText(sentinel));
    }

    [Fact]
    public void CopiedJobUnderForeignRootCannotRecoverOrBeDeleted()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        string foreign = Root(); string copy = Path.Combine(foreign, writer.Id.ToString("N")); CopyDirectory(writer.JobDirectory, copy);
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(foreign, writer.Id, cancellationToken: Token));
        Assert.Throws<InvalidDataException>(() => RecordingJournal.Delete(foreign, writer.Id));
        Assert.Empty(RecordingJournal.ListJobs(foreign, cancellationToken: Token)); Assert.True(File.Exists(Path.Combine(copy, "frames", "000000.png")));
        Assert.Single(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
    }

    [Fact]
    public void CancelOnlyDeletesOwnJobAndNeverTheExplicitOutputOrNeighbor()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); using var neighbor = RecordingJournal.Start(root, 4, 4);
        writer.AppendPng(Png, 0, Token); neighbor.AppendPng(Png, 0, Token);
        string export = Path.Combine(directory, "explicit-output.png"); File.WriteAllBytes(export, Png);
        File.WriteAllBytes(Path.Combine(writer.JobDirectory, Guid.NewGuid().ToString("N") + ".encoding.tmp"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(writer.JobDirectory, "recording.gif"), [1, 2, 3]);
        writer.Cancel(); Assert.False(Directory.Exists(writer.JobDirectory)); Assert.True(File.Exists(FramePath(neighbor, 0))); Assert.Equal(Png, File.ReadAllBytes(export));
    }

    [Fact]
    public void FailedCancelCleanupLeavesDiscardMarkerAndNeverOffersRecovery()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token);
        using (var locked = new FileStream(FramePath(writer, 0), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AssertStorageFailure(writer.Cancel);
            Assert.True(File.Exists(Path.Combine(writer.JobDirectory, ".discarded")));
            var pending = Assert.Single(RecordingJournal.ListJobs(root, cancellationToken: Token));
            Assert.Equal("DISCARD_INCOMPLETE", pending.Warning); Assert.Equal(0, pending.FrameCount);
            Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
        }
        RecordingJournal.Delete(root, writer.Id); Assert.False(Directory.Exists(writer.JobDirectory));
    }

    [Fact]
    public void ReadingFramesRevalidatesContentEvenWhenJobLeaseIsHeld()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        using var frames = RecordingJournal.OpenRecoverableFrames(root, writer.Id, cancellationToken: Token);
        byte[] changed = Png; changed[40] ^= 0x40; File.WriteAllBytes(frames.Frames[0].Path, changed);
        Assert.Throws<InvalidDataException>(() => frames.ReadPng(0, Token));
    }

    [Fact]
    public void MatchingHashDoesNotPermitBadPngCrc()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.AppendPng(Png, 0, Token); writer.Dispose();
        byte[] changed = Png; changed[40] ^= 0x40; File.WriteAllBytes(FramePath(writer, 0), changed);
        EditManifest(writer, value => value["Frames"]![0]!["Sha256"] = Convert.ToHexString(SHA256.HashData(changed)));
        Assert.Empty(RecordingJournal.Recover(root, writer.Id, cancellationToken: Token).Frames);
    }

    [Fact]
    public void NonMonotonicTimestampsAndOversizedDurationAreRejected()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4, limits: new(MaxDurationTicks: 100)); writer.AppendPng(Png, 0, Token);
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendPng(Png, 0, Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendPng(Png, 100, Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Stop(101)); writer.Stop(50);
    }

    [Fact]
    public async Task RealDirectoryLinkIsRejectedWithoutDeletingItsTarget()
    {
        string root = Root(); using var writer = RecordingJournal.Start(root, 4, 4); writer.Dispose();
        string target = Path.Combine(directory, "link-target"); Directory.CreateDirectory(target);
        string sentinel = Path.Combine(target, "keep.txt"); File.WriteAllText(sentinel, "SYNTHETIC_SENTINEL");
        string frames = Path.Combine(writer.JobDirectory, "frames"); Directory.Delete(frames);
        await CreateDirectoryLink(frames, target);
        try
        {
            Assert.Throws<InvalidDataException>(() => RecordingJournal.Recover(root, writer.Id, cancellationToken: Token));
            Assert.Throws<InvalidDataException>(() => RecordingJournal.Delete(root, writer.Id)); Assert.True(File.Exists(sentinel));
        }
        finally { Assert.True((File.GetAttributes(frames) & FileAttributes.ReparsePoint) != 0); Directory.Delete(frames); }
        RecordingJournal.Delete(root, writer.Id); Assert.True(File.Exists(sentinel));
    }

    private string Root() => Path.Combine(directory, Guid.NewGuid().ToString("N"));
    private static string FramePath(RecordingJournal writer, int index) => Path.Combine(writer.JobDirectory, "frames", $"{index:D6}.png");
    private static string ManifestPath(RecordingJournal writer) => Path.Combine(writer.JobDirectory, "manifest.json");
    private static void EditManifest(RecordingJournal writer, Action<JsonNode> edit)
    { JsonNode value = JsonNode.Parse(File.ReadAllText(ManifestPath(writer)))!; edit(value); File.WriteAllText(ManifestPath(writer), value.ToJsonString()); }
    private static void AssertStorageFailure(Action action)
    { Exception? error = Record.Exception(action); Assert.True(error is IOException or UnauthorizedAccessException, "Expected an actual storage failure."); }
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (string child in Directory.EnumerateDirectories(source)) CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
    }
    private static async Task CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(path, target); return; }
        string code = "$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path '" + path.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' | Out-Null";
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(code)));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not create own junction fixture.");
        await process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(15), Token);
        Assert.True(process.ExitCode == 0, await process.StandardError.ReadToEndAsync(Token));
    }
    private sealed class ManualTime : TimeProvider
    { public long Timestamp { get; set; } public override long TimestampFrequency => TimeSpan.TicksPerSecond; public override long GetTimestamp() => Timestamp; }
    public void Dispose()
    {
        string full = Path.GetFullPath(directory);
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionRecordingJournalTests")) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (!Directory.Exists(full)) return;
        RejectLinks(full); Directory.Delete(full, recursive: true);
    }
    private static void RejectLinks(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Unexpected test link.");
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Unexpected test link.");
            if (Directory.Exists(path)) RejectLinks(path);
        }
    }
}
