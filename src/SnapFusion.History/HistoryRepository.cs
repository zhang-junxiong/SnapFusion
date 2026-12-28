using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace SnapFusion.History;

/// <summary>Single-process, serialized local storage. PNG/JSON are authoritative; SQLite is a rebuildable index.</summary>
public sealed class HistoryRepository : IHistoryRepository
{
    private const int MaximumManifestBytes = 16 * 1024;
    private const int MaximumRecords = 10_000;
    private const string MarkerName = ".snapfusion-history-v1";
    private const string MarkerContent = "SnapFusion history store v1\n";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };
    private readonly object gate = new();
    private readonly string root;
    private readonly string images;
    private readonly string manifests;
    private readonly string editables;
    private readonly string quarantine;
    private readonly string database;
    private readonly FileStream storeLock;
    private readonly Dictionary<Guid, StoreManifest> records = [];
    private SqliteConnection? connection;
    private long capacity;
    private bool disposed;

    public HistoryRepository(string rootDirectory, long capacityBytes = 2L * 1024 * 1024 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ValidateCapacity(capacityBytes);
        if (!Path.IsPathFullyQualified(rootDirectory)) throw new ArgumentException("An absolute history directory is required.", nameof(rootDirectory));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        if (string.Equals(root, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A dedicated history directory is required.", nameof(rootDirectory));
        EnsureSafeAncestors(root);
        if (File.Exists(root)) throw new IOException("History directory is a file.");
        string marker = Path.Combine(root, MarkerName);
        if (Directory.Exists(root) && !File.Exists(marker) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("The history directory is not an initialized SnapFusion store.");
        Directory.CreateDirectory(root);
        CheckSafePath(marker);
        if (!File.Exists(marker)) File.WriteAllText(marker, MarkerContent, StrictUtf8);
        if (new FileInfo(marker).Length > 100 || File.ReadAllText(marker, StrictUtf8) != MarkerContent)
            throw new InvalidDataException("Invalid history store marker.");
        images = EnsureSubdirectory("images");
        manifests = EnsureSubdirectory("manifests");
        editables = EnsureSubdirectory("editables");
        quarantine = EnsureSubdirectory("quarantine");
        database = Path.Combine(root, "history.db");
        string lockPath = Path.Combine(root, "store.lock");
        CheckSafePath(lockPath);
        storeLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        capacity = capacityBytes;
        try { Repair(); }
        catch { connection?.Dispose(); storeLock.Dispose(); throw; }
    }

    public void SetCapacity(long capacityBytes)
    {
        ValidateCapacity(capacityBytes);
        lock (gate) { ThrowIfDisposed(); capacity = capacityBytes; }
    }

    public HistoryEntry Save(byte[] composedPng, HistoryMetadata? metadata = null,
        CancellationToken cancellationToken = default, EditableHistoryData? editableData = null)
    {
        ArgumentNullException.ThrowIfNull(composedPng);
        if (composedPng.Length > PngValidation.MaximumEncodedBytes) throw new InvalidDataException("PNG image exceeds the history limit.");
        cancellationToken.ThrowIfCancellationRequested();
        byte[] png = (byte[])composedPng.Clone();
        (int width, int height) = PngValidation.Validate(png);
        string sha256 = Convert.ToHexString(SHA256.HashData(png));
        byte[]? editable = editableData?.Encode();
        metadata ??= new HistoryMetadata();
        Guid id = metadata.Id ?? Guid.NewGuid();
        ValidateId(id);
        string[] tags = ValidateTags(metadata.Tags ?? []);
        ValidateSource(metadata.SourceKind);
        ValidateSourceApp(metadata.SourceApp);
        lock (gate)
        {
            ThrowIfDisposed();
            records.TryGetValue(id, out StoreManifest? previous);
            if (previous?.RemovedAtUtc is not null) throw new InvalidOperationException("A removed capture session cannot be restored by saving again.");
            if (previous is null && records.Count >= MaximumRecords) throw new HistoryCapacityException("History record count limit reached.");
            StoreManifest next = new(editable is null ? 2 : 3, id, previous?.CapturedAtUtc ?? (metadata.CapturedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
                width, height, png.LongLength, previous?.SourceKind ?? metadata.SourceKind,
                previous?.Favorite ?? metadata.Favorite, previous?.Tags ?? tags, sha256, null,
                SourceApp: metadata.SourceApp, EditableBytes: editable?.LongLength ?? 0,
                EditableSha256: editable is null ? null : Convert.ToHexString(SHA256.HashData(editable)));
            ValidateManifest(next, id);
            byte[] json = Serialize(next);
            List<Guid> evictions = PlanEvictions(id, png.LongLength + json.LongLength + (editable?.LongLength ?? 0));
            string imagePath = ImagePath(id), pendingPath = PendingPath(id);
            string temporaryImage = imagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string temporaryEditable = EditablePath(id) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool intentPublished = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteNewDurable(temporaryImage, png);
                if (editable is not null) WriteNewDurable(temporaryEditable, editable);
                cancellationToken.ThrowIfCancellationRequested();
                // Once this intent exists, recovery must never revive the previous unredacted image.
                WriteAtomic(pendingPath, json);
                intentPublished = true;
                // Revoke the older version immediately, including when an external file lock
                // prevents both replacement and recovery. Its pixels must not remain readable.
                records.Remove(id);
                DeleteRow(id);
                CheckSafePath(imagePath);
                File.Move(temporaryImage, imagePath, true);
                CheckSafePath(EditablePath(id));
                if (editable is null) DeleteOwnFileIfPresent(EditablePath(id));
                else File.Move(temporaryEditable, EditablePath(id), true);
                CheckSafePath(ManifestPath(id));
                File.Move(pendingPath, ManifestPath(id), true);
                records[id] = next;
                Upsert(next);
                try { foreach (Guid evicted in evictions) DeletePermanentlyCore(evicted); }
                catch
                {
                    // A failed reclaim must not silently keep this new item over the configured limit.
                    // The sidecar tombstone also makes an interrupted rollback finish on startup.
                    if (AccountedBytes() > capacity) DeletePermanentlyCore(id);
                    throw;
                }
                return ToEntry(next);
            }
            catch
            {
                if (intentPublished && File.Exists(pendingPath)) RecoverPending(id);
                throw;
            }
            finally { DeleteOwnFileIfPresent(temporaryImage); DeleteOwnFileIfPresent(temporaryEditable); }
        }
    }

    public IReadOnlyList<HistoryEntry> List(int limit = 200, int offset = 0, bool includeRemoved = false,
        string? query = null, bool favoritesOnly = false) => List(limit, offset, includeRemoved, query, favoritesOnly, false);

    public IReadOnlyList<HistoryEntry> List(int limit, int offset, bool includeRemoved,
        string? query, bool favoritesOnly, bool includeOcr)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        string search = ValidateQuery(query);
        lock (gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = Connection.CreateCommand();
            command.CommandText = """
                SELECT id FROM captures
                WHERE ($all=1 OR removed_at IS NULL) AND ($favorite=0 OR favorite=1)
                  AND ($query='' OR contains_fold(source_kind,$query) OR contains_fold(source_app,$query)
                    OR EXISTS(SELECT 1 FROM json_each(captures.tags) WHERE contains_fold(CAST(value AS TEXT),$query))
                    OR ($ocr=1 AND removed_at IS NULL AND EXISTS(SELECT 1 FROM capture_text t
                        WHERE t.id=captures.id AND t.sha256=captures.sha256 AND contains_fold(t.content,$query))))
                ORDER BY captured_at DESC,id DESC LIMIT $limit OFFSET $offset
                """;
            command.Parameters.AddWithValue("$ocr", includeOcr ? 1 : 0);
            command.Parameters.AddWithValue("$all", includeRemoved ? 1 : 0);
            command.Parameters.AddWithValue("$favorite", favoritesOnly ? 1 : 0);
            command.Parameters.AddWithValue("$query", search);
            command.Parameters.AddWithValue("$limit", limit);
            command.Parameters.AddWithValue("$offset", offset);
            using SqliteDataReader reader = command.ExecuteReader();
            List<HistoryEntry> result = [];
            while (reader.Read())
            {
                if (Guid.TryParseExact(reader.GetString(0), "N", out Guid id) && records.TryGetValue(id, out StoreManifest? manifest))
                    result.Add(ToEntry(manifest));
            }
            return result.AsReadOnly();
        }
    }

    public IReadOnlyList<(Guid Id, string Sha256)> PendingOcr()
    {
        lock (gate)
        {
            ThrowIfDisposed();
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT c.id, c.sha256 FROM captures c WHERE c.removed_at IS NULL AND
                  NOT EXISTS(SELECT 1 FROM capture_text t WHERE t.id=c.id AND t.sha256=c.sha256
                    AND t.coverage NOT IN (0,5))
                ORDER BY c.captured_at DESC, c.id DESC
                """;
            using var reader = command.ExecuteReader();
            List<(Guid, string)> pending = [];
            while (reader.Read()) pending.Add((Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1)));
            return pending;
        }
    }

    public HistoryTextState GetTextState(Guid id)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            var row = Find(id);
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT coverage FROM capture_text WHERE id=$id AND sha256=$sha";
            command.Parameters.AddWithValue("$id", id.ToString("N"));
            command.Parameters.AddWithValue("$sha", row.Sha256);
            return (HistoryTextState)Convert.ToInt32(command.ExecuteScalar());
        }
    }

    public bool SaveOcr(Guid id, string sha256, string text, HistoryTextState? unavailable = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (unavailable is not (null or HistoryTextState.TooLarge or HistoryTextState.Failed) ||
            (unavailable is not null && text.Length != 0)) throw new ArgumentException("Invalid OCR state.");
        lock (gate)
        {
            ThrowIfDisposed();
            if (!records.TryGetValue(id, out var current) || current.RemovedAtUtc is not null ||
                current.Sha256 != sha256) return false;
            using var command = Connection.CreateCommand();
            const int maxChars = 128 * 1024;
            var state = unavailable ?? (text.Length > maxChars ? HistoryTextState.Partial :
                text.Length == 0 ? HistoryTextState.Empty : HistoryTextState.Indexed);
            int length = Math.Min(text.Length, maxChars);
            if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
            command.CommandText = "INSERT OR REPLACE INTO capture_text(id,sha256,content,coverage) VALUES($id,$sha,$text,$state)";
            command.Parameters.AddWithValue("$id", id.ToString("N"));
            command.Parameters.AddWithValue("$sha", sha256);
            command.Parameters.AddWithValue("$text", text[..length]);
            command.Parameters.AddWithValue("$state", (int)state);
            command.ExecuteNonQuery();
            return true;
        }
    }

    public void ClearOcr()
    {
        lock (gate)
        {
            ThrowIfDisposed();
            using var command = Connection.CreateCommand();
            command.CommandText = "DELETE FROM capture_text";
            command.ExecuteNonQuery();
        }
    }

    public HistoryEntry? Get(Guid id)
    {
        ValidateId(id);
        lock (gate) { ThrowIfDisposed(); return records.TryGetValue(id, out StoreManifest? manifest) ? ToEntry(manifest) : null; }
    }

    public byte[] ReadPng(Guid id, CancellationToken cancellationToken = default)
    {
        ValidateId(id);
        lock (gate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            StoreManifest manifest = Find(id);
            byte[] bytes = ReadVerifiedPng(manifest);
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
    }

    public EditableHistoryData? ReadEditable(Guid id, CancellationToken cancellationToken = default)
    {
        ValidateId(id);
        lock (gate)
        {
            ThrowIfDisposed(); cancellationToken.ThrowIfCancellationRequested();
            byte[]? bytes = ReadVerifiedEditable(Find(id));
            var result = bytes is null ? null : EditableHistoryData.Decode(bytes);
            cancellationToken.ThrowIfCancellationRequested(); return result;
        }
    }

    public bool RemoveFromHistory(Guid id)
    {
        ValidateId(id);
        lock (gate)
        {
            ThrowIfDisposed();
            if (!records.TryGetValue(id, out StoreManifest? manifest)) return false;
            if (manifest.RemovedAtUtc is not null) return true;
            StoreManifest removed = manifest with { RemovedAtUtc = DateTimeOffset.UtcNow };
            WriteAtomic(ManifestPath(id), Serialize(removed));
            records[id] = removed;
            DeleteOcrRow(id);
            Upsert(removed);
            return true;
        }
    }

    public bool RestoreToList(Guid id)
    {
        ValidateId(id);
        lock (gate)
        {
            ThrowIfDisposed();
            if (!records.TryGetValue(id, out var item) || item.PermanentDeletePending) return false;
            if (item.RemovedAtUtc is null) return true;
            _ = ReadVerifiedPng(item);
            _ = ReadVerifiedEditable(item);
            var restored = item with { RemovedAtUtc = null };
            WriteAtomic(ManifestPath(id), Serialize(restored));
            records[id] = restored;
            Upsert(restored);
            return true;
        }
    }

    public bool DeletePermanently(Guid id)
    {
        ValidateId(id);
        lock (gate) { ThrowIfDisposed(); return DeletePermanentlyCore(id); }
    }

    public HistoryEntry UpdateMetadata(Guid id, bool favorite, IReadOnlyList<string> tags)
    {
        ValidateId(id);
        string[] normalizedTags = ValidateTags(tags);
        lock (gate)
        {
            ThrowIfDisposed();
            StoreManifest updated = Find(id) with { Favorite = favorite, Tags = normalizedTags };
            byte[] json = Serialize(updated);
            if (AccountedBytes() - ExistingFileLength(ManifestPath(id)) + json.Length > capacity)
                throw new HistoryCapacityException("Metadata update exceeds history capacity.");
            WriteAtomic(ManifestPath(id), json);
            records[id] = updated;
            Upsert(updated);
            return ToEntry(updated);
        }
    }

    public HistoryRepairResult Repair(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            connection?.Dispose();
            connection = null;
            bool corruptIndex = OpenIndex();
            records.Clear();
            int quarantined = 0, temporary = 0, deleted = 0;
            foreach (string path in EnumerateBounded(images).Concat(EnumerateBounded(manifests)).Concat(EnumerateBounded(editables)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsOwnedTemporary(path)) { DeleteOwnFileIfPresent(path); temporary++; }
            }
            foreach (string path in EnumerateBounded(manifests).Where(path => path.EndsWith(".pending.json", StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryFileId(path, ".pending.json", out Guid id)) { QuarantineFile(path); quarantined++; continue; }
                // A damaged intent cannot prove that the older image is safe to retain.
                try { RecoverPending(id); }
                catch (Exception error) when (error is InvalidDataException or DecoderFallbackException)
                {
                    DeleteOwnFileIfPresent(ImagePath(id));
                    DeleteOwnFileIfPresent(EditablePath(id));
                    DeleteOwnFileIfPresent(ManifestPath(id));
                    QuarantineFile(path);
                    quarantined++;
                }
            }
            foreach (string path in EnumerateBounded(manifests))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryFileId(path, ".json", out Guid id)) { QuarantineFile(path); quarantined++; continue; }
                try
                {
                    StoreManifest manifest = ReadManifest(path, id);
                    if (manifest.PermanentDeletePending)
                    {
                        DeleteRow(id);
                        DeleteOwnFileIfPresent(ImagePath(id));
                        DeleteOwnFileIfPresent(EditablePath(id));
                        DeleteOwnFileIfPresent(path);
                        deleted++;
                        continue;
                    }
                    _ = ReadVerifiedPng(manifest);
                    _ = ReadVerifiedEditable(manifest);
                    // The orphan pass below removes editable files for composition-only records.
                    records[id] = manifest;
                }
                catch (Exception error) when (error is InvalidDataException or JsonException or DecoderFallbackException or FileNotFoundException)
                {
                    QuarantineFile(path);
                    QuarantineFile(ImagePath(id));
                    DeleteOwnFileIfPresent(EditablePath(id));
                    quarantined++;
                }
            }
            foreach (string path in EnumerateBounded(images))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryFileId(path, ".png", out Guid id) || !records.ContainsKey(id)) { QuarantineFile(path); quarantined++; }
            }
            foreach (string path in EnumerateBounded(editables))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryFileId(path, ".edit", out Guid id) || !records.TryGetValue(id, out var item) || item.EditableBytes == 0)
                { DeleteOwnFileIfPresent(path); temporary++; }
            }
            using (SqliteTransaction transaction = Connection.BeginTransaction())
            {
                using SqliteCommand clear = Connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM captures";
                clear.ExecuteNonQuery();
                foreach (StoreManifest manifest in records.Values) Upsert(manifest, transaction);
                clear.CommandText = """
                    DELETE FROM capture_text WHERE NOT EXISTS
                      (SELECT 1 FROM captures c WHERE c.id=capture_text.id AND c.sha256=capture_text.sha256 AND c.removed_at IS NULL)
                    """;
                clear.ExecuteNonQuery();
                transaction.Commit();
            }
            return new HistoryRepairResult(records.Count, quarantined, temporary, deleted, corruptIndex);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            connection?.Dispose();
            connection = null;
            storeLock.Dispose();
            records.Clear();
        }
    }

    private bool OpenIndex()
    {
        bool rebuilt = false;
        try { OpenIndexCore(); }
        catch (SqliteException error) when (error.SqliteErrorCode is 11 or 26)
        {
            connection?.Dispose();
            connection = null;
            foreach (string path in new[] { database, database + "-wal", database + "-shm" }) QuarantineFile(path);
            rebuilt = true;
            OpenIndexCore();
        }
        return rebuilt;
    }

    private void OpenIndexCore()
    {
        CheckSafePath(database);
        CheckSafePath(database + "-wal");
        CheckSafePath(database + "-shm");
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 1
        }.ToString());
        connection.Open();
        connection.CreateFunction<string?, string, bool>("contains_fold",
            (value, search) => value?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false, isDeterministic: true);
        using SqliteCommand command = Connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            throw new SqliteException("History index failed its integrity check.", 11);
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            PRAGMA secure_delete=ON;
            CREATE TABLE IF NOT EXISTS capture_text(
                id TEXT PRIMARY KEY NOT NULL, sha256 TEXT NOT NULL, content TEXT NOT NULL, coverage INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS captures(
                id TEXT PRIMARY KEY NOT NULL, captured_at TEXT NOT NULL, width INTEGER NOT NULL,
                height INTEGER NOT NULL, png_bytes INTEGER NOT NULL, source_kind TEXT NOT NULL,
                favorite INTEGER NOT NULL, tags TEXT NOT NULL, sha256 TEXT NOT NULL, removed_at TEXT NULL,
                source_app TEXT NULL);
            """;
        command.ExecuteNonQuery();
        // Retain old search results while selectively re-indexing long or truncated images.
        // This additive column keeps the v2 captures schema and legacy inserts compatible.
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('capture_text') WHERE name='coverage'";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
        {
            command.CommandText = """
                ALTER TABLE capture_text ADD COLUMN coverage INTEGER NOT NULL DEFAULT 0;
                UPDATE capture_text SET coverage=CASE WHEN content='' THEN 2 ELSE 1 END
                WHERE length(content)<16384 AND id IN (
                  SELECT id FROM captures WHERE width<=16384 AND height<=16384 AND width*height<=16777216
                    AND (MAX(width,height)<=1920 OR MAX(width,height)<2*MIN(width,height)));
                """;
            command.ExecuteNonQuery();
        }
        command.CommandText = "SELECT name,pk FROM pragma_table_info('captures')";
        HashSet<string> columns = new(StringComparer.Ordinal);
        bool hasIdPrimaryKey = false;
        using (SqliteDataReader schema = command.ExecuteReader())
        {
            while (schema.Read())
            {
                string name = schema.GetString(0);
                columns.Add(name);
                if (name == "id" && schema.GetInt32(1) == 1) hasIdPrimaryKey = true;
            }
        }
        string[] required = ["id", "captured_at", "width", "height", "png_bytes", "source_kind", "favorite", "tags", "sha256", "removed_at"];
        if (!hasIdPrimaryKey || required.Any(name => !columns.Contains(name)))
            throw new SqliteException("History index schema is invalid and must be rebuilt.", 11);
        if (!columns.Contains("source_app"))
        {
            command.CommandText = "ALTER TABLE captures ADD COLUMN source_app TEXT NULL";
            command.ExecuteNonQuery();
        }
        command.CommandText = "CREATE INDEX IF NOT EXISTS ix_captures_date ON captures(captured_at DESC); PRAGMA user_version=2";
        command.ExecuteNonQuery();
    }

    private void Upsert(StoreManifest manifest, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO captures(id,captured_at,width,height,png_bytes,source_kind,favorite,tags,sha256,removed_at,source_app)
            VALUES($id,$captured,$width,$height,$bytes,$source,$favorite,$tags,$sha,$removed,$app)
            ON CONFLICT(id) DO UPDATE SET captured_at=excluded.captured_at,width=excluded.width,
                height=excluded.height,png_bytes=excluded.png_bytes,source_kind=excluded.source_kind,
                favorite=excluded.favorite,tags=excluded.tags,sha256=excluded.sha256,removed_at=excluded.removed_at,
                source_app=excluded.source_app;
            """;
        command.Parameters.AddWithValue("$id", manifest.Id.ToString("N"));
        command.Parameters.AddWithValue("$captured", manifest.CapturedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$width", manifest.Width);
        command.Parameters.AddWithValue("$height", manifest.Height);
        command.Parameters.AddWithValue("$bytes", manifest.PngBytes);
        command.Parameters.AddWithValue("$source", manifest.SourceKind);
        command.Parameters.AddWithValue("$app", (object?)manifest.SourceApp ?? DBNull.Value);
        command.Parameters.AddWithValue("$favorite", manifest.Favorite ? 1 : 0);
        command.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(manifest.Tags));
        command.Parameters.AddWithValue("$sha", manifest.Sha256);
        command.Parameters.AddWithValue("$removed", (object?)manifest.RemovedAtUtc?.ToString("O") ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private void DeleteOcrRow(Guid id)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = "DELETE FROM capture_text WHERE id=$id";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.ExecuteNonQuery();
    }

    private void DeleteRow(Guid id)
    {
        DeleteOcrRow(id);
        using SqliteCommand command = Connection.CreateCommand();
        command.CommandText = "DELETE FROM captures WHERE id=$id";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.ExecuteNonQuery();
    }

    private bool DeletePermanentlyCore(Guid id)
    {
        if (!records.TryGetValue(id, out StoreManifest? manifest))
        {
            // A previous attempt may have removed the index row before a file lock prevented cleanup.
            string path = ManifestPath(id);
            CheckSafePath(path);
            if (!File.Exists(path)) return false;
            manifest = ReadManifest(path, id);
            if (!manifest.PermanentDeletePending) return false;
        }
        if (!manifest.PermanentDeletePending)
        {
            StoreManifest tombstone = manifest with { PermanentDeletePending = true, RemovedAtUtc = manifest.RemovedAtUtc ?? DateTimeOffset.UtcNow };
            WriteAtomic(ManifestPath(id), Serialize(tombstone));
        }
        DeleteRow(id);
        records.Remove(id);
        DeleteOwnFileIfPresent(ImagePath(id));
        DeleteOwnFileIfPresent(EditablePath(id));
        DeleteOwnFileIfPresent(PendingPath(id));
        DeleteOwnFileIfPresent(ManifestPath(id));
        return true;
    }

    private void RecoverPending(Guid id)
    {
        string pending = PendingPath(id);
        StoreManifest next = ReadManifest(pending, id);
        bool matches = false;
        try { _ = ReadVerifiedPng(next); _ = ReadVerifiedEditable(next); matches = true; }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException) { }
        if (matches)
        {
            if (next.EditableBytes == 0) DeleteOwnFileIfPresent(EditablePath(id));
            CheckSafePath(ManifestPath(id));
            File.Move(pending, ManifestPath(id), true);
            records[id] = next;
            Upsert(next);
        }
        else
        {
            // Do not quarantine an older potentially unredacted image or leave it for index repair.
            DeleteRow(id);
            records.Remove(id);
            DeleteOwnFileIfPresent(ImagePath(id));
            DeleteOwnFileIfPresent(EditablePath(id));
            DeleteOwnFileIfPresent(ManifestPath(id));
            DeleteOwnFileIfPresent(pending);
        }
    }

    private List<Guid> PlanEvictions(Guid replaced, long incomingBytes)
    {
        long total = AccountedBytes() - ExistingFileLength(ImagePath(replaced)) - ExistingFileLength(ManifestPath(replaced)) - ExistingFileLength(EditablePath(replaced)) + incomingBytes;
        List<Guid> result = [];
        if (total <= capacity) return result;
        foreach (StoreManifest candidate in records.Values.Where(item => item.Id != replaced && !item.Favorite)
                     .OrderBy(item => item.RemovedAtUtc is null ? 1 : 0).ThenBy(item => item.CapturedAtUtc).ThenBy(item => item.Id))
        {
            if (total <= capacity) break;
            total -= ExistingFileLength(ImagePath(candidate.Id)) + ExistingFileLength(ManifestPath(candidate.Id)) + ExistingFileLength(EditablePath(candidate.Id));
            result.Add(candidate.Id);
        }
        if (total > capacity) throw new HistoryCapacityException("History capacity is exhausted; retained favorites or quarantined files prevent this save.");
        return result;
    }

    private long AccountedBytes()
    {
        long total = 0;
        foreach (string directory in new[] { images, manifests, quarantine, editables })
            foreach (var entry in EnumerateFiles(directory)) total = checked(total + entry.Length);
        return total;
    }

    private StoreManifest ReadManifest(string path, Guid expectedId)
    {
        byte[] json = ReadBounded(path, MaximumManifestBytes);
        if (json.Length < 2) throw new InvalidDataException("Invalid history manifest length.");
        StoreManifest manifest;
        try { manifest = JsonSerializer.Deserialize<StoreManifest>(StrictUtf8.GetString(json), JsonOptions) ?? throw new InvalidDataException("Missing history manifest."); }
        catch (JsonException error) { throw new InvalidDataException("Invalid history manifest.", error); }
        ValidateManifest(manifest, expectedId);
        return manifest;
    }

    private byte[] ReadVerifiedPng(StoreManifest manifest)
    {
        string path = ImagePath(manifest.Id);
        byte[] bytes = ReadBounded(path, PngValidation.MaximumEncodedBytes);
        if (bytes.LongLength != manifest.PngBytes || Convert.ToHexString(SHA256.HashData(bytes)) != manifest.Sha256)
            throw new InvalidDataException("History image checksum mismatch.");
        (int width, int height) = PngValidation.Validate(bytes);
        if (width != manifest.Width || height != manifest.Height) throw new InvalidDataException("History image dimensions mismatch.");
        return bytes;
    }

    private byte[]? ReadVerifiedEditable(StoreManifest manifest)
    {
        if (manifest.EditableBytes == 0) return null;
        string path = EditablePath(manifest.Id);
        byte[] bytes = ReadBounded(path, EditableHistoryData.MaximumEncodedBytes);
        if (bytes.LongLength != manifest.EditableBytes || Convert.ToHexString(SHA256.HashData(bytes)) != manifest.EditableSha256)
            throw new InvalidDataException("Editable history checksum mismatch.");
        return bytes;
    }

    private static void ValidateManifest(StoreManifest manifest, Guid expectedId)
    {
        if (manifest.Version is not (1 or 2 or 3) || manifest.Id != expectedId || expectedId == Guid.Empty ||
            manifest.CapturedAtUtc.Offset != TimeSpan.Zero || manifest.CapturedAtUtc == default ||
            manifest.RemovedAtUtc?.Offset is { } offset && offset != TimeSpan.Zero ||
            manifest.Width is < 1 or > 32768 || manifest.Height is < 1 or > 32768 ||
            (long)manifest.Width * manifest.Height > 64_000_000 ||
            manifest.PngBytes is < 45 or > PngValidation.MaximumEncodedBytes ||
            manifest.Sha256 is null || manifest.Sha256.Length != 64 ||
            !manifest.Sha256.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F'))
            throw new InvalidDataException("Invalid history manifest fields.");
        if (manifest.EditableBytes < 0 || manifest.EditableBytes > EditableHistoryData.MaximumEncodedBytes ||
            (manifest.EditableBytes == 0 ? manifest.EditableSha256 is not null :
                manifest.Version != 3 || manifest.EditableSha256 is null || manifest.EditableSha256.Length != 64 ||
                !manifest.EditableSha256.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')))
            throw new InvalidDataException("Invalid editable history manifest.");
        try { ValidateSource(manifest.SourceKind); ValidateSourceApp(manifest.SourceApp); _ = ValidateTags(manifest.Tags); }
        catch (ArgumentException error) { throw new InvalidDataException("Invalid history manifest metadata.", error); }
    }

    private static string[] ValidateTags(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count > 16) throw new ArgumentException("History supports at most 16 tags.", nameof(tags));
        string[] result = new string[tags.Count];
        for (int index = 0; index < tags.Count; index++)
        {
            string value = tags[index];
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Any(char.IsControl))
                throw new ArgumentException("Invalid history tag.", nameof(tags));
            try { _ = StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException error) { throw new ArgumentException("Invalid history tag encoding.", nameof(tags), error); }
            result[index] = value;
        }
        return result;
    }

    private static void ValidateSource(string source)
    {
        if (source is not ("capture" or "file" or "clipboard" or "other")) throw new ArgumentException("Unsupported history source kind.", nameof(source));
    }

    private static void ValidateSourceApp(string? sourceApp)
    {
        if (sourceApp is null) return;
        if (sourceApp.Length is < 5 or > 128 || !sourceApp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            sourceApp != sourceApp.Trim() || sourceApp.Any(character => char.IsControl(character) ||
                character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'))
            throw new ArgumentException("Source application must be an executable file name without a path or window title.", nameof(sourceApp));
        try { _ = StrictUtf8.GetByteCount(sourceApp); }
        catch (EncoderFallbackException error) { throw new ArgumentException("Invalid source application encoding.", nameof(sourceApp), error); }
    }

    private static string ValidateQuery(string? query)
    {
        if (query is null) return string.Empty;
        if (query.Length > 128 || query.Any(char.IsControl)) throw new ArgumentException("History search is limited to 128 text characters.", nameof(query));
        try { _ = StrictUtf8.GetByteCount(query); }
        catch (EncoderFallbackException error) { throw new ArgumentException("Invalid history search encoding.", nameof(query), error); }
        return query.Trim();
    }

    private static byte[] Serialize(StoreManifest manifest)
    {
        byte[] result = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        if (result.Length > MaximumManifestBytes) throw new InvalidDataException("History metadata is too large.");
        return result;
    }

    private void WriteAtomic(string path, byte[] bytes)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { WriteNewDurable(temporary, bytes); CheckSafePath(path); File.Move(temporary, path, true); }
        finally { DeleteOwnFileIfPresent(temporary); }
    }

    private void WriteNewDurable(string path, byte[] bytes)
    {
        CheckSafePath(path);
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private byte[] ReadBounded(string path, int maximumBytes)
    {
        CheckSafePath(path);
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > maximumBytes) throw new InvalidDataException("History file exceeds its size limit.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("History file changed while reading.");
        return bytes;
    }

    private string EnsureSubdirectory(string name)
    {
        string path = Path.Combine(root, name);
        EnsureSafeAncestors(path);
        Directory.CreateDirectory(path);
        return path;
    }

    private void CheckSafePath(string path)
    {
        if (!Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("History path escapes the controlled store.");
        EnsureSafeAncestors(path);
        if (Directory.Exists(path)) throw new IOException("Expected a history file, found a directory.");
    }

    private static void EnsureSafeAncestors(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("History storage cannot follow a reparse point.");
        }
    }

    private string[] EnumerateBounded(string directory) =>
        EnumerateFiles(directory).Select(file => file.FullName).ToArray();

    // Directory enumeration already supplies each child's attributes and length. Validate
    // the common ancestors once, without following links or issuing a stat per ancestor
    // per file. Opens and mutations still recheck the exact path via CheckSafePath.
    private static IEnumerable<FileInfo> EnumerateFiles(string directory)
    {
        EnsureSafeAncestors(directory);
        int count = 0;
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (++count > MaximumRecords * 3) throw new IOException("History directory exceeds its entry limit.");
            if (entry is not FileInfo file || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("History storage expects ordinary files only.");
            yield return file;
        }
    }

    private void QuarantineFile(string path)
    {
        CheckSafePath(path);
        if (!File.Exists(path)) return;
        string target = Path.Combine(quarantine, Guid.NewGuid().ToString("N") + "." + Path.GetFileName(path) + ".quarantine");
        CheckSafePath(target);
        File.Move(path, target);
    }

    private void DeleteOwnFileIfPresent(string path) { CheckSafePath(path); File.Delete(path); }
    private long ExistingFileLength(string path) { CheckSafePath(path); return File.Exists(path) ? new FileInfo(path).Length : 0; }
    private static bool TryFileId(string path, string suffix, out Guid id)
    {
        string name = Path.GetFileName(path);
        id = Guid.Empty;
        return name.Length == 32 + suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) &&
               Guid.TryParseExact(name[..32], "N", out id) && id != Guid.Empty && name[..32] == id.ToString("N");
    }
    private static bool IsOwnedTemporary(string path)
    {
        string name = Path.GetFileName(path);
        if (!name.EndsWith(".tmp", StringComparison.Ordinal)) return false;
        string[] pieces = name.Split('.');
        return pieces.Length is 4 or 5 && Guid.TryParseExact(pieces[0], "N", out _) &&
               Guid.TryParseExact(pieces[^2], "N", out _) && pieces[1] is "png" or "json" or "pending" or "edit";
    }
    private string EditablePath(Guid id) => Path.Combine(editables, id.ToString("N") + ".edit");
    private string ImagePath(Guid id) => Path.Combine(images, id.ToString("N") + ".png");
    private string ManifestPath(Guid id) => Path.Combine(manifests, id.ToString("N") + ".json");
    private string PendingPath(Guid id) => Path.Combine(manifests, id.ToString("N") + ".pending.json");
    private StoreManifest Find(Guid id) => records.TryGetValue(id, out StoreManifest? manifest) ? manifest : throw new KeyNotFoundException("History item was not found.");
    private static HistoryEntry ToEntry(StoreManifest manifest) => new(manifest.Id, manifest.CapturedAtUtc, manifest.Width,
        manifest.Height, manifest.PngBytes, manifest.SourceKind, manifest.Favorite, Array.AsReadOnly((string[])manifest.Tags.Clone()), manifest.Sha256, manifest.RemovedAtUtc, manifest.SourceApp, manifest.EditableBytes > 0);
    private SqliteConnection Connection => connection ?? throw new InvalidOperationException("History index is not open.");
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
    private static void ValidateId(Guid id) { if (id == Guid.Empty) throw new ArgumentException("An empty history ID is invalid.", nameof(id)); }
    private static void ValidateCapacity(long value) { if (value < 1) throw new ArgumentOutOfRangeException(nameof(value)); }

    private sealed record StoreManifest(int Version, Guid Id, DateTimeOffset CapturedAtUtc, int Width, int Height,
        long PngBytes, string SourceKind, bool Favorite, string[] Tags, string Sha256,
        DateTimeOffset? RemovedAtUtc, bool PermanentDeletePending = false, string? SourceApp = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long EditableBytes = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EditableSha256 = null);
}
