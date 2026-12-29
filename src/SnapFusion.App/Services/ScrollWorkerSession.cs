using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal sealed record ScrollProgress(bool Accepted, bool CanContinue, int Width, int Height, int FrameCount,
    int AddedRows, int HeaderRows, int FooterRows, string Message, BitmapSource Preview, bool CanUndo = false, string? Code = null, int ViewTop = 0);

/// <summary>Bounded persistent stitching child. Parent holds only a small preview until explicit completion.</summary>
internal sealed class ScrollWorkerSession : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private readonly Process process;
    private readonly WorkerClient.WorkerJob job;
    private readonly Task drain;
    private readonly int frameWidth;
    private readonly int frameHeight;
    private int exchanging;
    private int disposed;
    public ScrollProgress Progress { get; private set; } = null!;
    internal int? ActiveProcessId => Volatile.Read(ref disposed) == 0 ? process.Id : null;

    private ScrollWorkerSession(string executable, int frameWidth, int frameHeight)
    {
        this.frameWidth = frameWidth; this.frameHeight = frameHeight;
        lifetimeToken = lifetime.Token;
        job = WorkerClient.WorkerJob.Create();
        process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            }
        };
        try
        {
            process.Start(); job.Attach(process); process.PriorityClass = ProcessPriorityClass.BelowNormal;
            drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, lifetimeToken);
        }
        catch
        {
            Kill(); job.Dispose(); process.Dispose(); lifetime.Dispose(); throw;
        }
    }

    public static async Task<ScrollWorkerSession> StartAsync(CaptureFrame firstFrame, bool detectFixedBands = true,
        int headerRows = 0, int footerRows = 0, CancellationToken cancellationToken = default)
    {
        ValidateFrame(firstFrame);
        if (headerRows < 0 || footerRows < 0 || (long)headerRows + footerRows >= firstFrame.Height - 24)
            throw new ArgumentOutOfRangeException(nameof(headerRows), "固定头尾必须为图像内的非负行数，并保留足够重叠区。");
        string executable = Path.Combine(AppContext.BaseDirectory, "worker", "SnapFusion.Worker.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("离线处理组件缺失，请重新解压完整便携包。");
        if (!await WorkerClient.TryEnterForegroundAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("另一项离线任务正在进行，请完成或取消后重试。");
        ScrollWorkerSession? session = null;
        try
        {
            session = new ScrollWorkerSession(executable, firstFrame.Width, firstFrame.Height);
            var request = new WorkerRequest(WorkerOperation.ScrollBegin, firstFrame.Width, firstFrame.Height,
                HeaderRows: detectFixedBands ? null : headerRows, FooterRows: detectFixedBands ? null : footerRows);
            var packet = await session.ExchangeAsync(request, firstFrame.Bgra32, cancellationToken).ConfigureAwait(false);
            session.Progress = session.ReadProgress(packet);
            return session;
        }
        catch
        {
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            else WorkerClient.Gate.Release();
            throw;
        }
    }

    public Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken = default) =>
        AppendViewportAsync(frame, false, cancellationToken);

    public async Task<ScrollProgress> AppendViewportAsync(CaptureFrame frame, bool bidirectional, CancellationToken cancellationToken)
    {
        ValidateFrame(frame);
        var packet = await ExchangeAsync(new(WorkerOperation.ScrollAppend, frame.Width, frame.Height, Bidirectional: bidirectional), frame.Bgra32, cancellationToken).ConfigureAwait(false);
        try { return Progress = ReadProgress(packet); }
        catch (InvalidDataException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException("长截图返回了无效结果，任务已终止，当前工作台图片仍保留。");
        }
    }

    public async Task<ScrollProgress> UndoLastAppendAsync(CancellationToken token)
    {
        if (!Progress.CanUndo) return Progress;
        var packet = await ExchangeAsync(new(WorkerOperation.ScrollUndo), ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
        try { return Progress = ReadProgress(packet, reverting: true); }
        catch (InvalidDataException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<BitmapSource> FinishAsync(CancellationToken cancellationToken = default)
    {
        try { return await ExportAsync(WorkerOperation.ScrollFinish, cancellationToken).ConfigureAwait(false); }
        finally { await DisposeAsync().ConfigureAwait(false); }
    }

    public Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken) =>
        ExportAsync(WorkerOperation.ScrollSnapshot, cancellationToken);

    private async Task<BitmapSource> ExportAsync(WorkerOperation operation, CancellationToken token)
    {
        var result = await ExchangeAsync(new(operation), ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
        if (result.Message.Width != Progress.Width || result.Message.Height != Progress.Height)
        {
            CryptographicOperations.ZeroMemory(result.Pixels);
            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException("长截图完整结果尺寸无效，请重新开始。");
        }
        return ReadImage(result);
    }

    private async Task<WorkerPacket<WorkerResponse>> ExchangeAsync(WorkerRequest request, ReadOnlyMemory<byte> pixels, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (Interlocked.Exchange(ref exchanging, 1) != 0) throw new InvalidOperationException("长截图正在处理上一帧，请稍候。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var cancellation = deadline.Token.Register(Kill);
            await WorkerWire.WriteAsync(process.StandardInput.BaseStream, request, pixels, deadline.Token).ConfigureAwait(false);
            int payloadLimit = request.Operation is WorkerOperation.ScrollFinish or WorkerOperation.ScrollSnapshot ? WorkerWire.MaxPayloadBytes : 320 * 640 * 4;
            var packet = await WorkerWire.ReadAsync<WorkerResponse>(process.StandardOutput.BaseStream, deadline.Token, payloadLimit).ConfigureAwait(false);
            if (!packet.Message.Success)
                throw new InvalidDataException("SCROLL_WORKER_FAILED");
            return packet;
        }
        catch (Exception) when (deadline.IsCancellationRequested)
        {
            bool cancelled = token.IsCancellationRequested || lifetimeToken.IsCancellationRequested;
            await DisposeAsync().ConfigureAwait(false);
            if (cancelled) throw new OperationCanceledException(token.IsCancellationRequested ? token : lifetimeToken);
            throw new TimeoutException("长截图处理超时，已终止该任务。当前工作台图片仍保留，请重新开始。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or Win32Exception or System.Text.Json.JsonException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException("长截图处理进程已退出，当前工作台图片仍保留。请重新开始。");
        }
        finally { Volatile.Write(ref exchanging, 0); }
    }

    private static void ValidateFrame(CaptureFrame frame)
    {
        WorkerWire.ValidateImage(frame.Width, frame.Height, frame.Bgra32.Length);
        if (frame.Stride != frame.Width * 4) throw new InvalidDataException("长截图像素行必须连续。");
    }

    private ScrollProgress ReadProgress(WorkerPacket<WorkerResponse> packet, bool reverting = false)
    {
        try
        {
            ScrollUpdate update = packet.Message.Scroll ?? throw new InvalidDataException("SCROLL_RESULT_MISSING");
            if (update.Width != frameWidth || update.Height < frameHeight || update.Height > 16384 ||
                (long)update.Width * update.Height > WorkerWire.MaxPixels || update.FrameCount is < 1 or > 100 ||
                update.ViewTop < 0 || update.ViewTop > update.Height - frameHeight ||
                update.Code == "Revisited" && (update.Accepted || update.AddedRows != 0) ||
                update.Code == "Prepended" && (!update.Accepted || update.ViewTop != 0 || update.AddedRows == 0) ||
                update.AddedRows < 0 || update.AddedRows > frameHeight - 24 || update.HeaderRows < 0 || update.FooterRows < 0 ||
                (long)update.HeaderRows + update.FooterRows >= frameHeight - 24 ||
                packet.Message.Width is < 1 or > 320 || packet.Message.Height is < 1 or > 640)
                throw new InvalidDataException("SCROLL_RESULT_LIMIT");
            if (Progress is { } previous)
            {
                bool valid = reverting ? update.Code == "Reverted" && !update.Accepted && update.AddedRows == 0 &&
                    update.FrameCount == previous.FrameCount - 1 && update.Height < previous.Height &&
                    previous.Height - update.Height <= frameHeight - 24 :
                    update.Height == previous.Height + update.AddedRows &&
                    update.FrameCount == previous.FrameCount + (update.Accepted ? 1 : 0) && (update.Accepted || update.AddedRows == 0);
                if (!valid) throw new InvalidDataException("SCROLL_RESULT_ORDER");
            }
            return new(update.Accepted, update.CanContinue, update.Width, update.Height, update.FrameCount,
                update.AddedRows, update.HeaderRows, update.FooterRows, Describe(update.Code), ReadImage(packet), update.CanUndo, update.Code, update.ViewTop);
        }
        finally { CryptographicOperations.ZeroMemory(packet.Pixels); }
    }

    private static BitmapSource ReadImage(WorkerPacket<WorkerResponse> packet)
    {
        try
        {
            WorkerWire.ValidateImage(packet.Message.Width, packet.Message.Height, packet.Pixels.Length);
            var image = BitmapSource.Create(packet.Message.Width, packet.Message.Height, 96, 96, PixelFormats.Bgra32,
                null, packet.Pixels, checked(packet.Message.Width * 4));
            image.Freeze(); return image;
        }
        finally { CryptographicOperations.ZeroMemory(packet.Pixels); }
    }

    private static string Describe(string code) => code switch
    {
        "Reverted" => "已撤回最后一段。请滚回上次取景位置后重新采集。",
        "Prepended" => "已向上补齐新内容，可以继续上滚或向下接续。",
        "Revisited" => "当前画面已截过，未重复添加。继续滚动可补齐两端。",
        "Ready" => "首帧已保存到内存，可以开始滚动。",
        "Appended" => "重叠验证通过，已追加新的内容。",
        "NoMovement" => "画面没有移动：可能已到底，或目标未响应滚动。可手动滚动后重试，也可完成现有部分。",
        "AmbiguousOverlap" or "InsufficientTexture" => "画面纹理不足或重复，无法确定接缝。已暂停，请缩小滚动距离后重试。",
        "DynamicContent" => "重叠区域不一致，已暂停。请等待动态内容稳定，或手动指定固定头尾后重试。",
        "FixedEdgesUncertain" or "FixedEdgesChanged" => "固定头尾无法可靠确认或已经变化。请完成现有部分，重新选择区域或指定固定头尾。",
        "ReverseScroll" => "检测到反向滚动，未追加。请向下滚动后重试。",
        "HorizontalShift" => "检测到横向位移，未追加。请恢复原位置或重新选择区域。",
        "FrameSizeChanged" => "画面尺寸变化，未追加。请重新选择区域。",
        "LimitExceeded" => "已达到帧数、长度或像素上限。可完成现有部分，再开始下一段。",
        "NoOverlap" => "没有找到可靠重叠。请减小滚动距离，恢复到与预览末端重叠的位置后重试。",
        _ => "本帧未通过拼接检查，现有有效部分保留。"
    };

    private void Kill()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); Kill(); job.Dispose();
        try
        {
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception error) when (error is TimeoutException or InvalidOperationException or Win32Exception) { }
            try { await drain.ConfigureAwait(false); } catch (Exception) { }
        }
        finally { process.Dispose(); lifetime.Dispose(); WorkerClient.Gate.Release(); }
    }
}
