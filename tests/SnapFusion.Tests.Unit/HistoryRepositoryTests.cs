using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SnapFusion.History;

namespace SnapFusion.Tests.Unit;

public sealed partial class HistoryRepositoryTests
{
    [Fact]
    public void OldTruncatedIndexRemainsSearchableUntilReplacedAndNewTailIsSearchable()
    {
        using StoreDirectory directory = new();
        HistoryEntry entry;
        using (HistoryRepository repo = new(directory.Path))
        {
            entry = Save(repo, Png(21));
            Assert.True(repo.SaveOcr(entry.Id, entry.Sha256, "old-" + new string('x', 16380)));
        }
        using (var db = new SqliteConnection($"Data Source={Path.Combine(directory.Path, "history.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "ALTER TABLE capture_text DROP COLUMN coverage";
            command.ExecuteNonQuery();
        }
        using var reopened = new HistoryRepository(directory.Path);
        Assert.Single(reopened.List(10, 0, false, "old-", false, true));
        Assert.Equal(entry.Id, Assert.Single(reopened.PendingOcr()).Id);
        Assert.True(reopened.SaveOcr(entry.Id, entry.Sha256, new string('a', 17000)+"TAIL-9876"));
        Assert.Equal(entry.Id, Assert.Single(reopened.List(10, 0, false, "TAIL-9876", false, true)).Id);
        Assert.Empty(reopened.PendingOcr());
        Assert.Equal(HistoryTextState.Indexed, reopened.GetTextState(entry.Id));
        Assert.True(reopened.SaveOcr(entry.Id, entry.Sha256, new string('b', 140000)));
        Assert.Equal(HistoryTextState.Partial, reopened.GetTextState(entry.Id));
        Assert.True(reopened.SaveOcr(entry.Id, entry.Sha256, "", HistoryTextState.Failed));
        Assert.Single(reopened.PendingOcr());
        Assert.True(reopened.SaveOcr(entry.Id, entry.Sha256, ""));
        Assert.Empty(reopened.PendingOcr());
        Assert.Equal(HistoryTextState.Empty, reopened.GetTextState(entry.Id));
    }

    [Fact]
    public void SaveReopenAndReadUsesRealSqliteAndExactPngBytes()
    {
        using StoreDirectory directory = new();
        byte[] png = Png(10);
        HistoryEntry saved;
        using (HistoryRepository repository = new(directory.Path))
        {
            saved = Save(repository, png, new HistoryMetadata(SourceKind: "clipboard", Tags: ["测试"]));
            Assert.Equal(2, saved.Width);
            Assert.Equal(1, saved.Height);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(png)), saved.Sha256);
            Assert.Equal(png, ReadPng(repository, saved.Id));
        }
        using (SqliteConnection database = new($"Data Source={System.IO.Path.Combine(directory.Path, "history.db")};Mode=ReadOnly;Pooling=False"))
        {
            database.Open();
            using SqliteCommand command = database.CreateCommand();
            command.CommandText = "SELECT count(*) FROM captures";
            Assert.Equal(1L, command.ExecuteScalar());
        }
        using HistoryRepository reopened = new(directory.Path);
        HistoryEntry result = Assert.Single(reopened.List());
        Assert.Equal(saved.Id, result.Id);
        Assert.Equal("clipboard", result.SourceKind);
        Assert.Equal(["测试"], result.Tags);
        Assert.Equal(png, ReadPng(reopened, saved.Id));
    }

    [Fact]
    public void OcrSearchUsesOnlyCurrentVisibleCompositionAndSurvivesRepair()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        var first = Save(repository, Png(10));
        Assert.Equal((first.Id, first.Sha256), Assert.Single(repository.PendingOcr()));
        Assert.True(repository.SaveOcr(first.Id, first.Sha256, "BIOS-ABC"));
        Assert.Empty(repository.List(query: "BIOS-ABC"));
        Assert.Equal(first.Id, Assert.Single(repository.List(50, 0, false, "bios-abc", false, true)).Id);
        Repair(repository);
        Assert.Empty(repository.PendingOcr());

        var replacement = Save(repository, Png(80), new HistoryMetadata(first.Id));
        Assert.False(repository.SaveOcr(first.Id, first.Sha256, "obsolete reply"));
        Assert.Empty(repository.List(50, 0, false, "BIOS-ABC", false, true));
        Assert.True(repository.SaveOcr(first.Id, replacement.Sha256, "REDACTED"));
        Assert.True(repository.RemoveFromHistory(first.Id));
        Assert.False(repository.SaveOcr(first.Id, replacement.Sha256, "late reply"));
        Assert.Empty(repository.List(50, 0, true, "REDACTED", false, true));
        Assert.True(repository.DeletePermanently(first.Id));
        Assert.Empty(repository.PendingOcr());

        var latest = Save(repository, Png(90));
        Assert.True(repository.SaveOcr(latest.Id, latest.Sha256, "local only"));
        repository.ClearOcr();
        Assert.Equal(latest.Id, Assert.Single(repository.PendingOcr()).Id);
        Assert.Empty(repository.List(50, 0, false, "local only", false, true));
    }

    [Fact]
    public void StableSessionReplacesOriginalWithoutBackupAndPreservesMetadata()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Guid id = Guid.NewGuid();
        DateTimeOffset captured = new(2026, 11, 7, 1, 2, 3, TimeSpan.Zero);
        HistoryEntry original = Save(repository, Png(10), new HistoryMetadata(id, "capture", true, ["retained"], captured));
        byte[] redacted = Png(200);
        HistoryEntry replacement = Save(repository, redacted, new HistoryMetadata(id, "file", false, ["ignored"]));
        Assert.Equal(id, Assert.Single(repository.List()).Id);
        Assert.Equal(original.CapturedAtUtc, replacement.CapturedAtUtc);
        Assert.Equal("capture", replacement.SourceKind);
        Assert.True(replacement.Favorite);
        Assert.Equal(original.Tags, replacement.Tags);
        Assert.Equal(redacted, ReadPng(repository, id));
        Assert.Single(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "images")));
        Assert.Single(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "manifests")));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void RemovedHistoryKeepsInternalImageButDoesNotReappearAfterRepairOrSave()
    {
        using StoreDirectory directory = new();
        Guid id;
        byte[] png = Png(10);
        using (HistoryRepository repository = new(directory.Path))
        {
            id = Save(repository, png).Id;
            Assert.True(repository.RemoveFromHistory(id));
            Assert.Empty(repository.List());
            Assert.NotNull(Assert.Single(repository.List(includeRemoved: true)).RemovedAtUtc);
            Assert.Equal(png, ReadPng(repository, id));
            Assert.Throws<InvalidOperationException>(() => Save(repository, Png(20), new HistoryMetadata(id)));
            Repair(repository);
            Assert.Empty(repository.List());
        }
        using HistoryRepository reopened = new(directory.Path);
        Assert.Empty(reopened.List());
        Assert.True(reopened.DeletePermanently(id));
        Assert.Null(reopened.Get(id));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "images")));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "manifests")));
        Repair(reopened);
        Assert.Empty(reopened.List(includeRemoved: true));
    }

    [Fact]
    public void PermanentDeletionNeverTouchesExternalExport()
    {
        using StoreDirectory directory = new();
        string exported = System.IO.Path.Combine(directory.Parent, "user-export.png");
        byte[] png = Png(30);
        File.WriteAllBytes(exported, png);
        using HistoryRepository repository = new(directory.Path);
        Guid id = Save(repository, png).Id;
        Assert.True(repository.DeletePermanently(id));
        Assert.Equal(png, File.ReadAllBytes(exported));
        Assert.False(repository.DeletePermanently(id));
    }

    [Fact]
    public void CorruptIndexIsQuarantinedAndRebuiltFromVerifiedSidecars()
    {
        using StoreDirectory directory = new();
        Guid id;
        byte[] png = Png(40);
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, png).Id;
        byte[] corrupt = "not a sqlite database"u8.ToArray();
        File.WriteAllBytes(System.IO.Path.Combine(directory.Path, "history.db"), corrupt);
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(id, Assert.Single(repaired.List()).Id);
        Assert.Equal(png, ReadPng(repaired, id));
        string savedCorruptIndex = Assert.Single(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine"), "*.history.db.quarantine"));
        Assert.Equal(corrupt, File.ReadAllBytes(savedCorruptIndex));
    }

    [Fact]
    public void CorruptImageAndUnboundedManifestAreIsolatedWithoutStoppingHealthyHistory()
    {
        using StoreDirectory directory = new();
        Guid corruptImage, corruptManifest, healthy;
        using (HistoryRepository repository = new(directory.Path))
        {
            corruptImage = Save(repository, Png(50)).Id;
            corruptManifest = Save(repository, Png(60)).Id;
            healthy = Save(repository, Png(70)).Id;
        }
        File.WriteAllBytes(ImagePath(directory, corruptImage), [1, 2, 3]);
        File.WriteAllText(ManifestPath(directory, corruptManifest), new string(' ', 17 * 1024));
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(healthy, Assert.Single(repaired.List()).Id);
        Assert.Null(repaired.Get(corruptImage));
        Assert.Null(repaired.Get(corruptManifest));
        Assert.Equal(4, Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")).Length);
    }

    [Fact]
    public void PendingReplacementWithOldImageDeletesOldPixelsInsteadOfRevivingThem()
    {
        using StoreDirectory directory = new();
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, Png(80)).Id;
        byte[] replacement = Png(90);
        JsonObject pending = ReadManifest(directory, id);
        pending["sha256"] = Convert.ToHexString(SHA256.HashData(replacement));
        pending["pngBytes"] = replacement.Length;
        File.WriteAllText(PendingPath(directory, id), pending.ToJsonString());
        using HistoryRepository repaired = new(directory.Path);
        Assert.Empty(repaired.List(includeRemoved: true));
        Assert.False(File.Exists(ImagePath(directory, id)));
        Assert.False(File.Exists(ManifestPath(directory, id)));
        Assert.False(File.Exists(PendingPath(directory, id)));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
    }

    [Fact]
    public void PendingReplacementWithNewImageFinishesManifestAfterInterruptedPublish()
    {
        using StoreDirectory directory = new();
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, Png(100)).Id;
        byte[] replacement = Png(110);
        JsonObject pending = ReadManifest(directory, id);
        pending["sha256"] = Convert.ToHexString(SHA256.HashData(replacement));
        pending["pngBytes"] = replacement.Length;
        File.WriteAllText(PendingPath(directory, id), pending.ToJsonString());
        File.WriteAllBytes(ImagePath(directory, id), replacement);
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(id, Assert.Single(repaired.List()).Id);
        Assert.Equal(replacement, ReadPng(repaired, id));
        Assert.False(File.Exists(PendingPath(directory, id)));
    }

    [Fact]
    public void PermanentDeletionTombstoneIsCompletedOnReopen()
    {
        using StoreDirectory directory = new();
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, Png(120)).Id;
        JsonObject tombstone = ReadManifest(directory, id);
        tombstone["permanentDeletePending"] = true;
        tombstone["removedAtUtc"] = DateTimeOffset.UtcNow.ToString("O");
        File.WriteAllText(ManifestPath(directory, id), tombstone.ToJsonString());
        using HistoryRepository repaired = new(directory.Path);
        Assert.Empty(repaired.List(includeRemoved: true));
        Assert.False(File.Exists(ImagePath(directory, id)));
        Assert.False(File.Exists(ManifestPath(directory, id)));
    }

    [Fact]
    public void CancelledOrInvalidSaveHasNoImageManifestOrTemporarySideEffects()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => repository.Save(Png(130), cancellationToken: cancellation.Token));
        byte[] corrupt = Png(130);
        corrupt[^6] ^= 1;
        Assert.Throws<InvalidDataException>(() => Save(repository, corrupt));
        Assert.Throws<ArgumentException>(() => Save(repository, Png(130), new HistoryMetadata(Guid.Empty)));
        Assert.Throws<ArgumentException>(() => Save(repository, Png(130), new HistoryMetadata(Tags: ["line\nbreak"])));
        Assert.Empty(repository.List());
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "images")));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "manifests")));
    }

    [Fact]
    public void CapacityEvictsOldestUnfavoritedImageAndPreservesFavorites()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        DateTimeOffset time = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Guid oldest = Save(repository, Png(140), new HistoryMetadata(CapturedAtUtc: time)).Id;
        Guid favorite = Save(repository, Png(150), new HistoryMetadata(Favorite: true, CapturedAtUtc: time.AddMinutes(1))).Id;
        long used = ContentBytes(directory);
        repository.SetCapacity(used + 100);
        Guid newest = Save(repository, Png(160), new HistoryMetadata(CapturedAtUtc: time.AddMinutes(2))).Id;
        Assert.Null(repository.Get(oldest));
        Assert.NotNull(repository.Get(favorite));
        Assert.NotNull(repository.Get(newest));
        Assert.Equal(2, repository.List().Count);
        Assert.True(ContentBytes(directory) <= used + 100);
        Repair(repository);
        Assert.Null(repository.Get(oldest));
    }

    [Fact]
    public void FullFavoriteCapacityRejectsNewSaveWithoutChangingExistingFiles()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Guid favorite = Save(repository, Png(170), new HistoryMetadata(Favorite: true)).Id;
        byte[] before = ReadPng(repository, favorite);
        long used = ContentBytes(directory);
        repository.SetCapacity(used);
        Assert.Throws<HistoryCapacityException>(() => Save(repository, Png(180)));
        Assert.Equal(before, ReadPng(repository, favorite));
        Assert.Equal(favorite, Assert.Single(repository.List()).Id);
        Assert.Equal(used, ContentBytes(directory));
    }

    [Fact]
    public void LockedManifestDuringReplacementNeverLeavesOldImageBackup()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Guid id = Save(repository, Png(190)).Id;
        byte[] replacement = Png(200);
        using (FileStream block = new(ManifestPath(directory, id), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? error = Record.Exception(() => Save(repository, replacement, new HistoryMetadata(id)));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        // The PNG replacement happened before the blocked manifest rename. Recovery must finish it.
        Repair(repository);
        Assert.Equal(replacement, ReadPng(repository, id));
        Assert.Single(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "images")));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
    }

    [Fact]
    public void LockedOldImageAfterReplacementIntentCannotBeReadFromTheSameRepository()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Guid id = Save(repository, Png(220)).Id;
        using (FileStream block = new(ImagePath(directory, id), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Exception? error = Record.Exception(() => Save(repository, Png(230), new HistoryMetadata(id)));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Null(repository.Get(id));
            Assert.Empty(repository.List(includeRemoved: true));
            Assert.Throws<KeyNotFoundException>(() => ReadPng(repository, id));
        }
        Assert.Null(repository.Get(id));
        Assert.Throws<KeyNotFoundException>(() => ReadPng(repository, id));
        Assert.True(File.Exists(PendingPath(directory, id)));
        Repair(repository);
        Assert.False(File.Exists(ImagePath(directory, id)));
        Assert.Empty(repository.List(includeRemoved: true));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
    }

    [Fact]
    public void DedicatedDirectoryAndSingleWriterBoundaryProtectUnrelatedData()
    {
        using StoreDirectory directory = new();
        Assert.Throws<ArgumentException>(() => new HistoryRepository("relative-history"));
        Assert.Throws<ArgumentException>(() => new HistoryRepository(System.IO.Path.GetPathRoot(directory.Path)!));
        Directory.CreateDirectory(directory.Path);
        string unrelated = System.IO.Path.Combine(directory.Path, "unrelated.txt");
        File.WriteAllText(unrelated, "keep me");
        Assert.Throws<IOException>(() => new HistoryRepository(directory.Path));
        Assert.Equal("keep me", File.ReadAllText(unrelated));
        File.Delete(unrelated);
        using HistoryRepository first = new(directory.Path);
        Assert.Throws<IOException>(() => new HistoryRepository(directory.Path));
        Assert.Empty(first.List());
    }

    [Fact]
    public void UnknownManifestPathFieldIsQuarantinedWithoutFollowingIt()
    {
        using StoreDirectory directory = new();
        string outside = System.IO.Path.Combine(directory.Parent, "keep.png");
        byte[] png = Png(210);
        File.WriteAllBytes(outside, png);
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, png).Id;
        JsonObject manifest = ReadManifest(directory, id);
        manifest["imagePath"] = outside;
        File.WriteAllText(ManifestPath(directory, id), manifest.ToJsonString());
        using HistoryRepository repaired = new(directory.Path);
        Assert.Empty(repaired.List());
        Assert.Equal(png, File.ReadAllBytes(outside));
    }

    [Fact]
    public void SearchCombinesLiteralTagsSourceFavoritesAndRemovalFilters()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Guid selected = Save(repository, Png(10), new HistoryMetadata(Favorite: true,
            Tags: ["项目规划", "100%", "Äpfel"], SourceApp: "Notepad.EXE")).Id;
        Save(repository, Png(20), new HistoryMetadata(SourceKind: "file", Tags: ["100x"], SourceApp: "EXCEL.EXE"));
        Guid removed = Save(repository, Png(30), new HistoryMetadata(Tags: ["Folder_One"])).Id;
        repository.RemoveFromHistory(removed);
        Assert.Equal(selected, Assert.Single(repository.List(query: "规划")).Id);
        Assert.Equal(selected, Assert.Single(repository.List(query: "notepad.exe")).Id);
        Assert.Equal(selected, Assert.Single(repository.List(query: "äPFEL")).Id);
        Assert.Equal(selected, Assert.Single(repository.List(query: "%")).Id);
        Assert.Empty(repository.List(query: "_"));
        Assert.Equal(removed, Assert.Single(repository.List(query: "_", includeRemoved: true)).Id);
        Assert.Equal(selected, Assert.Single(repository.List(favoritesOnly: true)).Id);
        Assert.Empty(repository.List(query: "excel", favoritesOnly: true));
        Assert.Empty(repository.List(query: "' OR 1=1 --"));
        Assert.Single(repository.List(query: "file"));
        Assert.Throws<ArgumentException>(() => repository.List(query: new string('a', 129)));
        Assert.Throws<ArgumentException>(() => repository.List(query: "bad\nquery"));
    }

    [Fact]
    public void SearchPaginationUsesTheFilteredSetAndStableOrder()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        DateTimeOffset time = new(2026, 11, 7, 0, 0, 0, TimeSpan.Zero);
        Guid first = Save(repository, Png(10), new HistoryMetadata(Tags: ["match"], CapturedAtUtc: time)).Id;
        Save(repository, Png(20), new HistoryMetadata(Tags: ["excluded"], CapturedAtUtc: time.AddMinutes(1)));
        Guid second = Save(repository, Png(30), new HistoryMetadata(Tags: ["match"], CapturedAtUtc: time.AddMinutes(2))).Id;
        Assert.Equal(second, Assert.Single(repository.List(1, 0, query: "match")).Id);
        Assert.Equal(first, Assert.Single(repository.List(1, 1, query: "match")).Id);
        Assert.Empty(repository.List(1, 2, query: "match"));
    }

    [Fact]
    public void TagsAndFavoritePersistAcrossReopenAndMetadataEditPreservesSource()
    {
        using StoreDirectory directory = new();
        Guid id;
        byte[] png = Png(50);
        using (HistoryRepository repository = new(directory.Path))
        {
            id = Save(repository, png, new HistoryMetadata(SourceApp: "editor.exe")).Id;
            string[] tags = ["设计", "评审"];
            HistoryEntry updated = repository.UpdateMetadata(id, true, tags);
            tags[0] = "caller changed";
            Assert.Equal("editor.exe", updated.SourceApp);
            Assert.Equal(["设计", "评审"], updated.Tags);
            Assert.Equal(png, ReadPng(repository, id));
        }
        using HistoryRepository reopened = new(directory.Path);
        HistoryEntry persisted = Assert.Single(reopened.List(query: "设计", favoritesOnly: true));
        Assert.Equal(id, persisted.Id);
        Assert.Equal("editor.exe", persisted.SourceApp);
        reopened.UpdateMetadata(id, false, []);
        Assert.Empty(reopened.List(query: "设计"));
        Assert.Empty(reopened.List(favoritesOnly: true));
        Assert.Equal(id, Assert.Single(reopened.List(query: "editor.exe")).Id);
    }

    [Fact]
    public void SourceDefaultsToNullAndLatestOutputCanClearItWithoutLosingUserMetadata()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        HistoryEntry original = Save(repository, Png(60));
        Assert.Null(original.SourceApp);
        repository.UpdateMetadata(original.Id, true, ["keep"]);
        HistoryEntry attributed = Save(repository, Png(70), new HistoryMetadata(original.Id, SourceApp: "capture.exe"));
        Assert.Equal("capture.exe", attributed.SourceApp);
        Assert.Equal(original.CapturedAtUtc, attributed.CapturedAtUtc);
        HistoryEntry privateOutput = Save(repository, Png(80), new HistoryMetadata(original.Id));
        Assert.Null(privateOutput.SourceApp);
        Assert.True(privateOutput.Favorite);
        Assert.Equal(["keep"], privateOutput.Tags);
        Assert.Empty(repository.List(query: "capture.exe"));
        Assert.Null(ReadManifest(directory, original.Id)["sourceApp"]);
    }

    [Theory]
    [InlineData("C:\\private\\secret.exe")]
    [InlineData("/tmp/editor.exe")]
    [InlineData("Untitled document - Notepad")]
    [InlineData("app.exe\n")]
    [InlineData(" notepad.exe")]
    [InlineData("cmd:stream.exe")]
    [InlineData("")]
    [InlineData("a.exe/child")]
    public void SourceRejectsPathsWindowTitlesAndInvalidNamesWithoutWriting(string sourceApp)
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Assert.Throws<ArgumentException>(() => Save(repository, Png(90), new HistoryMetadata(SourceApp: sourceApp)));
        Assert.Empty(repository.List());
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "images")));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "manifests")));
    }

    [Fact]
    public void SourceAndTagsEnforceTheirLengthBounds()
    {
        using StoreDirectory directory = new();
        using HistoryRepository repository = new(directory.Path);
        Assert.Throws<ArgumentException>(() => Save(repository, Png(90), new HistoryMetadata(SourceApp: new string('a', 125) + ".exe")));
        Guid id = Save(repository, Png(90), new HistoryMetadata(SourceApp: new string('a', 124) + ".exe")).Id;
        Assert.Throws<ArgumentException>(() => repository.UpdateMetadata(id, false, [new string('x', 65)]));
        Assert.Throws<ArgumentException>(() => repository.UpdateMetadata(id, false, Enumerable.Repeat("tag", 17).ToArray()));
        Assert.Empty(repository.Get(id)!.Tags);
    }

    [Fact]
    public void SchemaOneSidecarsAndSqliteIndexUpgradeWithoutRewritingImagesOrResurrectingRemovedItems()
    {
        using StoreDirectory directory = new();
        Guid visible, removed;
        byte[] png = Png(100);
        using (HistoryRepository repository = new(directory.Path))
        {
            visible = Save(repository, png, new HistoryMetadata(Favorite: true, Tags: ["legacy"])).Id;
            removed = Save(repository, Png(110)).Id;
            repository.RemoveFromHistory(removed);
        }
        foreach (Guid id in new[] { visible, removed })
        {
            JsonObject old = ReadManifest(directory, id);
            old["version"] = 1;
            old.Remove("sourceApp");
            File.WriteAllText(ManifestPath(directory, id), old.ToJsonString());
        }
        byte[] oldManifest = File.ReadAllBytes(ManifestPath(directory, visible));
        string databasePath = System.IO.Path.Combine(directory.Path, "history.db");
        using (SqliteConnection database = new($"Data Source={databasePath};Pooling=False"))
        {
            database.Open();
            using SqliteCommand command = database.CreateCommand();
            command.CommandText = """
                DROP TABLE captures;
                CREATE TABLE captures(id TEXT PRIMARY KEY NOT NULL, captured_at TEXT NOT NULL, width INTEGER NOT NULL,
                    height INTEGER NOT NULL, png_bytes INTEGER NOT NULL, source_kind TEXT NOT NULL,
                    favorite INTEGER NOT NULL, tags TEXT NOT NULL, sha256 TEXT NOT NULL, removed_at TEXT NULL);
                PRAGMA user_version=1;
                """;
            command.ExecuteNonQuery();
        }
        using HistoryRepository reopened = new(directory.Path);
        HistoryEntry entry = Assert.Single(reopened.List(query: "legacy", favoritesOnly: true));
        Assert.Equal(visible, entry.Id);
        Assert.Null(entry.SourceApp);
        Assert.NotNull(reopened.Get(removed)!.RemovedAtUtc);
        Assert.Single(reopened.List());
        Assert.Equal(png, ReadPng(reopened, visible));
        Assert.Equal(oldManifest, File.ReadAllBytes(ManifestPath(directory, visible)));
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine")));
        using SqliteConnection migrated = new($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        migrated.Open();
        using SqliteCommand schema = migrated.CreateCommand();
        schema.CommandText = "SELECT COUNT(*) FROM pragma_table_info('captures') WHERE name='source_app'";
        Assert.Equal(1L, schema.ExecuteScalar());
        schema.CommandText = "PRAGMA user_version";
        Assert.Equal(2L, schema.ExecuteScalar());
    }

    [Fact]
    public void RebuildRestoresSourceAndTagSearchFromSidecars()
    {
        using StoreDirectory directory = new();
        Guid id;
        using (HistoryRepository repository = new(directory.Path))
            id = Save(repository, Png(120), new HistoryMetadata(Favorite: true, Tags: ["recover"], SourceApp: "studio.exe")).Id;
        File.WriteAllText(System.IO.Path.Combine(directory.Path, "history.db"), "corrupt index");
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(id, Assert.Single(repaired.List(query: "studio.exe", favoritesOnly: true)).Id);
        Assert.Equal(id, Assert.Single(repaired.List(query: "recover")).Id);
        Assert.Equal("studio.exe", repaired.Get(id)!.SourceApp);
    }

    [Fact]
    public void StructurallyInvalidButReadableSqliteIndexIsRebuiltFromValidImages()
    {
        using StoreDirectory directory = new();
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, Png(120), new HistoryMetadata(Tags: ["intact"])).Id;
        string databasePath = System.IO.Path.Combine(directory.Path, "history.db");
        using (SqliteConnection database = new($"Data Source={databasePath};Pooling=False"))
        {
            database.Open();
            using SqliteCommand command = database.CreateCommand();
            command.CommandText = "DROP TABLE captures; CREATE TABLE captures(unexpected TEXT);";
            command.ExecuteNonQuery();
        }
        using HistoryRepository repaired = new(directory.Path);
        Assert.Equal(id, Assert.Single(repaired.List(query: "intact")).Id);
        Assert.Single(Directory.GetFiles(System.IO.Path.Combine(directory.Path, "quarantine"), "*.history.db.quarantine"));
    }

    [Fact]
    public void ManifestWithSourcePathIsIsolatedWithoutTouchingTheNamedExternalFile()
    {
        using StoreDirectory directory = new();
        string external = System.IO.Path.Combine(directory.Parent, "outside.exe");
        File.WriteAllText(external, "keep");
        Guid id;
        using (HistoryRepository repository = new(directory.Path)) id = Save(repository, Png(130)).Id;
        JsonObject manifest = ReadManifest(directory, id);
        manifest["sourceApp"] = external;
        File.WriteAllText(ManifestPath(directory, id), manifest.ToJsonString());
        using HistoryRepository repaired = new(directory.Path);
        Assert.Empty(repaired.List());
        Assert.Equal("keep", File.ReadAllText(external));
    }

    private static HistoryEntry Save(HistoryRepository repository, byte[] png, HistoryMetadata? metadata = null) =>
        repository.Save(png, metadata, TestContext.Current.CancellationToken);
    private static byte[] ReadPng(HistoryRepository repository, Guid id) =>
        repository.ReadPng(id, TestContext.Current.CancellationToken);
    private static HistoryRepairResult Repair(HistoryRepository repository) =>
        repository.Repair(TestContext.Current.CancellationToken);
    private static JsonObject ReadManifest(StoreDirectory directory, Guid id) =>
        JsonNode.Parse(File.ReadAllText(ManifestPath(directory, id)))!.AsObject();
    private static string ImagePath(StoreDirectory directory, Guid id) => System.IO.Path.Combine(directory.Path, "images", id.ToString("N") + ".png");
    private static string ManifestPath(StoreDirectory directory, Guid id) => System.IO.Path.Combine(directory.Path, "manifests", id.ToString("N") + ".json");
    private static string PendingPath(StoreDirectory directory, Guid id) => System.IO.Path.Combine(directory.Path, "manifests", id.ToString("N") + ".pending.json");
    private static long ContentBytes(StoreDirectory directory) => new[] { "images", "manifests", "quarantine" }
        .SelectMany(name => Directory.GetFiles(System.IO.Path.Combine(directory.Path, name)))
        .Sum(path => new FileInfo(path).Length);

    private static byte[] Png(byte value)
    {
        using MemoryStream image = new();
        image.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), 1);
        header[8] = 8;
        header[9] = 6;
        Chunk(image, "IHDR", header);
        using MemoryStream compressed = new();
        using (ZLibStream compressor = new(compressed, CompressionLevel.Optimal, true))
            compressor.Write([0, value, 20, 30, 255, 40, value, 60, 255]);
        Chunk(image, "IDAT", compressed.ToArray());
        Chunk(image, "IEND", []);
        return image.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(integer, (uint)data.Length);
        output.Write(integer);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        uint crc = uint.MaxValue;
        foreach (byte value in typeBytes.Concat(data))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
        }
        BinaryPrimitives.WriteUInt32BigEndian(integer, ~crc);
        output.Write(integer);
    }

    private sealed class StoreDirectory : IDisposable
    {
        internal string Parent { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapFusion-history-tests-" + Guid.NewGuid().ToString("N"));
        internal string Path => System.IO.Path.Combine(Parent, "store");
        internal StoreDirectory() => Directory.CreateDirectory(Parent);
        public void Dispose()
        {
            string resolved = System.IO.Path.GetFullPath(Parent);
            string temporaryRoot = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath())) + System.IO.Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase) ||
                !System.IO.Path.GetFileName(resolved).StartsWith("SnapFusion-history-tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("Test cleanup escaped its temporary directory.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }
}
