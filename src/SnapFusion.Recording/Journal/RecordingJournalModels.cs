namespace SnapFusion.Recording.Journal;

public sealed record RecordingJournalLimits(
    int MaxFrames = 18000,
    long MaxPngBytes = 2L * 1024 * 1024 * 1024,
    long MaxDurationTicks = 600 * TimeSpan.TicksPerSecond,
    int MaxManifestBytes = 4 * 1024 * 1024)
{
    internal void Validate()
    {
        if (MaxFrames is < 1 or > 18000 || MaxPngBytes is < 1 or > 2L * 1024 * 1024 * 1024 ||
            MaxDurationTicks is < 1 or > 600 * TimeSpan.TicksPerSecond || MaxManifestBytes is < 256 or > 4 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(RecordingJournalLimits), "Recording limits may only be reduced.");
    }
}

public sealed record RecordingFrameInfo(int Index, string Path, long Length, string Sha256, long TimestampTicks);
public sealed record RecordingRecovery(Guid Id, int Width, int Height, int NominalFps, bool Stopped,
    long DurationTicks, IReadOnlyList<RecordingFrameInfo> Frames, string? Warning, DateTimeOffset CreatedAtUtc);
public sealed record RecordingJobInfo(Guid Id, DateTimeOffset CreatedAtUtc, int Width, int Height,
    int FrameCount, long StoredBytes, long DurationTicks, bool Stopped, bool Active, string? Warning);

internal sealed record JournalFrame(int Index, string File, long Length, string Sha256, long TimestampTicks);
internal sealed record JournalManifest(int Version, string Id, DateTimeOffset CreatedAtUtc, int Width, int Height,
    int NominalFps, bool Stopped, long DurationTicks, JournalFrame[] Frames);

/// <summary>Keeps an exclusive job lease while an encoder reads verified frames.</summary>
public sealed class RecordingFrameSet : IDisposable
{
    private readonly FileStream lease;
    private readonly string job;
    private bool disposed;
    internal RecordingFrameSet(FileStream lease, string job, RecordingRecovery recovery)
    { this.lease = lease; this.job = job; Recovery = recovery; }
    public RecordingRecovery Recovery { get; }
    public IReadOnlyList<RecordingFrameInfo> Frames => Recovery.Frames;
    public byte[] ReadPng(int index, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if ((uint)index >= (uint)Frames.Count) throw new ArgumentOutOfRangeException(nameof(index));
        cancellationToken.ThrowIfCancellationRequested();
        return RecordingJournal.ReadVerifiedFrame(job, Frames[index], Recovery.Width, Recovery.Height, cancellationToken);
    }
    public void Dispose() { if (disposed) return; disposed = true; lease.Dispose(); }
}
