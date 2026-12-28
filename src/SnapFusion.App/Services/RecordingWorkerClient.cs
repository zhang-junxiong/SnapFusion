using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal sealed class RecordingWorkerClient : IAsyncDisposable
{
    private readonly Process process;
    private readonly WorkerClient.WorkerJob job;
    private readonly SemaphoreSlim exchange = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task drain;
    private int gateHeld;
    private int disposed;
    private int interrupted;
    private int jobAttached;
    private long pauseStartedQpc, pauseDeadlineArmedQpc, pauseDeadlineCallbackQpc, pauseFailureObservedQpc,
        pauseInterruptEnteredQpc, pauseLifetimeCanceledQpc, pauseJobTerminatedQpc, pauseReturnedQpc;
    private CoreCaptureDeadline? pauseDeadline;
    internal object CorePauseDiagnostics => new
    {
        pauseStartedQpc, pauseDeadlineArmedQpc, pauseDeadlineCallbackQpc, pauseFailureObservedQpc,
        pauseInterruptEnteredQpc, pauseLifetimeCanceledQpc, pauseJobTerminatedQpc, pauseReturnedQpc,
        Deadline = pauseDeadline?.Diagnostics
    };
    private RecordingStatus status = new(true, RecordingState.Ready);
    internal bool IsInterrupted => Volatile.Read(ref interrupted) != 0;
    public RecordingStatus Status
    {
        get
        {
            var snapshot = Volatile.Read(ref status);
            return IsInterrupted ? snapshot with { Success = false, State = RecordingState.Failed, ErrorCode = "WORKER_INTERRUPTED" } : snapshot;
        }
    }
    internal int? ActiveProcessId => Volatile.Read(ref disposed) == 0 && !process.HasExited ? process.Id : null;

    private RecordingWorkerClient(string root)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "recorder", "SnapFusion.Recording.Worker.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("录制组件缺失，请重新解压完整便携包。");
        job = WorkerClient.WorkerJob.Create();
        process = new() { StartInfo = new(executable) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        } };
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(root));
        try
        {
            process.Start(); job.Attach(process); Volatile.Write(ref jobAttached, 1);
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, lifetime.Token);
        }
        catch { Kill(); job.Dispose(); process.Dispose(); lifetime.Dispose(); throw; }
    }

    public static async Task<RecordingWorkerClient> ConnectAsync(string root, CancellationToken cancellationToken = default)
    {
        var client = new RecordingWorkerClient(root);
        try { await client.SendAsync(new(RecordingOperation.Status), cancellationToken).ConfigureAwait(false); return client; }
        catch { await client.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task<RecordingStatus> SendAsync(RecordingRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Operation == RecordingOperation.TakeTrial) throw new ArgumentException("Use TakeTrialAsync.");
        return (await ExchangeAsync(request, cancellationToken).ConfigureAwait(false)).Message;
    }

    internal Task<WorkerPacket<RecordingStatus>> TakeTrialAsync(CancellationToken token = default) =>
        ExchangeAsync(new(RecordingOperation.TakeTrial), token);

    private async Task<WorkerPacket<RecordingStatus>> ExchangeAsync(RecordingRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (IsInterrupted) throw new IOException("录制工作进程已停止；已提交的本地帧可从恢复列表重新导出。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await exchange.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref gateHeld) == 0 && request.Operation is RecordingOperation.Start or RecordingOperation.StartTrial or RecordingOperation.Encode)
            {
                if (!await WorkerClient.TryEnterForegroundAsync(timeout.Token).ConfigureAwait(false))
                    throw new InvalidOperationException("另一项离线任务正在进行，请完成或取消后重试。");
                Interlocked.Exchange(ref gateHeld, 1);
            }
            using var cancel = timeout.Token.Register(Kill);
            await WorkerWire.WriteAsync(process.StandardInput.BaseStream, request, ReadOnlyMemory<byte>.Empty, timeout.Token).ConfigureAwait(false);
            bool takeTrial = request.Operation == RecordingOperation.TakeTrial;
            var result = await WorkerWire.ReadAsync<RecordingStatus>(process.StandardOutput.BaseStream, timeout.Token,
                takeTrial ? RecordingTrial.MaxBytes : 0).ConfigureAwait(false);
            try
            {
                Validate(result.Message);
                if (takeTrial) RecordingTrial.Validate(result.Message, result.Pixels.Length);
            }
            catch { System.Security.Cryptography.CryptographicOperations.ZeroMemory(result.Pixels); throw; }
            // Taking the strip is a one-shot transfer. Do not keep the previous
            // base64 thumbnail around after the recording window clears the trial.
            Volatile.Write(ref status, takeTrial ? new RecordingStatus(true, RecordingState.Ready) : result.Message);
            if (Status.State is not (RecordingState.Recording or RecordingState.Paused or RecordingState.Encoding or RecordingState.EncodingPaused)) ReleaseGate();
            return takeTrial ? result : result with { Message = Status };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or System.Text.Json.JsonException)
        {
            Interrupt();
            throw new IOException("录制工作进程已停止；已提交的本地帧可从恢复列表重新导出。", ex);
        }
        finally { exchange.Release(); }
    }

    public async Task PauseForCoreCaptureAsync(TimeSpan? timeout = null)
    {
        pauseDeadlineCallbackQpc = pauseFailureObservedQpc = pauseInterruptEnteredQpc =
            pauseLifetimeCanceledQpc = pauseJobTerminatedQpc = pauseReturnedQpc = 0;
        pauseStartedQpc = Stopwatch.GetTimestamp();
        using var quick = new CoreCaptureDeadline(timeout ?? TimeSpan.FromMilliseconds(250));
        pauseDeadline = quick;
        pauseDeadlineArmedQpc = Stopwatch.GetTimestamp();
        Task<RecordingStatus> pendingPause = SendAsync(new(RecordingOperation.Pause), quick.Token);
        // Registered after SendAsync's linked token: cancellation callbacks run LIFO,
        // so this stamp precedes queue cancellation and any process termination work.
        using var deadlineObserved = quick.Token.UnsafeRegister(static state =>
            Interlocked.Exchange(ref ((RecordingWorkerClient)state!).pauseDeadlineCallbackQpc, Stopwatch.GetTimestamp()), this);
        try { await pendingPause.ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { Interrupt(measureCorePause: true); }
        finally { pauseReturnedQpc = Stopwatch.GetTimestamp(); }
    }

    private void Interrupt(bool measureCorePause = false)
    {
        if (measureCorePause) pauseFailureObservedQpc = pauseInterruptEnteredQpc = Stopwatch.GetTimestamp();
        // Publish terminal failure even when the pause deadline expires before acquiring exchange.
        // A response already in flight must never make this client appear healthy again.
        Interlocked.Exchange(ref interrupted, 1);
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
        if (measureCorePause) pauseLifetimeCanceledQpc = Stopwatch.GetTimestamp();
        Kill();
        if (measureCorePause) pauseJobTerminatedQpc = Stopwatch.GetTimestamp();
        ReleaseGate();
    }

    private static void Validate(RecordingStatus status)
    {
        if (!Enum.IsDefined(status.State) || status.Width < 0 || status.Height < 0 || (long)status.Width * status.Height > 16_777_216 ||
            status.FrameCount is < 0 or > 18000 || status.DurationTicks is < 0 or > 600 * TimeSpan.TicksPerSecond ||
            status.StoredBytes is < 0 or > 2L * 1024 * 1024 * 1024 || status.DroppedFrames < 0 ||
            status.EncodedFrames < 0 || status.TotalFrames is < 0 or > 18000 || status.EncodedFrames > status.TotalFrames ||
            status.ErrorCode?.Length > 64 || status.Jobs?.Count > 50 ||
            status.OutputFile is not null && status.OutputFile is not ("recording.gif" or "recording.mp4"))
            throw new InvalidDataException("RECORDING_RESPONSE_INVALID");
        if (status.Jobs is not null && status.Jobs.Any(x => x.Id == Guid.Empty || x.FrameCount is < 0 or > 18000 ||
            x.Width < 0 || x.Height < 0 || (long)x.Width * x.Height > 16_777_216 || x.Warning?.Length > 64 ||
            ((x.Width == 0 || x.Height == 0) && !(x.Width == 0 && x.Height == 0 && x.FrameCount == 0 && x.Warning is "INVALID_MANIFEST" or "DISCARD_INCOMPLETE"))))
            throw new InvalidDataException("RECORDING_JOBS_INVALID");
        if (status.PreviewBgra32 is null)
        { if (status.PreviewWidth != 0 || status.PreviewHeight != 0) throw new InvalidDataException("RECORDING_PREVIEW_INVALID"); }
        else
        {
            if (status.PreviewWidth is < 2 or > 128 || status.PreviewHeight is < 2 or > 72 || status.PreviewBgra32.Length > 49152)
                throw new InvalidDataException("RECORDING_PREVIEW_INVALID");
            Span<byte> pixels = stackalloc byte[128 * 72 * 4];
            if (!Convert.TryFromBase64String(status.PreviewBgra32, pixels, out int length) || length != status.PreviewWidth * status.PreviewHeight * 4)
                throw new InvalidDataException("RECORDING_PREVIEW_INVALID");
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(pixels);
        }
    }
    private void ReleaseGate() { if (Interlocked.Exchange(ref gateHeld, 0) != 0) WorkerClient.Gate.Release(); }
    private void Kill()
    {
        // This client exclusively owns the job. Only use it after assignment succeeded;
        // startup failures and a failed/disposed job retain the full process-tree fallback.
        if (Volatile.Read(ref jobAttached) != 0 && job.TryTerminate()) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); Kill(); job.Dispose();
        await exchange.WaitAsync().ConfigureAwait(false);
        try { ReleaseGate(); }
        finally { exchange.Release(); }
        try { await drain.ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        await process.WaitForExitAsync().ConfigureAwait(false);
        process.Dispose(); lifetime.Dispose();
    }
}
