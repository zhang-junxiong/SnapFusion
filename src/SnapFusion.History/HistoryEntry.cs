namespace SnapFusion.History;

public enum HistoryTextState { Pending = 0, Indexed = 1, Empty = 2, TooLarge = 3, Partial = 4, Failed = 5 }

public sealed record HistoryMetadata(
    Guid? Id = null,
    string SourceKind = "capture",
    bool Favorite = false,
    IReadOnlyList<string>? Tags = null,
    DateTimeOffset? CapturedAtUtc = null,
    string? SourceApp = null);

public sealed record HistoryEntry(
    Guid Id,
    DateTimeOffset CapturedAtUtc,
    int Width,
    int Height,
    long PngBytes,
    string SourceKind,
    bool Favorite,
    IReadOnlyList<string> Tags,
    string Sha256,
    DateTimeOffset? RemovedAtUtc,
    string? SourceApp = null,
    bool HasEditableData = false);

public sealed record HistoryRepairResult(int IndexedCount, int QuarantinedCount,
    int RemovedTemporaryFiles, int CompletedDeletions, bool RebuiltCorruptIndex);

public sealed class HistoryCapacityException(string message) : IOException(message);

public interface IHistoryRepository : IDisposable
{
    HistoryEntry Save(byte[] composedPng, HistoryMetadata? metadata = null,
        CancellationToken cancellationToken = default, EditableHistoryData? editableData = null);
    EditableHistoryData? ReadEditable(Guid id, CancellationToken cancellationToken = default);
    IReadOnlyList<HistoryEntry> List(int limit = 200, int offset = 0, bool includeRemoved = false,
        string? query = null, bool favoritesOnly = false);
    HistoryEntry? Get(Guid id);
    byte[] ReadPng(Guid id, CancellationToken cancellationToken = default);
    bool RemoveFromHistory(Guid id);
    bool DeletePermanently(Guid id);
    HistoryEntry UpdateMetadata(Guid id, bool favorite, IReadOnlyList<string> tags);
    HistoryRepairResult Repair(CancellationToken cancellationToken = default);
    void SetCapacity(long capacityBytes);
}
