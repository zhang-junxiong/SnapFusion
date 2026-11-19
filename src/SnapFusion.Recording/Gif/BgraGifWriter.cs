using System.Runtime.Versioning;
using System.Security.Cryptography;
using SnapFusion.Recording.Png;

namespace SnapFusion.Recording.Gif;

public sealed record GifRecordingLimits
{
    public int MaxPixels { get; init; } = 16 * 1024 * 1024;
    public int MaxFrames { get; init; } = 36_000;
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromHours(1);
    public long MaxOutputBytes { get; init; } = 512L * 1024 * 1024;
    internal void Validate()
    {
        if (MaxPixels is < 1 or > 16 * 1024 * 1024 || MaxFrames is < 1 or > 100_000 ||
            MaxDuration <= TimeSpan.Zero || MaxDuration > TimeSpan.FromHours(24) || MaxOutputBytes is < 1 or > 2L * 1024 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(GifRecordingLimits));
    }
}

/// <summary>Streaming GIF with exact low-color frames and adaptive 256-color quantization. Straight BGRA alpha is composited on white; input is never changed.</summary>
[SupportedOSPlatform("windows")]
public sealed class BgraGifWriter : IDisposable
{
    private readonly NativeGifWriter native;
    private readonly GifRecordingLimits limits;
    private readonly byte[] indexed;
    private readonly uint[] colors = new uint[256];
    private readonly Dictionary<uint, byte> colorIndices = new(256);
    private byte[]? opaque, previousOpaque;
    private bool previousComplex;
    private long requestedTicks, encodedCentiseconds;
    private bool completed, disposed;
    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; private set; }
    public TimeSpan Duration => TimeSpan.FromTicks(encodedCentiseconds * TimeSpan.TicksPerMillisecond * 10);
    public long OutputBytes => native.OutputBytes;

    public BgraGifWriter(string temporaryPath, int width, int height, GifRecordingLimits? limits = null, ushort loopCount = 0)
    {
        this.limits = limits ?? new GifRecordingLimits(); this.limits.Validate();
        if (width is < 1 or > ushort.MaxValue || height is < 1 or > ushort.MaxValue || (long)width * height > this.limits.MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(width));
        Width = width; Height = height; indexed = new byte[checked(width * height)];
        native = new NativeGifWriter(temporaryPath, width, height, this.limits.MaxOutputBytes, loopCount);
    }

    public void AppendFrame(byte[] bgra32, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this); native.CheckThread();
        if (completed) throw new InvalidOperationException("GIF_ALREADY_COMPLETED");
        ArgumentNullException.ThrowIfNull(bgra32); cancellationToken.ThrowIfCancellationRequested();
        if (bgra32.Length != indexed.Length * 4) throw new ArgumentException("GIF_BGRA_LENGTH", nameof(bgra32));
        if (duration <= TimeSpan.Zero || duration > limits.MaxDuration || requestedTicks > limits.MaxDuration.Ticks - duration.Ticks)
            throw new InvalidDataException("GIF_DURATION_BUDGET");
        if (FrameCount >= limits.MaxFrames) throw new InvalidDataException("GIF_FRAME_BUDGET");
        long nextTicks = checked(requestedTicks + duration.Ticks);
        long nextCentiseconds = nextTicks / (TimeSpan.TicksPerMillisecond * 10);
        long delay = nextCentiseconds - encodedCentiseconds;
        if (delay is < 1 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(duration), "GIF_DELAY_RANGE");
        colorIndices.Clear(); bool exact = true;
        for (int i = 0; i < indexed.Length; i++)
        {
            if ((i & 16383) == 0) cancellationToken.ThrowIfCancellationRequested();
            int p = i * 4, alpha = bgra32[p + 3];
            uint color = 0xff000000u | (uint)Composite(bgra32[p + 2], alpha) << 16 |
                (uint)Composite(bgra32[p + 1], alpha) << 8 | (uint)Composite(bgra32[p], alpha);
            if (!colorIndices.TryGetValue(color, out byte index))
            {
                if (colorIndices.Count == 256) { exact = false; break; }
                index = (byte)colorIndices.Count; colorIndices.Add(color, index); colors[index] = color;
            }
            indexed[i] = index;
        }
        byte[]? current = null;
        if (!exact)
        {
            bool allOpaque = true;
            for (int i = 0; i < indexed.Length; i++)
            {
                if ((i & 16383) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (bgra32[i * 4 + 3] != 255) { allOpaque = false; break; }
            }
            if (allOpaque) current = bgra32;
            else
            {
                opaque ??= new byte[bgra32.Length];
                for (int i = 0; i < indexed.Length; i++)
                {
                    if ((i & 16383) == 0) cancellationToken.ThrowIfCancellationRequested();
                    int p = i * 4, alpha = bgra32[p + 3];
                    for (int channel = 0; channel < 3; channel++) opaque[p + channel] = (byte)Composite(bgra32[p + channel], alpha);
                    opaque[p + 3] = 255;
                }
                current = opaque;
            }
            previousOpaque ??= new byte[bgra32.Length];
        }
        cancellationToken.ThrowIfCancellationRequested();
        native.Append(indexed, colors, colorIndices.Count, current,
            !exact && previousComplex ? previousOpaque : null, (ushort)delay, cancellationToken);
        // Own the accepted snapshot: the caller may clear or reuse its input as soon as AppendFrame returns.
        if (current is not null) current.CopyTo(previousOpaque!, 0);
        previousComplex = !exact;
        requestedTicks = nextTicks; encodedCentiseconds = nextCentiseconds; FrameCount++;
    }

    public void Complete(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this); native.CheckThread(); cancellationToken.ThrowIfCancellationRequested();
        if (completed) return;
        if (FrameCount == 0) throw new InvalidOperationException("GIF_NO_FRAMES");
        native.Complete(cancellationToken); completed = true;
    }

    public void Dispose()
    {
        if (disposed) return; native.CheckThread();
        try { native.Dispose(); }
        finally
        {
            if (opaque is not null) CryptographicOperations.ZeroMemory(opaque);
            if (previousOpaque is not null) CryptographicOperations.ZeroMemory(previousOpaque);
            disposed = true;
        }
    }
    private static int Composite(int channel, int alpha) => (channel * alpha + 255 * (255 - alpha) + 127) / 255;
}
