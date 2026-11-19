using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Recording.Png;
using Xunit;

namespace SnapFusion.Tests.Integration;

public sealed class RecordingPngTests
{
    [Fact]
    public Task NativePngRoundTripsEveryBgraByteIncludingTransparentRgbAndUsesRealPngDecoder() => RunSta(() =>
    {
        byte[] input = Pattern(47, 31), original = input.ToArray();
        byte[] png = WicPngCodec.EncodeBgra(47, 31, input, TestContext.Current.CancellationToken);
        Assert.Equal(original, input);
        var result = WicPngCodec.DecodePng(png, TestContext.Current.CancellationToken);
        Assert.Equal(47, result.Width); Assert.Equal(31, result.Height); Assert.Equal(original, result.Bgra32);
        using var stream = new MemoryStream(png);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var image = new FormatConvertedBitmap(decoder.Frames.Single(), PixelFormats.Bgra32, null, 0);
        byte[] decoded = new byte[input.Length]; image.CopyPixels(decoded, 47 * 4, 0);
        Assert.Equal(original, decoded);
    });

    [Fact]
    public void DimensionsAndInputLengthsAreRejectedBeforeNativeAllocation()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidDataException>(() => WicPngCodec.EncodeBgra(16_777_217, 1, [], ct));
        Assert.Throws<InvalidDataException>(() => WicPngCodec.EncodeBgra(int.MaxValue, int.MaxValue, [], ct));
        Assert.Throws<ArgumentException>(() => WicPngCodec.EncodeBgra(2, 3, new byte[23], ct));
        Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(new byte[45], ct));
    }

    [Fact]
    public void MalformedChunkLengthsCrcTruncationAndOversizedIhdrAreRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        byte[] valid = WicPngCodec.EncodeBgra(7, 5, Pattern(7, 5), ct);
        byte[] badLength = valid.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(badLength.AsSpan(8, 4), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(badLength, ct));
        byte[] badCrc = valid.ToArray(); badCrc[29] ^= 1;
        Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(badCrc, ct));
        Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(valid[..^1], ct));
        byte[] huge = valid.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16, 4), 16_777_217); RewriteHeaderCrc(huge);
        Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(huge, ct));
        byte[] trailer = [.. valid, 0]; Assert.Throws<InvalidDataException>(() => WicPngCodec.DecodePng(trailer, ct));
    }

    [Fact]
    public void CancelledCodecCallsDoNotProduceOutput()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => WicPngCodec.EncodeBgra(1, 1, new byte[4], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => WicPngCodec.DecodePng(new byte[45], cancelled.Token));
    }

    [Fact]
    public void CallsFromMtaCanRepeatWithoutLeakingThreadApartmentState()
    {
        for (int i = 0; i < 20; i++)
        {
            byte[] pixels = Pattern(13, 9);
            var png = WicPngCodec.EncodeBgra(13, 9, pixels, TestContext.Current.CancellationToken);
            Assert.Equal(pixels, WicPngCodec.DecodePng(png, TestContext.Current.CancellationToken).Bgra32);
        }
    }

    private static byte[] Pattern(int width, int height)
    {
        byte[] result = new byte[width * height * 4];
        for (int i = 0; i < result.Length; i++) result[i] = (byte)(i * 73 + i / 7);
        return result;
    }
    private static void RewriteHeaderCrc(byte[] bytes)
    {
        uint crc = uint.MaxValue;
        for (int i = 12; i < 29; i++)
        {
            crc ^= bytes[i];
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29, 4), ~crc);
    }
    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { action(); completion.SetResult(); } catch (Exception error) { completion.SetException(error); } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
}
