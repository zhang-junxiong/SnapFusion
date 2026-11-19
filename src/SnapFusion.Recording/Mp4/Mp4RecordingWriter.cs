using System.Runtime.Versioning;

namespace SnapFusion.Recording.Mp4;

/// <summary>
/// Synchronous software H.264/MP4 encoding for an isolated worker. Construct, use and dispose
/// on the same MTA thread; do not call from UI or resume these calls on arbitrary async threads.
/// Creates a new file atomically and never replaces an existing path. Dispose does not finalize
/// a cancelled/failed recording or delete files; the owning job store controls cleanup/publication.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class Mp4RecordingWriter : IDisposable
{
    public const int MaximumPixels = 16_777_216;
    public const int MaximumDimension = 16_384;
    public const int MaximumFrameBytes = 64 * 1024 * 1024;
    private readonly int ownerThread;
    private readonly int frameBytes;
    private readonly int width, height, nv12Bytes;
    private MfNative.Com? writer;
    private MfNative.Com? byteStream;
    private uint streamIndex;
    private long previousEnd;
    private bool comStarted, mediaStarted, disposed, faulted;

    public int FrameCount { get; private set; }
    public bool IsCompleted { get; private set; }

    public Mp4RecordingWriter(string outputPath, int width, int height, int fps, int bitrate)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || outputPath.Contains('\0') || !Path.IsPathFullyQualified(outputPath))
            throw new ArgumentException("MP4 输出必须是完整的本地文件路径。", nameof(outputPath));
        if (width is < 2 or > MaximumDimension || (width & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "MP4 宽度必须为范围内的偶数。");
        if (height is < 2 or > MaximumDimension || (height & 1) != 0 || (long)width * height > MaximumPixels)
            throw new ArgumentOutOfRangeException(nameof(height), "MP4 高度必须为范围内的偶数，且总像素不能超限。");
        if (fps is < 1 or > 60) throw new ArgumentOutOfRangeException(nameof(fps), "MP4 帧率必须为 1–60。");
        if (bitrate is < 64_000 or > 100_000_000) throw new ArgumentOutOfRangeException(nameof(bitrate), "MP4 码率超出允许范围。");
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            throw new InvalidOperationException("MP4 编码必须在独立 MTA 线程中执行。");
        ownerThread = Environment.CurrentManagedThreadId;
        frameBytes = checked(width * height * 4);
        this.width = width; this.height = height; nv12Bytes = checked(width * height * 3 / 2);
        try
        {
            MfNative.Check(MfNative.CoInitializeEx(0, 0), Mp4RecordingError.ComponentUnavailable); comStarted = true;
            MfNative.Check(MfNative.MFStartup(0x20070, 0), Mp4RecordingError.ComponentUnavailable); mediaStarted = true;
            int hr = MfNative.MFCreateFile(2, 1, 0, outputPath, out nint file); byteStream = new(file);
            CheckPointer(hr, file, Mp4RecordingError.OutputUnavailable);
            using var attributes = MfNative.NewAttributes();
            MfNative.Set32(attributes, MfNative.Hardware, 0); MfNative.Set32(attributes, MfNative.DisableThrottling, 0);
            MfNative.Set32(attributes, new Guid("98d5b065-1374-4847-8d5d-31520fee7156"), 1);
            MfNative.SetGuid(attributes, MfNative.ContainerType, MfNative.Mpeg4);
            hr = MfNative.MFCreateSinkWriterFromURL(null, file, attributes.Pointer, out nint sink); writer = new(sink);
            CheckPointer(hr, sink, Mp4RecordingError.EncoderUnavailable);
            using var output = CreateVideoType(MfNative.H264, width, height, fps);
            MfNative.Set32(output, MfNative.BitRate, (uint)bitrate); MfNative.Set32(output, MfNative.Profile, 66);
            uint index;
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)MfNative.Slot(sink, (int)MfNative.Sink.AddStream))(sink, output.Pointer, &index), Mp4RecordingError.EncoderUnavailable);
            streamIndex = index;
            using var input = CreateVideoType(new Guid("3231564e-0000-0010-8000-00aa00389b71"), width, height, fps);
            MfNative.Set32(input, MfNative.Stride, (uint)width); MfNative.Set32(input, MfNative.Independent, 1);
            using var encoderParameters = MfNative.NewAttributes();
            // Bound software encoder fan-out on many-core PCs and retain native backpressure.
            MfNative.Set32(encoderParameters, new Guid("b0c8bf60-16f7-4951-a30b-1db1609293d6"), 2);
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)MfNative.Slot(sink, (int)MfNative.Sink.SetInputMediaType))(sink, streamIndex, input.Pointer, encoderParameters.Pointer), Mp4RecordingError.EncoderUnavailable);
            MfNative.Check(MfNative.Call(writer, (int)MfNative.Sink.BeginWriting), Mp4RecordingError.EncoderUnavailable);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            ReleaseNative(); throw new Mp4RecordingException(Mp4RecordingError.ComponentUnavailable, error.HResult);
        }
        catch { ReleaseNative(); throw; }
    }

    /// <summary>
    /// Copies packed top-down BGRA/BGRX before returning; H.264 drops alpha. Caller must not mutate
    /// during this call. Timestamps are 100 ns, nonnegative and nonoverlapping; gaps remain gaps.
    /// Pause removal is the caller's timeline policy, never inferred or compressed here.
    /// </summary>
    public void AppendBgra(byte[] pixels, long timestamp100ns, long duration100ns)
    {
        EnsureWritable(); ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != frameBytes) throw new ArgumentException("MP4 帧缓冲区尺寸不匹配。", nameof(pixels));
        if (timestamp100ns < 0 || duration100ns <= 0 || timestamp100ns > long.MaxValue - duration100ns)
            throw new ArgumentOutOfRangeException(nameof(timestamp100ns), "MP4 帧时间戳或时长无效。");
        if (FrameCount > 0 && timestamp100ns < previousEnd)
            throw new ArgumentException("MP4 帧时间不能回退或重叠。", nameof(timestamp100ns));
        if (FrameCount == int.MaxValue) throw new InvalidOperationException("MP4 帧计数已达到上限。");
        try
        {
            int hr = MfNative.MFCreateMemoryBuffer((uint)nv12Bytes, out nint bufferPointer);
            using var buffer = new MfNative.Com(bufferPointer); CheckPointer(hr, bufferPointer, Mp4RecordingError.WriteFailed);
            byte* data; uint maximum, current;
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)MfNative.Slot(bufferPointer, (int)MfNative.Buffer.Lock))(bufferPointer, &data, &maximum, &current), Mp4RecordingError.WriteFailed);
            try
            {
                if (data == null || maximum < nv12Bytes) throw new Mp4RecordingException(Mp4RecordingError.WriteFailed, unchecked((int)0x80004003));
                ConvertToNv12(pixels, new Span<byte>(data, nv12Bytes));
            }
            finally { MfNative.Check(MfNative.Call(buffer, (int)MfNative.Buffer.Unlock), Mp4RecordingError.WriteFailed); }
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)MfNative.Slot(bufferPointer, (int)MfNative.Buffer.SetCurrentLength))(bufferPointer, (uint)nv12Bytes), Mp4RecordingError.WriteFailed);
            hr = MfNative.MFCreateSample(out nint samplePointer);
            using var sample = new MfNative.Com(samplePointer); CheckPointer(hr, samplePointer, Mp4RecordingError.WriteFailed);
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)MfNative.Slot(samplePointer, (int)MfNative.Sample.AddBuffer))(samplePointer, bufferPointer), Mp4RecordingError.WriteFailed);
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)MfNative.Slot(samplePointer, (int)MfNative.Sample.SetSampleTime))(samplePointer, timestamp100ns), Mp4RecordingError.WriteFailed);
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)MfNative.Slot(samplePointer, (int)MfNative.Sample.SetSampleDuration))(samplePointer, duration100ns), Mp4RecordingError.WriteFailed);
            nint sink = writer!.Pointer;
            MfNative.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)MfNative.Slot(sink, (int)MfNative.Sink.WriteSample))(sink, streamIndex, samplePointer), Mp4RecordingError.WriteFailed);
            previousEnd = timestamp100ns + duration100ns; FrameCount++;
        }
        catch { faulted = true; ReleaseOutput(); throw; }
    }

    /// <summary>Finalizes only a nonempty successful stream and closes its output handle.</summary>
    public void Complete()
    {
        EnsureWritable();
        if (FrameCount == 0) throw new InvalidOperationException("没有可完成的 MP4 帧。");
        try
        {
            MfNative.Check(MfNative.Call(writer!, (int)MfNative.Sink.Finalize), Mp4RecordingError.FinalizeFailed);
            // Successful synchronous Finalize completes the sink and can already close its
            // byte stream. File-backed IMFByteStream returns E_INVALIDARG on a second Close;
            // release the completed sink/stream rather than reporting cleanup as encode failure.
            writer!.Dispose(); writer = null;
            byteStream!.Dispose(); byteStream = null; IsCompleted = true;
        }
        catch { faulted = true; ReleaseOutput(); throw; }
    }

    public void Dispose()
    {
        if (disposed) return;
        EnsureThread(); disposed = true; ReleaseNative();
    }

    private void EnsureThread()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("MP4 编码对象必须由创建它的同一 MTA 线程调用和释放。");
    }
    private void ConvertToNv12(ReadOnlySpan<byte> bgra, Span<byte> nv12)
    {
        // BT.601 limited-range, 2x2 box-filtered chroma. Native NV12 avoids the implicit
        // RGB video processor that otherwise converts irregular capture times to fixed FPS.
        int chroma = width * height;
        for (int y = 0; y < height; y += 2)
        for (int x = 0; x < width; x += 2)
        {
            int r = 0, g = 0, b = 0;
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int pixel = (y + dy) * width + x + dx, p = pixel * 4;
                int blue = bgra[p], green = bgra[p + 1], red = bgra[p + 2];
                nv12[pixel] = (byte)(((66 * red + 129 * green + 25 * blue + 128) >> 8) + 16);
                r += red; g += green; b += blue;
            }
            r = (r + 2) / 4; g = (g + 2) / 4; b = (b + 2) / 4;
            int uv = chroma + (y / 2) * width + x;
            nv12[uv] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
            nv12[uv + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
        }
    }
    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(disposed, this); EnsureThread();
        if (IsCompleted || faulted) throw new InvalidOperationException("MP4 录制已完成或失败，不能继续写入。");
    }
    private void ReleaseOutput()
    {
        writer?.Dispose(); writer = null;
        if (byteStream is { Pointer: not 0 }) _ = MfNative.Call(byteStream, (int)MfNative.ByteStream.Close);
        byteStream?.Dispose(); byteStream = null;
    }
    private void ReleaseNative()
    {
        ReleaseOutput();
        if (mediaStarted) { _ = MfNative.MFShutdown(); mediaStarted = false; }
        if (comStarted) { MfNative.CoUninitialize(); comStarted = false; }
    }
    private static void CheckPointer(int hr, nint pointer, Mp4RecordingError code)
    {
        MfNative.Check(hr, code);
        if (pointer == 0) throw new Mp4RecordingException(code, unchecked((int)0x80004003));
    }
    private static MfNative.Com CreateVideoType(Guid subtype, int width, int height, int fps)
    {
        var type = MfNative.NewType();
        try
        {
            MfNative.SetGuid(type, MfNative.Major, MfNative.Video); MfNative.SetGuid(type, MfNative.Subtype, subtype);
            MfNative.Set64(type, MfNative.FrameSize, MfNative.Ratio((uint)width, (uint)height));
            MfNative.Set64(type, MfNative.FrameRate, MfNative.Ratio((uint)fps, 1));
            MfNative.Set64(type, MfNative.Aspect, MfNative.Ratio(1, 1)); MfNative.Set32(type, MfNative.Interlace, 2);
            // Match the explicit BT.601 limited-range conversion, including HD recordings.
            MfNative.Set32(type, new Guid("3e23d450-2c75-4d25-a00e-b91670d12327"), 2);
            MfNative.Set32(type, new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11"), 2);
            return type;
        }
        catch { type.Dispose(); throw; }
    }
}
