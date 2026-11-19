using System.Buffers.Binary;
using System.Security.Cryptography;
using SnapFusion.History;

namespace SnapFusion.Tests.Unit;

public sealed partial class HistoryRepositoryTests
{
    private static HistoryEntry SaveEditable(HistoryRepository repository, Guid? id = null, byte source = 20, DateTimeOffset? capturedAt = null) =>
        repository.Save(Png(210), new HistoryMetadata(Id: id, CapturedAtUtc: capturedAt), TestContext.Current.CancellationToken,
            new(Png(source), "{\"note\":\"可编辑\"}"));
    private static string EditablePath(StoreDirectory directory, Guid id) =>
        System.IO.Path.Combine(directory.Path, "editables", id.ToString("N") + ".edit");

    [Fact]
    public void EditableRoundTripPreservesSeparateOriginalAndCompositionAcrossReopen()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = SaveEditable(repository).Id;
        using HistoryRepository reopened = new(directory.Path);
        Assert.True(Assert.Single(reopened.List()).HasEditableData);
        var data = reopened.ReadEditable(id, TestContext.Current.CancellationToken)!;
        Assert.Equal(Png(20), data.OriginalPng); Assert.Contains("可编辑", data.AnnotationsJson);
        Assert.Equal(Png(210), ReadPng(reopened, id));
        Assert.Equal(3, ReadManifest(directory, id)["version"]!.GetValue<int>());
    }

    [Fact]
    public void DefaultSaveReclaimsEditableSourceWithoutChangingExternalOutput()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path))
        {
            id = SaveEditable(repository).Id;
            Assert.False(Save(repository, Png(211), new HistoryMetadata(id)).HasEditableData);
            Assert.Null(repository.ReadEditable(id, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(EditablePath(directory, id)));
        }
        using HistoryRepository reopened = new(directory.Path);
        Assert.Equal(Png(211), ReadPng(reopened, id)); Assert.False(reopened.Get(id)!.HasEditableData);
        Assert.Null(ReadManifest(directory, id)["editableBytes"]);
        Assert.Null(ReadManifest(directory, id)["editableSha256"]);
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InterruptedEditableReplacementNeverReopensMixedVersions(int stage)
    {
        using StoreDirectory directory = new(); using StoreDirectory replacement = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = SaveEditable(repository).Id;
        using (HistoryRepository repository = new(replacement.Path))
            repository.Save(Png(220), new HistoryMetadata(id), TestContext.Current.CancellationToken, new(Png(30), "{}"));
        File.Copy(ManifestPath(replacement, id), PendingPath(directory, id));
        if (stage >= 1) File.Copy(ImagePath(replacement, id), ImagePath(directory, id), true);
        if (stage >= 2) File.Copy(EditablePath(replacement, id), EditablePath(directory, id), true);
        using HistoryRepository repaired = new(directory.Path);
        if (stage == 2)
        {
            Assert.True(repaired.Get(id)!.HasEditableData); Assert.Equal(Png(220), ReadPng(repaired, id));
            Assert.Equal(Png(30), repaired.ReadEditable(id, TestContext.Current.CancellationToken)!.OriginalPng);
        }
        else
        {
            Assert.Null(repaired.Get(id)); Assert.False(File.Exists(ImagePath(directory, id)));
            Assert.False(File.Exists(EditablePath(directory, id)));
        }
        Assert.False(File.Exists(PendingPath(directory, id)));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
    }

    [Fact]
    public void InterruptedCompositionOnlyCommitAlsoReclaimsOldEditableSource()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = SaveEditable(repository).Id;
        var pending = ReadManifest(directory, id); pending["version"] = 2;
        pending.Remove("editableBytes"); pending.Remove("editableSha256");
        File.WriteAllText(PendingPath(directory, id), pending.ToJsonString());
        using HistoryRepository repaired = new(directory.Path);
        Assert.False(repaired.Get(id)!.HasEditableData); Assert.False(File.Exists(EditablePath(directory, id)));
        Assert.Equal(Png(210), ReadPng(repaired, id));
    }

    [Fact]
    public void EditableMetadataRemovalAndPermanentDeletionKeepTheirDistinctSemantics()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path))
        {
            id = SaveEditable(repository).Id;
            Assert.True(repository.UpdateMetadata(id, true, ["editable"]).HasEditableData);
            Assert.True(repository.RemoveFromHistory(id));
        }
        using HistoryRepository reopened = new(directory.Path);
        Assert.Empty(reopened.List()); Assert.True(Assert.Single(reopened.List(includeRemoved: true)).HasEditableData);
        Assert.Equal(Png(20), reopened.ReadEditable(id, TestContext.Current.CancellationToken)!.OriginalPng);
        Assert.True(reopened.DeletePermanently(id)); Assert.False(File.Exists(EditablePath(directory, id)));
        Repair(reopened); Assert.Empty(reopened.List(includeRemoved: true));
    }

    [Fact]
    public void EditableBytesCountTowardFavoritesAndEvictionCapacity()
    {
        using StoreDirectory directory = new(); using HistoryRepository repository = new(directory.Path);
        // Keep manifest timestamp length fixed; the one-byte allowance covers true -> false only.
        DateTimeOffset capturedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1);
        var saved = SaveEditable(repository, capturedAt: capturedAt); repository.UpdateMetadata(saved.Id, true, []);
        long used = ContentBytes(directory) + new FileInfo(EditablePath(directory, saved.Id)).Length;
        repository.SetCapacity(used + 1);
        Assert.Throws<HistoryCapacityException>(() => SaveEditable(repository, capturedAt: capturedAt));
        Assert.NotNull(repository.ReadEditable(saved.Id, TestContext.Current.CancellationToken));
        repository.UpdateMetadata(saved.Id, false, []);
        var next = SaveEditable(repository, capturedAt: capturedAt); Assert.Equal(next.Id, Assert.Single(repository.List()).Id);
        Assert.False(File.Exists(EditablePath(directory, saved.Id)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrCorruptEditableFileCannotBeRestoredAndDoesNotBreakHealthyRows(bool missing)
    {
        using StoreDirectory directory = new(); Guid id, healthy;
        using (HistoryRepository repository = new(directory.Path))
        { id = SaveEditable(repository).Id; healthy = Save(repository, Png(42)).Id; }
        if (missing) File.Delete(EditablePath(directory, id)); else File.WriteAllBytes(EditablePath(directory, id), [1, 2, 3]);
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(healthy, Assert.Single(repaired.List()).Id); Assert.False(File.Exists(EditablePath(directory, id)));
    }

    [Fact]
    public void EditablePayloadRejectsForgedLengthsEvenWhenChecksumMatches()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = SaveEditable(repository).Id;
        byte[] bytes = File.ReadAllBytes(EditablePath(directory, id));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), int.MaxValue);
        File.WriteAllBytes(EditablePath(directory, id), bytes);
        var manifest = ReadManifest(directory, id); manifest["editableSha256"] = Convert.ToHexString(SHA256.HashData(bytes));
        File.WriteAllText(ManifestPath(directory, id), manifest.ToJsonString());
        using HistoryRepository reopened = new(directory.Path);
        Assert.Throws<InvalidDataException>(() => reopened.ReadEditable(id, TestContext.Current.CancellationToken));
        Assert.Equal(Png(210), ReadPng(reopened, id));
    }

    [Fact]
    public void EditableInvalidInputAndCancellationLeaveNoSourceOrTemporaryFiles()
    {
        using StoreDirectory directory = new(); using HistoryRepository repository = new(directory.Path);
        Assert.Throws<InvalidDataException>(() => repository.Save(Png(1), cancellationToken: TestContext.Current.CancellationToken, editableData: new([1, 2], "{}")));
        Assert.Throws<InvalidDataException>(() => repository.Save(Png(1), cancellationToken: TestContext.Current.CancellationToken,
            editableData: new(Png(2), new string('x', EditableHistoryData.MaximumJsonBytes + 1))));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => repository.Save(Png(1), cancellationToken: cancellation.Token, editableData: new(Png(2), "{}")));
        Assert.Empty(repository.List()); Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "editables")));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void EditableTombstoneAndOrphanCleanupDoNotPreserveOriginalsInQuarantine()
    {
        using StoreDirectory directory = new(); Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = SaveEditable(repository).Id;
        var tombstone = ReadManifest(directory, id); tombstone["permanentDeletePending"] = true;
        File.WriteAllText(ManifestPath(directory, id), tombstone.ToJsonString());
        File.WriteAllBytes(EditablePath(directory, Guid.NewGuid()), [1, 2, 3]);
        using HistoryRepository repaired = new(directory.Path);
        Assert.Empty(repaired.List()); Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "editables")));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
    }
}
