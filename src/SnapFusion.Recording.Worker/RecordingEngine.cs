using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using SnapFusion.Recording.Capture;
using SnapFusion.Recording.Gif;
using SnapFusion.Recording.Journal;
using SnapFusion.Recording.Mp4;
using SnapFusion.Recording.Png;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Recording.Worker;

/// <summary>One MTA actor owns all capture/codec handles; no queued image buffers, UI or OCR dependencies.</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal sealed class RecordingEngine(string root) : IDisposable
{
    private const long MaximumTicks = 600 * TimeSpan.TicksPerSecond;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;
    private RecordingState state = RecordingState.Ready;
    private RecordingTarget? target;
    private RecordingOptions options = new();
    private IRecordingCapture? capture;
    private RecordingJournal? journal;
    private ActiveRecordingClock? clock;
    private Guid? id;
    private int width, height, frameCount, dropped, encoded;
    private long stored, duration, lastTimestamp, nextDue;
    private byte[]? lastPixels;
    private byte[]? trialPixels;
    private int trialWidth, trialHeight, trialCount;
    private bool trial;
    private long recordingBudget;
    private string? preview;
    private int previewWidth, previewHeight;
    private string? error, outputFile, temporaryOutput;
    private RecordingFormat format;
    private readonly Stopwatch startup = new();
    private Task<RecordingFrameSet>? recovering;
    private CancellationTokenSource? recoveryCancel;
    private RecordingFrameSet? frames;
    private BgraGifWriter? gif;
    private Mp4RecordingWriter? mp4;

    public RecordingStatus Handle(RecordingRequest request)
    {
        try
        {
            switch (request.Operation)
            {
                case RecordingOperation.Status: break;
                case RecordingOperation.List:
                    return Snapshot() with { Jobs = RecordingJournal.ListJobs(root).Select(x => new RecordingJobSummary(x.Id, x.CreatedAtUtc, x.Width, x.Height, x.FrameCount, x.DurationTicks, x.Active, x.Warning)).ToArray() };
                case RecordingOperation.Start: Start(request.Target, request.Options); break;
                case RecordingOperation.StartTrial: Start(request.Target, request.Options, true); break;
                case RecordingOperation.TakeTrial:
                    if (!trial || state != RecordingState.Recorded || trialCount == 0)
                        throw new InvalidOperationException("NO_RECORDING");
                    break;
                case RecordingOperation.Pause:
                    if (trial && state == RecordingState.Recording) { Stop(); break; }
                    if (state == RecordingState.Recording) { if (clock?.IsRunning == true) clock.Pause(); state = RecordingState.Paused; }
                    else if (state == RecordingState.Encoding) PauseEncoding();
                    break;
                case RecordingOperation.Resume:
                    if (state == RecordingState.EncodingPaused)
                    {
                        if (frames is null) BeginRecovery();
                        state = RecordingState.Encoding; break;
                    }
                    if (state != RecordingState.Paused) throw new InvalidOperationException("RECORDING_STATE");
                    TargetValidation.Validate(target!); if (frameCount > 0) clock!.Resume(); startup.Restart(); nextDue = clock!.Ticks; state = RecordingState.Recording; break;
                case RecordingOperation.Stop: Stop(); break;
                case RecordingOperation.Encode: BeginEncoding(request.JobId, request.Format); break;
                case RecordingOperation.CancelEncoding:
                    if (state is RecordingState.Encoding or RecordingState.EncodingPaused) { EndEncoding(); state = RecordingState.Recorded; error = null; }
                    break;
                case RecordingOperation.Discard:
                    Guid deleting = request.JobId ?? id ?? throw new InvalidOperationException("NO_RECORDING");
                    if (id == deleting) { Stop(); EndEncoding(); }
                    RecordingJournal.Delete(root, deleting);
                    if (id == deleting)
                    {
                        state = RecordingState.Canceled; id = null; error = null; outputFile = null;
                        preview = null; previewWidth = previewHeight = width = height = frameCount = encoded = dropped = 0;
                        stored = duration = 0;
                    }
                    break;
                case RecordingOperation.Shutdown:
                    Stop(); EndEncoding(); if (state is RecordingState.Encoding or RecordingState.EncodingPaused) state = RecordingState.Recorded; break;
                default: throw new InvalidDataException("RECORDING_COMMAND");
            }
            return Snapshot();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string code = Code(ex);
            if (state is RecordingState.Recording or RecordingState.Paused && request.Operation is not (RecordingOperation.Start or RecordingOperation.StartTrial) ||
                state == RecordingState.Encoding && request.Operation == RecordingOperation.Pause)
                Fail(code);
            return Snapshot() with { Success = false, ErrorCode = code };
        }
    }

    public void Tick()
    {
        try
        {
            if (state == RecordingState.Recording) CaptureTick();
            else if (state == RecordingState.Encoding) EncodingTick();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Fail(Code(ex)); }
    }

    private void Start(RecordingTarget? requested, RecordingOptions? settings, bool trialOnly = false)
    {
        if (state is RecordingState.Recording or RecordingState.Paused or RecordingState.Encoding or RecordingState.EncodingPaused) throw new InvalidOperationException("RECORDING_BUSY");
        ArgumentNullException.ThrowIfNull(requested); settings ??= new();
        if (settings.FramesPerSecond is not (5 or 10 or 15 or 30) || settings.MaxEdge is not (1280 or 1920 or 4096)) throw new ArgumentException("RECORDING_OPTIONS");
        var jobs = RecordingJournal.ListJobs(root);
        if (!trialOnly && jobs.Count >= 50) throw new InvalidOperationException("RECOVERY_JOB_LIMIT");
        TargetValidation.Validate(requested);
        IRecordingCapture? started = null; RecordingJournal? created = null;
        try
        {
            started = requested.Kind == RecordingTargetKind.Region && settings.IncludeCursor
                ? new DesktopRegionCapture((nint)requested.Handle, requested.Left, requested.Top, requested.Width, requested.Height)
                : requested.Kind == RecordingTargetKind.Window && settings.IncludeCursor
                ? new WindowCursorCapture((nint)requested.Handle)
                : new WgcCapture((nint)requested.Handle, settings.IncludeCursor, requested.Kind == RecordingTargetKind.Region);
            int sourceWidth = requested.Kind == RecordingTargetKind.Region ? requested.Width : started.Width;
            int sourceHeight = requested.Kind == RecordingTargetKind.Region ? requested.Height : started.Height;
            if (requested.Kind == RecordingTargetKind.Region && started is WgcCapture &&
                (requested.Left - requested.MonitorLeft + requested.Width > started.Width || requested.Top - requested.MonitorTop + requested.Height > started.Height))
                throw new InvalidOperationException("TARGET_CHANGED");
            double ratio = Math.Min(1, (double)settings.MaxEdge / Math.Max(sourceWidth, sourceHeight));
            int outWidth = Math.Max(2, ((int)(sourceWidth * ratio)) & ~1);
            int outHeight = Math.Max(2, ((int)(sourceHeight * ratio)) & ~1);
            long available = 2L * 1024 * 1024 * 1024 - jobs.Sum(x => x.StoredBytes);
            if (!trialOnly)
            {
                if (available < 1) throw new IOException("FRAME_STORAGE_LIMIT");
                created = RecordingJournal.Start(root, outWidth, outHeight, settings.FramesPerSecond, new RecordingJournalLimits(MaxPngBytes: available));
            }
            ClearTrial();
            trial = trialOnly; recordingBudget = Math.Max(0, available);
            target = requested; options = settings; capture = started; started = null; journal = created; created = null;
            width = outWidth; height = outHeight; id = journal?.Id;
            clock = new(); frameCount = 0; stored = 0; duration = 0; dropped = 0; encoded = 0; nextDue = 0; lastTimestamp = 0;
            error = null; outputFile = null; preview = null; previewWidth = previewHeight = 0; startup.Restart(); state = RecordingState.Recording;
        }
        finally { created?.Dispose(); started?.Dispose(); }
    }

    private void CaptureTick()
    {
        TargetValidation.Validate(target!);
        long ticks = clock!.Ticks;
        if (ticks >= TimeLimit) { Stop(); return; }
        if (frameCount != 0 && ticks < nextDue) return;
        // WGC emits on content change. Reuse the last frame for unchanged content, with current active time.
        Captured? incoming = null;
        try
        {
            incoming = CaptureFrameSelector.Read(capture!.TryRead, isFirstOutput: frameCount == 0);
            if (incoming is not null)
            {
                byte[] converted = FrameTransform.CropResize(incoming.Pixels, incoming.Width, incoming.Height,
                    target!.Kind == RecordingTargetKind.Region && capture is WgcCapture ? target.Left - target.MonitorLeft : 0,
                    target.Kind == RecordingTargetKind.Region && capture is WgcCapture ? target.Top - target.MonitorTop : 0,
                    target.Kind == RecordingTargetKind.Region ? target.Width : incoming.Width,
                    target.Kind == RecordingTargetKind.Region ? target.Height : incoming.Height, width, height);
                if (lastPixels is not null) CryptographicOperations.ZeroMemory(lastPixels);
                lastPixels = converted;
            }
        }
        finally { if (incoming is not null) CryptographicOperations.ZeroMemory(incoming.Pixels); }
        if (lastPixels is null)
        {
            if (startup.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("CAPTURE_NO_FRAME");
            return;
        }
        ticks = frameCount == 0 ? 0 : clock.Ticks;
        if (ticks >= TimeLimit) { Stop(); return; }
        if (frameCount > 0 && ticks <= lastTimestamp) return;
        long interval = TimeSpan.TicksPerSecond / options.FramesPerSecond;
        if (frameCount > 0) dropped = checked(dropped + (int)Math.Max(0, ticks / interval - lastTimestamp / interval - 1));
        if (trial) AddTrialSample(lastPixels, ticks);
        else
        {
            byte[] png = WicPngCodec.EncodeBgra(width, height, lastPixels);
            try { journal!.AppendPng(png, ticks); stored += png.Length; }
            finally { CryptographicOperations.ZeroMemory(png); }
        }
        lastTimestamp = ticks; frameCount++; nextDue = (ticks / interval + 1) * interval;
        MakePreview(lastPixels);
        if (frameCount == 1) clock.Resume();
        if (frameCount >= 18000) Stop();
    }

    private void Stop()
    {
        if (capture is null && journal is null) return;
        if (clock?.IsRunning == true) clock.Pause();
        duration = frameCount == 0 ? 0 : Math.Min(TimeLimit, Math.Max(clock!.Ticks, lastTimestamp + 1));
        try { if (frameCount > 0) journal?.Stop(duration); }
        finally
        {
            journal?.Dispose(); journal = null; capture?.Dispose(); capture = null;
            if (lastPixels is not null) CryptographicOperations.ZeroMemory(lastPixels); lastPixels = null;
            if (state is RecordingState.Recording or RecordingState.Paused) state = RecordingState.Recorded;
        }
    }

    private void BeginEncoding(Guid? requestedId, RecordingFormat requestedFormat)
    {
        if (state is RecordingState.Recording or RecordingState.Paused or RecordingState.Encoding or RecordingState.EncodingPaused) throw new InvalidOperationException("RECORDING_BUSY");
        ClearTrial();
        if (!Enum.IsDefined(requestedFormat)) throw new ArgumentException("RECORDING_FORMAT");
        Guid jobId = requestedId ?? id ?? throw new InvalidOperationException("NO_RECORDING");
        EndEncoding(); format = requestedFormat; id = jobId; encoded = 0; error = null; outputFile = null;
        preview = null; previewWidth = previewHeight = 0;
        var entry = RecordingJournal.ListJobs(root).FirstOrDefault(x => x.Id == jobId) ?? throw new InvalidOperationException("NO_RECORDING");
        width = entry.Width; height = entry.Height; frameCount = entry.FrameCount; duration = entry.DurationTicks; stored = entry.StoredBytes;
        BeginRecovery(); state = RecordingState.Encoding;
    }

    private void BeginRecovery()
    {
        recoveryCancel = new(); CancellationToken token = recoveryCancel.Token;
        Guid jobId = id!.Value;
        recovering = Task.Run(() => RecordingJournal.OpenRecoverableFrames(root, jobId, cancellationToken: token), token);
    }

    private void PauseEncoding()
    {
        // A successful pause must also stop background validation before acknowledging it.
        // The client's existing 250 ms deadline terminates a worker that cannot yield in time.
        if (recovering is not null)
        {
            recoveryCancel!.Cancel();
            try { recovering.GetAwaiter().GetResult().Dispose(); }
            catch (OperationCanceledException) when (recoveryCancel.IsCancellationRequested) { }
            finally { recovering = null; recoveryCancel.Dispose(); recoveryCancel = null; }
        }
        state = RecordingState.EncodingPaused;
    }

    private void EncodingTick()
    {
        if (recovering is not null)
        {
            if (!recovering.IsCompleted) return;
            frames = recovering.GetAwaiter().GetResult(); recovering = null;
            if (frames.Frames.Count == 0) throw new InvalidDataException("NO_RECOVERABLE_FRAMES");
            var recovery = frames.Recovery;
            width = recovery.Width; height = recovery.Height; frameCount = frames.Frames.Count; duration = recovery.DurationTicks;
            stored = frames.Frames.Sum(x => x.Length); options = options with { FramesPerSecond = recovery.NominalFps };
            error = recovery.Warning;
            temporaryOutput = Path.Combine(root, id!.Value.ToString("N"), Guid.NewGuid().ToString("N") + ".encoding.tmp");
            if (format == RecordingFormat.Gif) gif = new(temporaryOutput, width, height,
                new GifRecordingLimits { MaxFrames = 18000, MaxDuration = TimeSpan.FromMinutes(10), MaxOutputBytes = MaximumOutputBytes });
            else mp4 = new(temporaryOutput, width, height, recovery.NominalFps, Math.Clamp(width * height * 3, 500_000, 20_000_000));
        }
        if (frames is null) return;
        if (encoded < frames.Frames.Count)
        {
            byte[] png = frames.ReadPng(encoded);
            PngFrame? frame = null;
            try
            {
                frame = WicPngCodec.DecodePng(png);
                if (encoded == 0) MakePreview(frame.Bgra32);
                long timestamp = frames.Frames[encoded].TimestampTicks;
                long end = encoded + 1 < frames.Frames.Count ? frames.Frames[encoded + 1].TimestampTicks : frames.Recovery.DurationTicks;
                // GIF has 10 ms timing units. A very short final frame is extended to one unit explicitly.
                if (gif is not null) gif.AppendFrame(frame.Bgra32, TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond * 10, end - timestamp)));
                else mp4!.AppendBgra(frame.Bgra32, timestamp, end - timestamp);
                encoded++;
                if (new FileInfo(temporaryOutput!).Length > MaximumOutputBytes) throw new IOException("OUTPUT_LIMIT");
            }
            finally { CryptographicOperations.ZeroMemory(png); if (frame is not null) CryptographicOperations.ZeroMemory(frame.Bgra32); }
            return;
        }
        gif?.Complete(); mp4?.Complete(); gif?.Dispose(); gif = null; mp4?.Dispose(); mp4 = null;
        if (new FileInfo(temporaryOutput!).Length is <= 0 or > MaximumOutputBytes) throw new IOException("OUTPUT_LIMIT");
        string filename = format == RecordingFormat.Gif ? "recording.gif" : "recording.mp4";
        File.Move(temporaryOutput!, Path.Combine(root, id!.Value.ToString("N"), filename), true);
        temporaryOutput = null; outputFile = filename; frames.Dispose(); frames = null;
        recoveryCancel?.Dispose(); recoveryCancel = null; state = RecordingState.Completed;
    }

    private void EndEncoding()
    {
        recoveryCancel?.Cancel();
        if (recovering is not null)
        {
            Task<RecordingFrameSet> pending = recovering;
            _ = pending.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); else _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            recovering = null;
        }
        gif?.Dispose(); gif = null; mp4?.Dispose(); mp4 = null; frames?.Dispose(); frames = null;
        recoveryCancel?.Dispose(); recoveryCancel = null;
        if (temporaryOutput is not null)
        {
            try { File.Delete(temporaryOutput); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            temporaryOutput = null;
        }
    }
    private void Fail(string code)
    {
        try { Stop(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        EndEncoding();
        if (trial) { ClearTrial(); trial = true; }
        error = code; state = RecordingState.Failed;
    }
    private RecordingStatus Snapshot() => new(true, state, id, width, height, frameCount,
        state is RecordingState.Recording or RecordingState.Paused ? Math.Min(TimeLimit, clock?.Ticks ?? 0) : duration,
        stored, dropped, encoded, (state is RecordingState.Encoding or RecordingState.EncodingPaused) && frames is null ? 0 : frameCount, error, outputFile,
        PreviewWidth: previewWidth, PreviewHeight: previewHeight, PreviewBgra32: preview,
        IsTrial: trial, SampleWidth: trialWidth, SampleHeight: trialHeight, SampleCount: trialCount,
        RemainingStorageBytes: !trial && state is (RecordingState.Recording or RecordingState.Paused) ? Math.Max(0, recordingBudget - stored) : null);

    private long TimeLimit => trial ? RecordingTrial.Duration : MaximumTicks;

    private void AddTrialSample(byte[] pixels, long ticks)
    {
        if (trialCount >= RecordingTrial.MaxSamples || ticks < trialCount * RecordingTrial.Duration / RecordingTrial.MaxSamples) return;
        if (trialPixels is null)
        {
            double ratio = Math.Min(1, Math.Min((double)RecordingTrial.Width / width, (double)RecordingTrial.Height / height));
            trialWidth = Math.Max(2, (int)(width * ratio)); trialHeight = Math.Max(2, (int)(height * ratio));
            trialPixels = new byte[trialWidth * trialHeight * 4 * RecordingTrial.MaxSamples];
        }
        byte[] sample = FrameTransform.CropResize(pixels, width, height, 0, 0, width, height, trialWidth, trialHeight);
        try { sample.CopyTo(trialPixels, trialCount * sample.Length); trialCount++; }
        finally { CryptographicOperations.ZeroMemory(sample); }
    }

    internal ReadOnlyMemory<byte> TrialSamples => trialPixels.AsMemory(0, trialCount * trialWidth * trialHeight * 4);
    internal void ClearTrial()
    {
        if (trialPixels is not null) CryptographicOperations.ZeroMemory(trialPixels);
        if (trial && state is not (RecordingState.Recording or RecordingState.Paused))
        {
            preview = null; previewWidth = previewHeight = frameCount = dropped = width = height = 0;
            duration = stored = 0; state = RecordingState.Ready; error = null;
        }
        trialPixels = null; trialCount = trialWidth = trialHeight = 0; trial = false;
    }
    private void MakePreview(byte[] bgra)
    {
        double ratio = Math.Min(128d / width, 72d / height);
        previewWidth = Math.Max(2, (int)(width * ratio)); previewHeight = Math.Max(2, (int)(height * ratio));
        byte[] small = FrameTransform.CropResize(bgra, width, height, 0, 0, width, height, previewWidth, previewHeight);
        try { preview = Convert.ToBase64String(small); } finally { CryptographicOperations.ZeroMemory(small); }
    }
    private static string Code(Exception ex) => ex switch
    {
        DesktopCaptureException desktopError => desktopError.Code,
        Mp4RecordingException mp4Error => $"MP4_ENCODER_FAILED_{mp4Error.NativeHResult:X8}",
        OperationCanceledException => "ENCODING_CANCELED",
        TimeoutException => "CAPTURE_NO_FRAME",
        UnauthorizedAccessException => "STORAGE_ACCESS",
        IOException when ex.Message == "OUTPUT_LIMIT" => "OUTPUT_LIMIT",
        IOException when ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) => "STORAGE_BUSY",
        IOException => "STORAGE_IO",
        InvalidDataException => "RECORDING_DATA_INVALID",
        InvalidOperationException when ex.Message == "CAPTURE_SIZE_CHANGED" => "TARGET_CHANGED",
        InvalidOperationException when ex.Message is "TARGET_CHANGED" or "TARGET_UNAVAILABLE" or "RECORDING_BUSY" or "RECOVERY_JOB_LIMIT" or "NO_RECORDING" => ex.Message,
        _ => "RECORDING_FAILED"
    };
    public void Dispose() { try { Stop(); } catch (Exception ex) when (ex is not OutOfMemoryException) { } ClearTrial(); EndEncoding(); }
}
