using System.Buffers.Binary;
using SnapFusion.Qr;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Unit;

public sealed class QrAndWorkerWireTests
{
    [Theory]
    [InlineData("SnapFusion offline QR")]
    [InlineData("中文二维码：仅在本地处理")]
    [InlineData("javascript:alert('text only')")]
    public void GeneratedQrRoundTripsAsPlainText(string text)
    {
        var image = QrProvider.Generate(text);
        Assert.Equal([text], QrProvider.Decode(image.Bgra32, image.Width, image.Height));
    }

    [Fact]
    public void BlankImageAndOversizeUtf8AreHandled()
    {
        byte[] pixels = Enumerable.Repeat((byte)255, 100 * 100 * 4).ToArray();
        Assert.Empty(QrProvider.Decode(pixels, 100, 100));
        Assert.Throws<ArgumentException>(() => QrProvider.Generate(new string('字', 667)));
    }

    [Fact]
    public void TransparentHiddenQrPixelsAreNotDecoded()
    {
        var image = QrProvider.Generate("hidden source pixels");
        for (int offset = 3; offset < image.Bgra32.Length; offset += 4) image.Bgra32[offset] = 0;
        Assert.Empty(QrProvider.Decode(image.Bgra32, image.Width, image.Height));
    }

    [Fact]
    public async Task FramingRoundTripsBinaryAndRejectsTruncatedPayload()
    {
        using var stream = new MemoryStream();
        var request = new WorkerRequest(WorkerOperation.Ocr, 1, 1);
        await WorkerWire.WriteAsync(stream, request, new byte[] { 0, 2, 128, 255 }, TestContext.Current.CancellationToken);
        stream.Position = 0;
        var read = await WorkerWire.ReadAsync<WorkerRequest>(stream, TestContext.Current.CancellationToken);
        Assert.Equal(request, read.Message); Assert.Equal([0, 2, 128, 255], read.Pixels.Select(value => (int)value));
        stream.SetLength(stream.Length - 1); stream.Position = 0;
        await Assert.ThrowsAsync<EndOfStreamException>(() => WorkerWire.ReadAsync<WorkerRequest>(stream, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(65537, 0)]
    [InlineData(20, -1)]
    [InlineData(20, WorkerWire.MaxPayloadBytes + 1)]
    public async Task RejectsUntrustedLengthPrefixBeforeReadingOrAllocatingPayload(int header, int pixels)
    {
        byte[] prefix = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(prefix, header);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(4), pixels);
        using var stream = new MemoryStream(prefix);
        await Assert.ThrowsAsync<InvalidDataException>(() => WorkerWire.ReadAsync<WorkerRequest>(stream, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NearWhiteRecordingPreviewRoundTripsWithinTheStatusHeaderLimit()
    {
        const int width = 115, height = 72;
        byte[] bgra = new byte[width * height * 4];
        Array.Fill(bgra, (byte)0xfe);
        for (int alpha = 3; alpha < bgra.Length; alpha += 4) bgra[alpha] = 0xff;
        var status = new RecordingStatus(true, RecordingState.Recording, PreviewWidth: width, PreviewHeight: height,
            PreviewBgra32: Convert.ToBase64String(bgra));
        using var stream = new MemoryStream();
        await WorkerWire.WriteAsync(stream, status, ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        stream.Position = 0;
        var packet = await WorkerWire.ReadAsync<RecordingStatus>(stream, TestContext.Current.CancellationToken, maxPayloadBytes: 0);
        Assert.Equal(status, packet.Message);
        Assert.Empty(packet.Pixels);
    }

    [Fact]
    public async Task RejectsDimensionsBeforeWaitingForDeclaredPixelPayload()
    {
        using var stream = new MemoryStream();
        await WorkerWire.WriteAsync(stream, new WorkerRequest(WorkerOperation.Ocr, int.MaxValue, 2), new byte[4], TestContext.Current.CancellationToken);
        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => WorkerWire.ReadAsync<WorkerRequest>(stream, TestContext.Current.CancellationToken));
    }
}
