using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Capture;

namespace SnapFusion.App.Services;

/// <summary>
/// Bounded, serial background stitching. Candidate frames, offsets and history become visible together
/// only after preview generation succeeds. The UI never copies or composes full-resolution frames.
/// </summary>
internal sealed class ManualStitchSession : IScrollWindowSession
{
    public const int MaximumFrames = 100;
    public const int MaximumPixels = 16_777_216;
    public const int DimensionLimit = 16_384;
    public const long MaximumRawFrameBytes = 128L * 1024 * 1024;
    private const int PreviewWidth = 320, PreviewHeight = 640, MaximumHistory = 100;
    private readonly int width, frameHeight;
    private readonly long maximumRawFrameBytes;
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private SessionState? state;
    private int disposed;

    private SessionState Snapshot => Volatile.Read(ref state) ?? throw new ObjectDisposedException(nameof(ManualStitchSession));
    public ScrollProgress Progress => Snapshot.Progress;
    public int SeamCount => Snapshot.Offsets.Length;
    public int FrameHeight => frameHeight;
    public IReadOnlyList<int> Offsets => Array.AsReadOnly(Snapshot.Offsets);
    internal long RawFrameBytes => Snapshot.RawBytes;

    private ManualStitchSession(int width, int height, long maximumRawFrameBytes)
    {
        this.width = width; frameHeight = height; this.maximumRawFrameBytes = maximumRawFrameBytes;
        lifetimeToken = lifetime.Token;
    }

    public static async Task<ManualStitchSession> CreateAsync(CaptureFrame firstFrame,
        CancellationToken cancellationToken = default, long maximumRawFrameBytes = MaximumRawFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(firstFrame);
        ValidateBounds(firstFrame);
        if (maximumRawFrameBytes is < 1 or > MaximumRawFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumRawFrameBytes));
        var session = new ManualStitchSession(firstFrame.Width, firstFrame.Height, maximumRawFrameBytes);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                long bytes = checked((long)firstFrame.Width * firstFrame.Height * 4);
                session.ValidateRawBudget(bytes);
                byte[] owned = Copy(firstFrame, cancellationToken);
                try
                {
                    var initial = session.BuildState([owned], [], [], [], bytes, 0,
                        "已记录第 1 帧。可继续滚动后手动添加，或调整接缝后完成。", cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    Volatile.Write(ref session.state, initial);
                }
                catch { CryptographicOperations.ZeroMemory(owned); throw; }
            }, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch { await session.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken) => ChangeAsync((current, token) =>
    {
        ArgumentNullException.ThrowIfNull(frame);
        ValidateBounds(frame);
        if (frame.Width != width || frame.Height != frameHeight)
            throw new InvalidDataException("手工拼接各帧尺寸必须一致。");
        if (current.Frames.Length >= MaximumFrames)
            throw new InvalidDataException("手工拼接已达帧数上限（100 帧），可完成已有部分。");
        long bytes = checked(current.RawBytes + (long)width * frameHeight * 4);
        ValidateRawBudget(bytes);
        int[] offsets = [.. current.Offsets, 0];
        _ = ComposeHeight(offsets); // Reject before taking another owned copy.
        byte[] owned = Copy(frame, token);
        try
        {
            byte[][] frames = [.. current.Frames, owned];
            return BuildState(frames, offsets, [], [], bytes, frameHeight,
                $"已记录第 {frames.Length} 帧。默认无重叠；可用下方滑杆调整每条接缝。", token);
        }
        catch { CryptographicOperations.ZeroMemory(owned); throw; }
    }, cancellationToken);

    public Task<ScrollProgress> UndoLastAppendAsync(CancellationToken token) => ChangeAsync((current, cancellation) =>
    {
        if (current.Frames.Length < 2) return current;
        return BuildState(current.Frames[..^1], current.Offsets[..^1], [], [],
            current.RawBytes - current.Frames[^1].LongLength, 0, "已撤回最后一帧，可重新采集接缝。", cancellation);
    }, token);

    public Task<ScrollProgress> SetSeamAsync(int seam, int offset, CancellationToken cancellationToken = default) => ChangeAsync((current, token) =>
    {
        if (seam < 0 || seam >= current.Offsets.Length) throw new ArgumentOutOfRangeException(nameof(seam));
        if (offset < 0 || offset >= frameHeight)
            throw new ArgumentOutOfRangeException(nameof(offset), "接缝重叠行数须在 0 到帧高减 1 之间。");
        if (current.Offsets[seam] == offset) return current;
        int[] offsets = (int[])current.Offsets.Clone(); offsets[seam] = offset;
        return BuildState(current.Frames, offsets, Push(current.Undo, current.Offsets), [], current.RawBytes, 0,
            $"第 {seam + 1} 条接缝调整为重叠 {offset} 行。", token);
    }, cancellationToken);

    public Task<ScrollProgress> UndoSeamAsync(CancellationToken cancellationToken = default) => ChangeAsync((current, token) =>
        current.Undo.Length == 0 ? current with { Progress = current.Progress with { Message = "没有可撤销的接缝调整。" } } :
            BuildState(current.Frames, current.Undo[^1], current.Undo[..^1], Push(current.Redo, current.Offsets), current.RawBytes, 0,
                "已撤销接缝调整。", token), cancellationToken);

    public Task<ScrollProgress> RedoSeamAsync(CancellationToken cancellationToken = default) => ChangeAsync((current, token) =>
        current.Redo.Length == 0 ? current with { Progress = current.Progress with { Message = "没有可重做的接缝调整。" } } :
            BuildState(current.Frames, current.Redo[^1], Push(current.Undo, current.Offsets), current.Redo[..^1], current.RawBytes, 0,
                "已重做接缝调整。", token), cancellationToken);

    public Task<ScrollProgress> ResetSeamsAsync(CancellationToken cancellationToken = default) => ChangeAsync((current, token) =>
        current.Offsets.All(value => value == 0) ? current :
            BuildState(current.Frames, new int[current.Offsets.Length], Push(current.Undo, current.Offsets), [], current.RawBytes, 0,
                "已把全部接缝重置为无重叠。", token), cancellationToken);

    public Task<BitmapSource> FinishAsync(CancellationToken cancellationToken) => SnapshotAsync(cancellationToken);

    public Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken) => RunAsync((current, token) =>
    {
        int height = ComposeHeight(current.Offsets);
        byte[] pixels = new byte[checked(height * width * 4)];
        try
        {
            int position = 0;
            for (int frame = 0; frame < current.Frames.Length; frame++)
            {
                int start = frame == 0 ? 0 : current.Offsets[frame - 1];
                for (int row = start; row < frameHeight; row++)
                {
                    token.ThrowIfCancellationRequested();
                    Buffer.BlockCopy(current.Frames[frame], row * width * 4, pixels, position, width * 4);
                    position += width * 4;
                }
            }
            token.ThrowIfCancellationRequested();
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            image.Freeze(); token.ThrowIfCancellationRequested();
            return image;
        }
        finally { CryptographicOperations.ZeroMemory(pixels); }
    }, cancellationToken);

    private Task<ScrollProgress> ChangeAsync(Func<SessionState, CancellationToken, SessionState> change, CancellationToken cancellationToken) =>
        RunAsync((current, token) =>
        {
            SessionState next = change(current, token);
            try { token.ThrowIfCancellationRequested(); }
            catch
            {
                for (int i = current.Frames.Length; i < next.Frames.Length; i++) CryptographicOperations.ZeroMemory(next.Frames[i]);
                throw;
            }
            Volatile.Write(ref state, next);
            for (int i = next.Frames.Length; i < current.Frames.Length; i++) CryptographicOperations.ZeroMemory(current.Frames[i]);
            return next.Progress;
        }, cancellationToken);

    private async Task<T> RunAsync<T>(Func<SessionState, CancellationToken, T> action, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetimeToken);
        await operation.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                linked.Token.ThrowIfCancellationRequested();
                return action(Snapshot, linked.Token);
            }, linked.Token).ConfigureAwait(false);
        }
        finally { operation.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        await operation.WaitAsync().ConfigureAwait(false);
        try
        {
            var previous = Interlocked.Exchange(ref state, null);
            if (previous is not null)
                await Task.Run(() => { foreach (byte[] frame in previous.Frames) CryptographicOperations.ZeroMemory(frame); }).ConfigureAwait(false);
            lifetime.Dispose();
        }
        finally { operation.Release(); }
    }

    private SessionState BuildState(byte[][] frames, int[] offsets, int[][] undo, int[][] redo, long bytes,
        int addedRows, string message, CancellationToken token)
    {
        int height = ComposeHeight(offsets);
        BitmapSource preview = Preview(frames, offsets, height, token);
        bool canContinue = frames.Length < MaximumFrames && bytes + (long)width * frameHeight * 4 <= maximumRawFrameBytes;
        if (!canContinue) message += " 已达到原始帧内存或帧数上限，可继续调整接缝并完成已有部分。";
        var progress = new ScrollProgress(true, canContinue, width, height, frames.Length, addedRows, 0, 0, message, preview, frames.Length > 1);
        return new(frames, offsets, undo, redo, bytes, progress);
    }

    private int ComposeHeight(int[] offsets)
    {
        long total = frameHeight;
        foreach (int offset in offsets) total += frameHeight - offset;
        if (total > DimensionLimit || total * width > MaximumPixels)
            throw new InvalidDataException("手工拼接结果超出像素或高度上限；原有结果已保留。请增大重叠或分成多段。");
        return (int)total;
    }

    // Sample the selected rows directly. Seam adjustment does not allocate a full composed raster.
    private BitmapSource Preview(byte[][] frames, int[] offsets, int height, CancellationToken token)
    {
        double ratio = Math.Min(1, Math.Min(PreviewWidth / (double)width, PreviewHeight / (double)height));
        int previewWidth = Math.Max(1, (int)Math.Floor(width * ratio));
        int previewHeight = Math.Max(1, (int)Math.Floor(height * ratio));
        byte[] scaled = new byte[previewWidth * previewHeight * 4];
        try
        {
            int frame = 0, start = 0, end = frameHeight;
            for (int y = 0; y < previewHeight; y++)
            {
                token.ThrowIfCancellationRequested();
                int composedY = (int)((2L * y + 1) * height / (2L * previewHeight));
                while (composedY >= end)
                {
                    start = end; frame++;
                    end += frameHeight - offsets[frame - 1];
                }
                int sourceY = composedY - start + (frame == 0 ? 0 : offsets[frame - 1]);
                for (int x = 0; x < previewWidth; x++)
                {
                    int sourceX = (int)((2L * x + 1) * width / (2L * previewWidth));
                    Buffer.BlockCopy(frames[frame], (sourceY * width + sourceX) * 4, scaled, (y * previewWidth + x) * 4, 4);
                }
            }
            var image = BitmapSource.Create(previewWidth, previewHeight, 96, 96, PixelFormats.Bgra32, null, scaled, previewWidth * 4);
            image.Freeze(); return image;
        }
        finally { CryptographicOperations.ZeroMemory(scaled); }
    }

    // Histories are oldest-first immutable snapshots; discard the oldest, never the latest edit.
    private static int[][] Push(int[][] history, int[] snapshot) =>
        [.. history.Skip(Math.Max(0, history.Length - MaximumHistory + 1)), snapshot];

    private void ValidateRawBudget(long bytes)
    {
        if (bytes > maximumRawFrameBytes)
            throw new InvalidDataException("手工拼接已达到原始帧内存上限（128 MiB）；已有结果保留，请完成后再开始下一段。");
    }

    private static byte[] Copy(CaptureFrame frame, CancellationToken token)
    {
        int rowBytes = checked(frame.Width * 4);
        byte[] copy = new byte[checked(rowBytes * frame.Height)];
        try
        {
            for (int row = 0; row < frame.Height; row++)
            {
                token.ThrowIfCancellationRequested();
                Buffer.BlockCopy(frame.Bgra32, row * frame.Stride, copy, row * rowBytes, rowBytes);
            }
            return copy;
        }
        catch { CryptographicOperations.ZeroMemory(copy); throw; }
    }

    private static void ValidateBounds(CaptureFrame frame)
    {
        if (frame.Width < 1 || frame.Height < 1 || frame.Width > DimensionLimit || frame.Height > DimensionLimit ||
            (long)frame.Width * frame.Height > MaximumPixels)
            throw new ArgumentException("手工拼接帧必须是不超过像素上限的 BGRA32 图像。", nameof(frame));
    }

    private sealed record SessionState(byte[][] Frames, int[] Offsets, int[][] Undo, int[][] Redo,
        long RawBytes, ScrollProgress Progress);
}

