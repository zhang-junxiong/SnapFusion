using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFusion.Recording.Journal;

/// <summary>A single synchronous writer for one explicitly started, local recording job.</summary>
public sealed class RecordingJournal : IDisposable
{
    public const int MaxPixels = 16_777_216;
    public const int MaxFrameBytes = 64 * 1024 * 1024;
    private const string OwnerName = ".owner";
    private const string LeaseName = ".lease";
    private const string DiscardedName = ".discarded";
    private static readonly JsonSerializerOptions JsonOptions = new()
    { MaxDepth = 8, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly string root;
    private readonly RecordingJournalLimits limits;
    private readonly FileStream lease;
    private JournalManifest manifest;
    private bool failed;
    private bool disposed;

    private RecordingJournal(string root, string job, RecordingJournalLimits limits, FileStream lease, JournalManifest manifest)
    { this.root = root; JobDirectory = job; this.limits = limits; this.lease = lease; this.manifest = manifest; }
    public Guid Id => Guid.ParseExact(manifest.Id, "N");
    public string JobDirectory { get; }
    public int FrameCount => manifest.Frames.Length;

    public static RecordingJournal Start(string root, int width, int height, int nominalFps = 15, RecordingJournalLimits? limits = null)
    {
        limits ??= new(); limits.Validate(); ValidateDimensions(width, height);
        if (nominalFps is < 1 or > 30) throw new ArgumentOutOfRangeException(nameof(nominalFps));
        root = NormalizeRoot(root); EnsureNoReparse(root); Directory.CreateDirectory(root); EnsureNoReparse(root);
        Guid id = Guid.NewGuid(); string job = JobPath(root, id);
        if (Directory.Exists(job)) throw new IOException("RECORDING_ID_COLLISION");
        Directory.CreateDirectory(job); EnsureNoReparse(job);
        var lease = new FileStream(Path.Combine(job, LeaseName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var manifest = new JournalManifest(1, id.ToString("N"), DateTimeOffset.UtcNow, width, height, nominalFps, false, 0, []);
        var writer = new RecordingJournal(root, job, limits, lease, manifest);
        try
        {
            WriteAtomic(Path.Combine(job, OwnerName), OwnerBytes(root, id), false);
            Directory.CreateDirectory(Path.Combine(job, "frames"));
            writer.Commit(manifest); return writer;
        }
        catch { writer.Dispose(); throw; }
    }

    public void AppendPng(ReadOnlySpan<byte> png, long activeTimestampTicks, CancellationToken cancellationToken = default)
    {
        EnsureWritable(); cancellationToken.ThrowIfCancellationRequested();
        if (manifest.Frames.Length >= limits.MaxFrames) throw new IOException("RECORDING_FRAME_LIMIT");
        if (png.Length == 0 || png.Length > MaxFrameBytes || manifest.Frames.Sum(frame => frame.Length) > limits.MaxPngBytes - png.Length)
            throw new IOException("RECORDING_BYTE_LIMIT");
        if (activeTimestampTicks < 0 || activeTimestampTicks >= limits.MaxDurationTicks ||
            (manifest.Frames.Length == 0 ? activeTimestampTicks != 0 : activeTimestampTicks <= manifest.Frames[^1].TimestampTicks))
            throw new ArgumentOutOfRangeException(nameof(activeTimestampTicks));
        PngStructure.Validate(png, manifest.Width, manifest.Height); ValidateOwner(root, JobDirectory, Id);
        int index = manifest.Frames.Length; string file = $"{index:D6}.png";
        var frame = new JournalFrame(index, file, png.Length, Convert.ToHexString(SHA256.HashData(png)), activeTimestampTicks);
        JournalManifest next = manifest with { Frames = [.. manifest.Frames, frame] };
        byte[] json = SerializeBounded(next, limits.MaxManifestBytes);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            WriteAtomic(Path.Combine(JobDirectory, "frames", file), png, false);
            // The durable manifest is the acceptance point. Do not cancel midway through this bounded commit.
            WriteAtomic(Path.Combine(JobDirectory, "manifest.json"), json, true); manifest = next;
        }
        catch { failed = true; throw; }
    }

    public void Stop(long activeDurationTicks)
    {
        EnsureWritable();
        if (manifest.Frames.Length == 0 || activeDurationTicks <= manifest.Frames[^1].TimestampTicks || activeDurationTicks > limits.MaxDurationTicks)
            throw new ArgumentOutOfRangeException(nameof(activeDurationTicks));
        JournalManifest next = manifest with { Stopped = true, DurationTicks = activeDurationTicks };
        try { Commit(next); manifest = next; } catch { failed = true; throw; }
    }

    public void Cancel()
    {
        if (!disposed)
        {
            ValidateOwner(root, JobDirectory, Id);
            WriteAtomic(Path.Combine(JobDirectory, DiscardedName), "discarded"u8, true);
            Dispose();
        }
        Delete(root, Id);
    }

    public static RecordingRecovery Recover(string root, Guid id, RecordingJournalLimits? limits = null, CancellationToken cancellationToken = default)
    {
        using var frames = OpenRecoverableFrames(root, id, limits, cancellationToken); return frames.Recovery;
    }

    public static RecordingFrameSet OpenRecoverableFrames(string root, Guid id, RecordingJournalLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= new(); limits.Validate(); root = NormalizeRoot(root); string job = JobPath(root, id);
        cancellationToken.ThrowIfCancellationRequested(); ValidateOwner(root, job, id);
        FileStream lease = OpenLease(job);
        try
        {
            ThrowIfDiscarded(job); EnsureNoReparse(Path.Combine(job, "frames"));
            JournalManifest manifest = ReadManifest(job, id, limits);
            CleanupAbandonedExports(job, new(128, 16), cancellationToken);
            var valid = new List<RecordingFrameInfo>(); string? warning = manifest.Stopped ? null : "INTERRUPTED_LAST_DURATION_ESTIMATED";
            foreach (JournalFrame frame in manifest.Frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new RecordingFrameInfo(frame.Index, Path.Combine(job, "frames", frame.File), frame.Length, frame.Sha256, frame.TimestampTicks);
                try
                {
                    byte[] png = ReadVerifiedFrame(job, info, manifest.Width, manifest.Height, cancellationToken);
                    CryptographicOperations.ZeroMemory(png); valid.Add(info);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                { warning = "INCOMPLETE_CONFIRMED_PREFIX"; break; }
            }
            long duration = valid.Count == 0 ? 0 : manifest.Stopped && valid.Count == manifest.Frames.Length ? manifest.DurationTicks
                : Math.Min(limits.MaxDurationTicks, valid[^1].TimestampTicks + TimeSpan.TicksPerSecond / manifest.NominalFps);
            var recovery = new RecordingRecovery(id, manifest.Width, manifest.Height, manifest.NominalFps,
                manifest.Stopped && valid.Count == manifest.Frames.Length, duration, valid.AsReadOnly(), warning, manifest.CreatedAtUtc);
            return new RecordingFrameSet(lease, job, recovery);
        }
        catch { lease.Dispose(); throw; }
    }

    /// <summary>Bounded metadata listing. It does not claim that the listed PNG files have been verified.</summary>
    public static IReadOnlyList<RecordingJobInfo> ListJobs(string root, int maxCount = 50, CancellationToken cancellationToken = default)
    {
        if (maxCount is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maxCount));
        root = NormalizeRoot(root); EnsureNoReparse(root);
        if (!Directory.Exists(root)) return [];
        var result = new List<RecordingJobInfo>();
        var cleanupBudget = new ExportCleanupBudget(256, 16);
        foreach (string job in Directory.EnumerateDirectories(root).Take(1000))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(job);
            if (!Guid.TryParseExact(name, "N", out Guid id) || id == Guid.Empty || id.ToString("N") != name) continue;
            try
            {
                ValidateOwner(root, job, id);
                EnsureNoReparse(Path.Combine(job, DiscardedName));
                if (File.Exists(Path.Combine(job, DiscardedName)))
                {
                    result.Add(new(id, DateTimeOffset.MinValue, 0, 0, 0, 0, 0, false, false, "DISCARD_INCOMPLETE"));
                    continue;
                }
                bool active = false; FileStream? probe = null;
                try { probe = OpenLease(job); }
                catch (IOException) { active = true; }
                using FileStream? cleanupLease = probe;
                try
                {
                    JournalManifest value = ReadManifest(job, id, new());
                    if (cleanupLease is not null) CleanupAbandonedExports(job, cleanupBudget, cancellationToken);
                    result.Add(new(id, value.CreatedAtUtc, value.Width, value.Height, value.Frames.Length,
                        value.Frames.Sum(frame => frame.Length), value.DurationTicks, value.Stopped, active, active ? "ACTIVE" : value.Stopped ? null : "INTERRUPTED"));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                { result.Add(new(id, DateTimeOffset.MinValue, 0, 0, 0, 0, 0, false, active, "INVALID_MANIFEST")); }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return result.OrderByDescending(item => item.CreatedAtUtc).Take(maxCount).ToArray();
    }

    // Only call after owner/manifest validation while holding the exclusive job lease.
    // Cleanup is best effort: a locked file must not hide a recoverable job or lose its PNGs.
    private static void CleanupAbandonedExports(string job, ExportCleanupBudget budget, CancellationToken cancellationToken)
    {
        if (budget.Entries <= 0 || budget.Deletes <= 0) return;
        try
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(job, "*.encoding.tmp").Take(budget.Entries))
            {
                cancellationToken.ThrowIfCancellationRequested(); budget.Entries--;
                string name = Path.GetFileName(path);
                const string suffix = ".encoding.tmp";
                if (name.Length != 32 + suffix.Length || !name.EndsWith(suffix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.AsSpan(0, 32), "N", out Guid id) || id == Guid.Empty ||
                    !name.AsSpan(0, 32).SequenceEqual(id.ToString("N"))) continue;
                budget.Deletes--;
                try
                {
                    EnsureNoReparse(path);
                    if ((File.GetAttributes(path) & FileAttributes.Directory) == 0) File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
                if (budget.Deletes <= 0) break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private sealed class ExportCleanupBudget(int entries, int deletes)
    { public int Entries = entries; public int Deletes = deletes; }

    public static void Delete(string root, Guid id)
    {
        root = NormalizeRoot(root); string job = JobPath(root, id); ValidateOwner(root, job, id);
        using (FileStream lease = OpenLease(job))
        {
            RejectReparseTree(job);
            WriteAtomic(Path.Combine(job, DiscardedName), "discarded"u8, true);
            // Keep ownership and discard markers until every content file has been removed.
            foreach (string path in Directory.EnumerateFileSystemEntries(job))
            {
                if (Path.GetFileName(path) is OwnerName or LeaseName or DiscardedName) continue;
                EnsureNoReparse(path);
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path);
            }
        }
        foreach (string name in new[] { LeaseName, OwnerName, DiscardedName })
        { string path = Path.Combine(job, name); EnsureNoReparse(path); File.Delete(path); }
        Directory.Delete(job, recursive: false);
    }

    internal static byte[] ReadVerifiedFrame(string job, RecordingFrameInfo frame, int width, int height, CancellationToken cancellationToken)
    {
        string expected = Path.Combine(job, "frames", $"{frame.Index:D6}.png");
        if (frame.Path != expected || frame.Length is < 1 or > MaxFrameBytes) throw new InvalidDataException("FRAME_PATH");
        EnsureNoReparse(expected); cancellationToken.ThrowIfCancellationRequested();
        byte[] png = ReadBounded(expected, MaxFrameBytes);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (png.LongLength != frame.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(png), Convert.FromHexString(frame.Sha256)))
                throw new InvalidDataException("FRAME_HASH");
            PngStructure.Validate(png, width, height); return png;
        }
        catch { CryptographicOperations.ZeroMemory(png); throw; }
    }

    private static JournalManifest ReadManifest(string job, Guid id, RecordingJournalLimits limits)
    {
        byte[] bytes = ReadBounded(Path.Combine(job, "manifest.json"), limits.MaxManifestBytes);
        JournalManifest value;
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 8 });
            var names = new Stack<HashSet<string>>();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.StartObject) names.Push(new(StringComparer.Ordinal));
                else if (reader.TokenType == JsonTokenType.EndObject) names.Pop();
                else if (reader.TokenType == JsonTokenType.PropertyName && !names.Peek().Add(reader.GetString()!)) throw new InvalidDataException("DUPLICATE_MANIFEST_FIELD");
            }
            value = JsonSerializer.Deserialize<JournalManifest>(bytes, JsonOptions) ?? throw new InvalidDataException("MANIFEST_EMPTY");
        }
        catch (JsonException error) { throw new InvalidDataException("MANIFEST_JSON", error); }
        if (value.Version != 1 || value.Id != id.ToString("N") || value.CreatedAtUtc < DateTimeOffset.UnixEpoch || value.CreatedAtUtc.Offset != TimeSpan.Zero ||
            value.Width < 1 || value.Height < 1 || value.Width > 16384 || value.Height > 16384 || (long)value.Width * value.Height > MaxPixels ||
            value.NominalFps is < 1 or > 30 || value.Frames is null || value.Frames.Length > limits.MaxFrames ||
            value.DurationTicks < 0 || value.DurationTicks > limits.MaxDurationTicks) throw new InvalidDataException("MANIFEST_FIELDS");
        long total = 0, previous = -1;
        for (int index = 0; index < value.Frames.Length; index++)
        {
            JournalFrame? frame = value.Frames[index];
            if (frame is null || frame.Index != index || frame.File != $"{index:D6}.png" || frame.Length is < 1 or > MaxFrameBytes ||
                frame.Sha256 is null || frame.Sha256.Length != 64 || !frame.Sha256.All(Uri.IsHexDigit) ||
                frame.TimestampTicks <= previous || frame.TimestampTicks >= limits.MaxDurationTicks || (index == 0 && frame.TimestampTicks != 0))
                throw new InvalidDataException("MANIFEST_FRAME");
            total = checked(total + frame.Length); previous = frame.TimestampTicks;
        }
        if (total > limits.MaxPngBytes || (value.Stopped && (value.Frames.Length == 0 || value.DurationTicks <= previous)) || (!value.Stopped && value.DurationTicks != 0))
            throw new InvalidDataException("MANIFEST_BUDGET");
        return value;
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (failed || manifest.Stopped) throw new InvalidOperationException("RECORDING_WRITER_STOPPED");
    }
    private static void ValidateDimensions(int width, int height)
    { if (width < 1 || height < 1 || width > 16384 || height > 16384 || (long)width * height > MaxPixels) throw new ArgumentOutOfRangeException(nameof(width)); }
    private static string NormalizeRoot(string root)
    { ArgumentException.ThrowIfNullOrWhiteSpace(root); return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); }
    private static string JobPath(string root, Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("EMPTY_JOB_ID", nameof(id));
        string job = Path.GetFullPath(Path.Combine(root, id.ToString("N")));
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!job.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException("JOB_PATH");
        return job;
    }
    private static byte[] OwnerBytes(string root, Guid id)
    {
        string normalized = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        return Encoding.UTF8.GetBytes("SNAPFUSION_RECORDING_1\n" + id.ToString("N") + "\n" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))) + "\n");
    }
    private static void ValidateOwner(string root, string job, Guid id)
    {
        EnsureNoReparse(job);
        if (!ReadBounded(Path.Combine(job, OwnerName), 256).AsSpan().SequenceEqual(OwnerBytes(root, id))) throw new InvalidDataException("FOREIGN_RECORDING_JOB");
    }
    private static FileStream OpenLease(string job)
    { string path = Path.Combine(job, LeaseName); EnsureNoReparse(path); return new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
    private static void ThrowIfDiscarded(string job)
    { string path = Path.Combine(job, DiscardedName); EnsureNoReparse(path); if (File.Exists(path)) throw new InvalidDataException("RECORDING_DISCARDED"); }
    private static byte[] ReadBounded(string path, int maxBytes)
    {
        EnsureNoReparse(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length == 0 || stream.Length > maxBytes) throw new InvalidDataException("FILE_LENGTH_LIMIT");
        byte[] bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
    private void Commit(JournalManifest value) => WriteAtomic(Path.Combine(JobDirectory, "manifest.json"), SerializeBounded(value, limits.MaxManifestBytes), true);
    private static byte[] SerializeBounded(JournalManifest value, int maxBytes)
    { byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions); if (bytes.Length > maxBytes) throw new IOException("RECORDING_MANIFEST_LIMIT"); return bytes; }
    private static void WriteAtomic(string destination, ReadOnlySpan<byte> data, bool overwrite)
    {
        EnsureNoReparse(destination); string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(data); stream.Flush(true); }
            File.Move(temporary, destination, overwrite);
        }
        finally { if (File.Exists(temporary)) { EnsureNoReparse(temporary); File.Delete(temporary); } }
    }
    internal static void EnsureNoReparse(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("REPARSE_POINT"); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    private static void RejectReparseTree(string directory)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        { EnsureNoReparse(path); if (Directory.Exists(path)) RejectReparseTree(path); }
    }
    public void Dispose() { if (disposed) return; disposed = true; lease.Dispose(); }
}
