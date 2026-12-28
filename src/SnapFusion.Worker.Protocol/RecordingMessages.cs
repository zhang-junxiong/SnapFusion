namespace SnapFusion.Worker.Protocol;

public enum RecordingOperation { Status = 1, Start, Pause, Resume, Stop, Encode, CancelEncoding, Discard, List, Shutdown, StartTrial, TakeTrial }
public enum RecordingState { Ready, Recording, Paused, Recorded, Encoding, Completed, Failed, Canceled, EncodingPaused }
public enum RecordingTargetKind { Region = 1, Window = 2 }
public enum RecordingFormat { Gif = 1, Mp4 = 2 }
public sealed record RecordingTarget(RecordingTargetKind Kind, long Handle, uint ProcessId,
    int Left, int Top, int Width, int Height, int MonitorLeft = 0, int MonitorTop = 0);
public sealed record RecordingOptions(int FramesPerSecond = 10, int MaxEdge = 1280, bool IncludeCursor = true);
public sealed record RecordingRequest(RecordingOperation Operation, RecordingTarget? Target = null,
    RecordingOptions? Options = null, Guid? JobId = null, RecordingFormat Format = RecordingFormat.Mp4);
public sealed record RecordingJobSummary(Guid Id, DateTimeOffset CreatedAtUtc, int Width, int Height,
    int FrameCount, long DurationTicks, bool Active, string? Warning);
public sealed record RecordingStatus(bool Success, RecordingState State, Guid? JobId = null,
    int Width = 0, int Height = 0, int FrameCount = 0, long DurationTicks = 0, long StoredBytes = 0,
    int DroppedFrames = 0, int EncodedFrames = 0, int TotalFrames = 0, string? ErrorCode = null,
    string? OutputFile = null, IReadOnlyList<RecordingJobSummary>? Jobs = null,
    int PreviewWidth = 0, int PreviewHeight = 0, string? PreviewBgra32 = null,
    bool IsTrial = false, int SampleWidth = 0, int SampleHeight = 0, int SampleCount = 0,
    long? RemainingStorageBytes = null);

public static class RecordingTrial
{
    public const int Seconds = 3, Width = 640, Height = 360, MaxSamples = 12;
    public const int MaxBytes = MaxSamples * Width * Height * 4;
    public const long Duration = Seconds * TimeSpan.TicksPerSecond;
    public static void Validate(RecordingStatus status, int bytes)
    {
        if (!status.IsTrial || status.State != RecordingState.Recorded || status.JobId is not null ||
            status.SampleWidth is < 2 or > Width || status.SampleHeight is < 2 or > Height ||
            status.SampleCount is < 1 or > MaxSamples ||
            bytes != status.SampleWidth * status.SampleHeight * 4 * status.SampleCount)
            throw new InvalidDataException("INVALID_TRIAL_PREVIEW");
    }
}
