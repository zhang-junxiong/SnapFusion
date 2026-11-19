using System.IO;
using System.Runtime.InteropServices;
using SnapFusion.Recording.Mp4;

namespace SnapFusion.Tests.Integration;

public sealed class RecordingMp4Tests
{
    private const int Width = 640, Height = 360;
    private const long Tick = 1_000_000;

    [Theory]
    [InlineData("regular")]
    [InlineData("pause-removed")]
    [InlineData("dropped-frames")]
    public Task ActualH264DecodingPreservesFrameIdentityAndCallerTimeline(string scenario) => OnMta(() =>
    {
        using var directory = new TestDirectory(); string path = directory.File("video.mp4");
        long[] times = scenario switch
        {
            "dropped-frames" => [0, Tick, 4 * Tick, 5 * Tick, 9 * Tick, 10 * Tick],
            // The caller owns pause removal. Feed explicit capture-clock times with a 700 ms gap.
            "pause-removed" => Enumerable.Range(0, 12).Select(i => (i * Tick + (i > 5 ? 7 * Tick : 0)) - (i > 5 ? 7 * Tick : 0)).ToArray(),
            _ => Enumerable.Range(0, 20).Select(i => i * Tick).ToArray()
        };
        using (var writer = new Mp4RecordingWriter(path, Width, Height, 10, 2_000_000))
        {
            for (int index = 0; index < times.Length; index++) writer.AppendBgra(Fixture(index), times[index], Tick);
            writer.Complete(); Assert.True(writer.IsCompleted); Assert.Equal(times.Length, writer.FrameCount);
            // Successful Complete must close the native file before writer.Dispose.
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            byte[] box = new byte[8]; exclusive.ReadExactly(box); Assert.Equal("ftyp"u8.ToArray(), box[4..]);
        }
        Assert.Equal(times, Reader.EncodedTimes(path));
        Decoded decoded = Reader.Read(path);
        Assert.Equal(Width, decoded.Width); Assert.Equal(Height, decoded.Height);
        Assert.Equal(times.Length, decoded.Frames.Count);
        Assert.Equal(times, decoded.Frames.Select(frame => frame.Time).ToArray());
        Assert.Equal(times[^1] + Tick, decoded.Duration);
        for (int index = 0; index < decoded.Frames.Count; index++)
        {
            Assert.True(decoded.Frames[index].Duration > 0);
            AssertLossyFrame(Fixture(index), decoded.Frames[index].Pixels);
        }
        Assert.Equal(Tick, decoded.Frames[^1].Duration);
        if (scenario == "dropped-frames") Assert.True(decoded.Duration > times.Length * Tick);
    });

    [Fact]
    public Task EmptyCompletionAndInvalidFramesDoNotPoisonAValidRecording() => OnMta(() =>
    {
        using var directory = new TestDirectory(); string path = directory.File("validated.mp4");
        using var writer = new Mp4RecordingWriter(path, Width, Height, 10, 2_000_000);
        Assert.Throws<InvalidOperationException>(writer.Complete); Assert.False(writer.IsCompleted);
        Assert.Throws<ArgumentException>(() => writer.AppendBgra(new byte[4], 0, Tick));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendBgra(Fixture(0), -1, Tick));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendBgra(Fixture(0), 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AppendBgra(Fixture(0), long.MaxValue, Tick));
        Assert.Equal(0, writer.FrameCount);
        writer.AppendBgra(Fixture(0), 0, Tick);
        Assert.Throws<ArgumentException>(() => writer.AppendBgra(Fixture(1), 0, Tick));
        Assert.Throws<ArgumentException>(() => writer.AppendBgra(Fixture(1), Tick - 1, Tick));
        writer.AppendBgra(Fixture(1), Tick, Tick); writer.Complete();
        Assert.True(writer.IsCompleted); Assert.Equal(2, Reader.Read(path).Frames.Count);
        Assert.Throws<InvalidOperationException>(() => writer.AppendBgra(Fixture(2), 2 * Tick, Tick));
        Assert.Throws<InvalidOperationException>(writer.Complete);
    });

    [Fact]
    public Task ExistingDestinationAndMissingDirectoryFailWithoutLeakingPathsOrOverwriting() => OnMta(() =>
    {
        using var directory = new TestDirectory(); string existing = directory.File("private-name-existing.mp4");
        byte[] sentinel = [11, 22, 33, 44, 55]; System.IO.File.WriteAllBytes(existing, sentinel);
        var exists = Assert.Throws<Mp4RecordingException>(() => new Mp4RecordingWriter(existing, Width, Height, 10, 2_000_000));
        Assert.Equal(Mp4RecordingError.OutputUnavailable, exists.Code); Assert.True(exists.NativeHResult < 0);
        Assert.DoesNotContain(existing, exists.Message); Assert.Equal(sentinel, System.IO.File.ReadAllBytes(existing));
        string missing = directory.File("missing-private-subdirectory/output.mp4");
        var absent = Assert.Throws<Mp4RecordingException>(() => new Mp4RecordingWriter(missing, Width, Height, 10, 2_000_000));
        Assert.Equal(Mp4RecordingError.OutputUnavailable, absent.Code); Assert.DoesNotContain(missing, absent.Message);
        // Same MTA thread can create and decode after both partial constructor failures.
        string next = directory.File("next.mp4");
        using (var writer = new Mp4RecordingWriter(next, Width, Height, 10, 2_000_000))
        { writer.AppendBgra(Fixture(0), 0, Tick); writer.Complete(); }
        Assert.Single(Reader.Read(next).Frames);
    });

    [Fact]
    public Task DisposeWithoutCompleteReleasesOwnedFileAndNeverReportsSuccess() => OnMta(() =>
    {
        using var directory = new TestDirectory(); string path = directory.File("cancelled.mp4");
        var writer = new Mp4RecordingWriter(path, Width, Height, 10, 2_000_000);
        writer.AppendBgra(Fixture(0), 0, Tick); writer.Dispose(); writer.Dispose();
        Assert.False(writer.IsCompleted);
        Assert.Throws<ObjectDisposedException>(() => writer.AppendBgra(Fixture(1), Tick, Tick));
        Assert.Throws<ObjectDisposedException>(writer.Complete);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.CanWrite);
    });

    [Fact]
    public Task DifferentThreadCannotWriteOrUninitializeTheOwnersComApartment() => OnMta(() =>
    {
        using var directory = new TestDirectory();
        using var writer = new Mp4RecordingWriter(directory.File("thread.mp4"), Width, Height, 10, 2_000_000);
        Exception? writeError = null, disposeError = null;
        var other = new Thread(() =>
        {
            try { writer.AppendBgra(Fixture(0), 0, Tick); } catch (Exception error) { writeError = error; }
            try { writer.Dispose(); } catch (Exception error) { disposeError = error; }
        });
        other.SetApartmentState(ApartmentState.MTA); other.Start();
        Assert.True(other.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(writeError); Assert.IsType<InvalidOperationException>(disposeError);
        Assert.Equal(0, writer.FrameCount);
        writer.AppendBgra(Fixture(0), 0, Tick); writer.Complete(); Assert.True(writer.IsCompleted);
    });

    [Theory]
    [InlineData(641, 360, 10, 2_000_000)]
    [InlineData(640, 359, 10, 2_000_000)]
    [InlineData(16384, 16384, 10, 2_000_000)]
    [InlineData(640, 360, 61, 2_000_000)]
    [InlineData(640, 360, 10, 100_000_001)]
    public Task UnsupportedBoundsAreRejectedBeforeCreatingAFile(int width, int height, int fps, int bitrate) => OnMta(() =>
    {
        using var directory = new TestDirectory(); string path = directory.File("invalid.mp4");
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mp4RecordingWriter(path, width, height, fps, bitrate));
        Assert.False(System.IO.File.Exists(path));
    });

    [Fact]
    public async Task StaConstructorIsRejectedWithoutOpeningAnOutput()
    {
        using var directory = new TestDirectory(); string path = directory.File("sta.mp4");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Assert.Throws<InvalidOperationException>(() => new Mp4RecordingWriter(path, Width, Height, 10, 2_000_000)); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(System.IO.File.Exists(path));
    }

    private static async Task OnMta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Mp4RecordingException error)
            {
                completion.SetException(new InvalidOperationException($"MP4 fixture: {error.Code}, HRESULT 0x{error.NativeHResult:X8}.", error));
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "SnapFusion own Media Foundation fixture test" };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "SnapFusion-Mp4Tests-" + Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(root);
        public string File(string name) => Path.Combine(root, name);
        public void Dispose() => Directory.Delete(root, recursive: true);
    }

    private static byte[] Fixture(int number)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
        {
            int offset = (y * Width + x) * 4;
            pixels[offset] = (byte)(35 + number * 7); pixels[offset + 1] = (byte)(65 + y / 90 * 32);
            pixels[offset + 2] = (byte)(45 + x / 160 * 40); pixels[offset + 3] = 255;
            if (x is >= 40 and < 240 && y is >= 35 and < 125) pixels.AsSpan(offset, 3).Fill(240);
        }
        string[] digits = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001", "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"];
        string label = number.ToString("D3");
        for (int digit = 0; digit < 3; digit++) for (int row = 0; row < 5; row++) for (int column = 0; column < 3; column++)
            if (digits[label[digit] - '0'][row * 3 + column] == '1')
                for (int sy = 0; sy < 12; sy++) for (int sx = 0; sx < 12; sx++)
                    pixels.AsSpan(((50 + row * 12 + sy) * Width + 55 + digit * 55 + column * 12 + sx) * 4, 3).Fill(15);
        return pixels;
    }

    private static void AssertLossyFrame(byte[] expected, byte[] actual)
    {
        Assert.Equal(expected.Length, actual.Length); long total = 0; int[] histogram = new int[256];
        for (int i = 0; i < expected.Length; i += 4) for (int channel = 0; channel < 3; channel++)
        { int error = Math.Abs(expected[i + channel] - actual[i + channel]); total += error; histogram[error]++; }
        Assert.True(total / (double)(Width * Height * 3) <= 8, "Decoded frame exceeds fixed average RGB error tolerance.");
        Assert.True(histogram.Take(51).Sum() >= Width * Height * 3 * .99, "Decoded RGB p99 error exceeds 50.");
        for (int digit = 0; digit < 3; digit++) for (int row = 0; row < 5; row++) for (int column = 0; column < 3; column++)
        {
            int center = ((50 + row * 12 + 6) * Width + 55 + digit * 55 + column * 12 + 6) * 4;
            Assert.Equal(expected[center] + expected[center + 1] + expected[center + 2] < 384,
                actual[center] + actual[center + 1] + actual[center + 2] < 384);
        }
    }

    internal sealed record DecodedFrame(long Time, long Duration, byte[] Pixels);
    internal sealed record Decoded(int Width, int Height, long Duration, List<DecodedFrame> Frames);

    // Independent test-only SourceReader declarations. Does not use production encoder ABI helpers.
    internal static class Reader
    {
        internal static uint TrackTimeScale(string path)
        {
            byte[] file=System.IO.File.ReadAllBytes(path);
            return Find(0,file.Length) ?? throw new InvalidDataException("No MP4 media timescale.");
            uint? Find(int start,int end)
            {
                for(int position=start;position+8<=end;)
                {
                    int length=checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position,4)));
                    if(length<8||position+length>end)throw new InvalidDataException("Fixture MP4 box size.");
                    string type=System.Text.Encoding.ASCII.GetString(file,position+4,4);
                    if(type=="mdhd")
                    {
                        int offset=position+8+(file[position+8]==0?12:20);
                        if(offset+4>position+length)throw new InvalidDataException("Fixture mdhd.");
                        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset,4));
                    }
                    if(type is "moov" or "trak" or "mdia"){var result=Find(position+8,position+length);if(result is not null)return result;}
                    position+=length;
                }
                return null;
            }
        }
        private const uint Video = 0xfffffffc;
        private static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), VideoMajor = new("73646976-0000-0010-8000-00aa00389b71"), Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
        private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), Processing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"), DurationKey = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        public static long[] EncodedTimes(string path, int maximumFrames = 50)
        {
            if (maximumFrames is < 1 or > 18000) throw new ArgumentOutOfRangeException(nameof(maximumFrames));
            H(CoInitializeEx(0, 0)); bool started = false;
            try
            {
                H(MFStartup(0x20070, 0)); started = true;
                H(MFCreateSourceReaderFromURL(path, 0, out nint value)); using var reader = new Ptr(value);
                H(F<NativeType>(value, 5)(value, Video, 0, out nint typeValue)); using var type = new Ptr(typeValue);
                H(F<CurrentType>(value, 7)(value, Video, 0, typeValue));
                var times = new List<long>();
                for (int i = 0; i <= maximumFrames; i++)
                {
                    H(F<ReadSample>(value, 9)(value, Video, 0, out _, out uint flags, out long timestamp, out nint sampleValue));
                    using var sample = new Ptr(sampleValue);
                    if (sampleValue != 0) times.Add(timestamp);
                    Assert.Equal(0u, flags & 1);
                    if ((flags & 2) != 0) return times.ToArray();
                }
                throw new InvalidDataException("Native H264 fixture did not reach EOS.");
            }
            finally { if (started) H(MFShutdown()); CoUninitialize(); }
        }

        public static Decoded Read(string path)
        {
            H(CoInitializeEx(0, 0)); bool started = false;
            try
            {
                H(MFStartup(0x20070, 0)); started = true;
                H(MFCreateAttributes(out nint attributesValue, 4)); using var attributes = new Ptr(attributesValue);
                Guid processing = Processing; H(F<Set32>(attributesValue, 21)(attributesValue, ref processing, 1));
                H(MFCreateSourceReaderFromURL(path, attributesValue, out nint readerValue)); using var reader = new Ptr(readerValue);
                H(F<Selection>(readerValue, 4)(readerValue, 0xfffffffe, 0)); H(F<Selection>(readerValue, 4)(readerValue, Video, 1));
                H(F<NativeType>(readerValue, 5)(readerValue, Video, 0, out nint nativeValue)); using var native = new Ptr(nativeValue);
                Guid subtype = Subtype; H(F<GetGuid>(nativeValue, 10)(nativeValue, ref subtype, out Guid codec));
                Assert.Equal(new Guid("34363248-0000-0010-8000-00aa00389b71"), codec);
                H(MFCreateMediaType(out nint requestValue)); using var request = new Ptr(requestValue);
                Guid major = Major, videoMajor = VideoMajor, rgb = Rgb32;
                H(F<SetGuid>(requestValue, 24)(requestValue, ref major, ref videoMajor)); H(F<SetGuid>(requestValue, 24)(requestValue, ref subtype, ref rgb));
                H(F<CurrentType>(readerValue, 7)(readerValue, Video, 0, requestValue));
                H(F<GetCurrent>(readerValue, 6)(readerValue, Video, out nint actualValue)); using var actual = new Ptr(actualValue);
                Guid sizeKey = FrameSize, strideKey = Stride;
                H(F<Get64>(actualValue, 8)(actualValue, ref sizeKey, out ulong size));
                H(F<Get32>(actualValue, 7)(actualValue, ref strideKey, out uint rawStride));
                int width = (int)(size >> 32), height = (int)(uint)size, stride = unchecked((int)rawStride);
                Assert.InRange(width, 2, 640); Assert.InRange(height, 2, 360);
                Assert.InRange(Math.Abs(stride), width * 4, 4096);
                Guid durationKey = DurationKey; var duration = new PropVariant();
                long containerDuration;
                try
                {
                    H(F<GetPresentation>(readerValue, 12)(readerValue, uint.MaxValue, ref durationKey, out duration));
                    Assert.Equal((ushort)21, duration.Type); containerDuration = checked((long)duration.Value);
                }
                finally { H(PropVariantClear(ref duration)); }
                var frames = new List<DecodedFrame>();
                for (int step = 0; step < 50; step++)
                {
                    H(F<ReadSample>(readerValue, 9)(readerValue, Video, 0, out _, out uint flags, out long time, out nint sampleValue));
                    using var sample = new Ptr(sampleValue);
                    if (sampleValue != 0)
                    {
                        H(F<GetLong>(sampleValue, 37)(sampleValue, out long frameDuration));
                        H(F<GetPointer>(sampleValue, 41)(sampleValue, out nint bufferValue)); using var buffer = new Ptr(bufferValue);
                        H(F<Lock>(bufferValue, 3)(bufferValue, out nint data, out _, out uint length));
                        byte[] pixels = new byte[width * height * 4];
                        try
                        {
                            Assert.True(length >= (long)Math.Abs(stride) * height);
                            for (int y = 0; y < height; y++) Marshal.Copy(data + (stride >= 0 ? y : height - 1 - y) * Math.Abs(stride), pixels, y * width * 4, width * 4);
                        }
                        finally { H(F<NoArgs>(bufferValue, 4)(bufferValue)); }
                        frames.Add(new(time, frameDuration, pixels));
                    }
                    Assert.Equal(0u, flags & 1);
                    if ((flags & 2) != 0) return new(width, height, containerDuration, frames);
                }
                throw new InvalidDataException("Fixture decoder did not reach EOS.");
            }
            finally { if (started) H(MFShutdown()); CoUninitialize(); }
        }

        private static void H(int result) => Marshal.ThrowExceptionForHR(result);
        private static T F<T>(nint value, int index) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), index * IntPtr.Size));
        private sealed class Ptr(nint value) : IDisposable { public void Dispose() { if (value != 0) { Marshal.Release(value); value = 0; } } }
        [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public ulong Value; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Set32(nint value, ref Guid key, uint data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Get32(nint value, ref Guid key, out uint data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Get64(nint value, ref Guid key, out ulong data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetGuid(nint value, ref Guid key, ref Guid data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetGuid(nint value, ref Guid key, out Guid data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Selection(nint value, uint index, int selected);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NativeType(nint value, uint stream, uint index, out nint type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CurrentType(nint value, uint stream, nint reserved, nint type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCurrent(nint value, uint stream, out nint type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetPresentation(nint value, uint stream, ref Guid key, out PropVariant variant);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReadSample(nint value, uint stream, uint flags, out uint actualStream, out uint actualFlags, out long timestamp, out nint sample);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetPointer(nint value, out nint pointer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetLong(nint value, out long result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Lock(nint value, out nint data, out uint maximum, out uint current);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NoArgs(nint value);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint model);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out nint attributes, uint size);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string path, nint attributes, out nint reader);
    }
}
