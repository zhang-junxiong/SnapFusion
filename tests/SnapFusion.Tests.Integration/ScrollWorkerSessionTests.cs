using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed class ScrollWorkerSessionTests
{
    private const int Width = 128;
    private const int Height = 180;
    private const int Header = 12;
    private const int Footer = 8;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealPersistentWorkerStitchesThreeFramesToAnExactGoldenImage(bool detectFixedBands)
    {
        await using var session = await StartAsync(detectFixedBands);
        using var process = Process.GetProcessById(Assert.IsType<int>(session.ActiveProcessId));
        Assert.Equal(1, session.Progress.FrameCount);
        AssertPreviewBudget(session.Progress.Preview);
        var second = await session.AppendAsync(Frame(60), TestContext.Current.CancellationToken);
        Assert.True(second.Accepted, second.Message);
        Assert.Equal(60, second.AddedRows); Assert.Equal(2, second.FrameCount); Assert.Equal(240, second.Height);
        Assert.Equal(Header, second.HeaderRows); Assert.Equal(Footer, second.FooterRows);
        var third = await session.AppendAsync(Frame(120), TestContext.Current.CancellationToken);
        Assert.True(third.Accepted, third.Message);
        Assert.Equal(3, third.FrameCount); Assert.Equal(300, third.Height); AssertPreviewBudget(third.Preview);
        var output = await session.FinishAsync(TestContext.Current.CancellationToken);
        Assert.True(output.IsFrozen); Assert.Equal(Width, output.PixelWidth); Assert.Equal(300, output.PixelHeight);
        Assert.Equal(Golden(120), Pixels(output));
        Assert.Null(session.ActiveProcessId);
        await WaitForExitAsync(process);
    }

    [Fact]
    public async Task NoMovementAndChangedOverlapKeepTheLastAcceptedFullImageExportable()
    {
        await using var session = await StartAsync(false);
        Assert.True((await session.AppendAsync(Frame(60), TestContext.Current.CancellationToken)).Accepted);
        byte[] acceptedPreview = Pixels(session.Progress.Preview);
        var same = await session.AppendAsync(Frame(60), TestContext.Current.CancellationToken);
        Assert.False(same.Accepted); Assert.True(same.CanContinue);
        Assert.Contains("没有移动", same.Message); Assert.Equal(2, same.FrameCount); Assert.Equal(240, same.Height);
        Assert.Equal(acceptedPreview, Pixels(same.Preview));
        CaptureFrame changed = Frame(120);
        // One changed pixel inside the known overlap must be rejected instead of silently choosing a seam.
        changed.Bgra32[((Header + 45) * Width + 52) * 4] ^= 0x7f;
        var rejected = await session.AppendAsync(changed, TestContext.Current.CancellationToken);
        Assert.False(rejected.Accepted); Assert.Contains("重叠区域不一致", rejected.Message);
        Assert.Equal(2, rejected.FrameCount); Assert.Equal(240, rejected.Height);
        Assert.Equal(acceptedPreview, Pixels(rejected.Preview));
        Assert.Equal(Golden(60), Pixels(await session.FinishAsync(TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task CancellationTerminatesTheExistingChildAndReleasesTheGateForQrAndOcr()
    {
        await using var session = await StartAsync(false);
        using var process = Process.GetProcessById(Assert.IsType<int>(session.ActiveProcessId));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.AppendAsync(Frame(60), cancellation.Token));
        Assert.Null(session.ActiveProcessId); await WaitForExitAsync(process);
        await AssertQrAndOcrCanRunAsync();
    }

    [Fact]
    public async Task KilledChildDoesNotLeaveTheSharedGateOccupied()
    {
        await using var session = await StartAsync(false);
        using var process = Process.GetProcessById(Assert.IsType<int>(session.ActiveProcessId));
        process.Kill(entireProcessTree: true); await WaitForExitAsync(process);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.AppendAsync(Frame(60), TestContext.Current.CancellationToken));
        Assert.Null(session.ActiveProcessId);
        await AssertQrAndOcrCanRunAsync();
    }

    [Fact]
    public async Task InvalidOperationInAnActualPersistentWorkerTriggersFailureResponseCleanup()
    {
        await using var session = await StartAsync(false);
        using var process = Process.GetProcessById(Assert.IsType<int>(session.ActiveProcessId));
        MethodInfo method = typeof(ScrollWorkerSession).GetMethod("ExchangeAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("ScrollWorkerSession.ExchangeAsync");
        // GenerateQr is valid framing but illegal inside the actual scroll worker's persistent command loop.
        // Its Success=false response previously escaped the InvalidDataException cleanup path.
        var exchange = (Task<WorkerPacket<WorkerResponse>>)(method.Invoke(session,
            [new WorkerRequest(WorkerOperation.GenerateQr, Text: "invalid in scroll session"),
                ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken]) ?? throw new InvalidOperationException());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => exchange);
        Assert.Contains("进程已退出", error.Message);
        Assert.Null(session.ActiveProcessId); await WaitForExitAsync(process);
        await AssertQrAndOcrCanRunAsync();
    }

    [Fact]
    public async Task AnActiveScrollSessionRejectsOtherOfflineWorkInsteadOfQueueingImages()
    {
        await using var session = await StartAsync(false);
        using var other = new WorkerClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.RunAsync(
            new WorkerRequest(WorkerOperation.GenerateQr, Text: "busy"), ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken));
        Assert.Equal(Golden(0), Pixels(await session.FinishAsync(TestContext.Current.CancellationToken)));
        var next = await other.RunAsync(new WorkerRequest(WorkerOperation.GenerateQr, Text: "after scroll"),
            ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        Assert.True(next.Message.Success);
    }

    [Theory]
    [InlineData(819204)]
    [InlineData(67108864)]
    public async Task PreviewPayloadCapRejectsTheLengthPrefixBeforeReadingHeaderOrPixels(int declaredPixelBytes)
    {
        byte[] prefix = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, 32);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(4), declaredPixelBytes);
        using var stream = new MemoryStream(prefix, writable: false);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => WorkerWire.ReadAsync<WorkerResponse>(
            stream, TestContext.Current.CancellationToken, maxPayloadBytes: 320 * 640 * 4));
        Assert.Equal("PACKET_LIMIT", error.Message);
        Assert.Equal(8, stream.Position); // No JSON/pixel bytes exist: reading either would instead raise EOF.
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BidirectionalWorkerRestoresInteriorViewportAndExportsOriginalPixels(bool automatic)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = await ScrollWorkerSession.StartAsync(Frame(60),automatic,Header,Footer,ct);
        async Task<ScrollProgress> Track(int y) => await session.AppendViewportAsync(Frame(y),true,ct);
        var prepend = await Track(0);
        Assert.True(prepend.Accepted); Assert.Equal("Prepended",prepend.Code);
        Assert.Equal(0,prepend.ViewTop); Assert.Equal(60,prepend.AddedRows);
        var back = await Track(45);
        Assert.Equal("Revisited",back.Code);
        Assert.Equal(45,back.ViewTop); Assert.Equal(2,back.FrameCount);
        Assert.Equal(Golden(60),Pixels(await session.SnapshotAsync(ct)));
        var next = await Track(105);
        Assert.Equal(45,next.AddedRows);
        Assert.Equal(Golden(105),Pixels(await session.SnapshotAsync(ct)));
        Assert.Equal(45,(await session.UndoLastAppendAsync(ct)).ViewTop);
        Assert.True((await Track(130)).Accepted);
        Assert.Equal(Golden(130),Pixels(await session.FinishAsync(ct)));
    }

    private static Task<ScrollWorkerSession> StartAsync(bool detectFixedBands) => ScrollWorkerSession.StartAsync(
        Frame(0), detectFixedBands, Header, Footer, TestContext.Current.CancellationToken);

    private static async Task WaitForExitAsync(Process process)
    {
        await process.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(process.HasExited);
    }

    private static async Task AssertQrAndOcrCanRunAsync()
    {
        bool acquired = await WorkerClient.Gate.WaitAsync(0, TestContext.Current.CancellationToken);
        Assert.True(acquired, "The failed scroll session retained the app-wide worker gate.");
        WorkerClient.Gate.Release();
        using var client = new WorkerClient();
        var qr = await client.RunAsync(new WorkerRequest(WorkerOperation.GenerateQr, Text: "SnapFusion after scroll failure"),
            ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        Assert.True(qr.Message.Success); Assert.Equal(512 * 512 * 4, qr.Pixels.Length);
        byte[] white = new byte[64 * 64 * 4]; Array.Fill(white, (byte)255);
        var ocr = await client.RunAsync(new WorkerRequest(WorkerOperation.Ocr, 64, 64), white, TestContext.Current.CancellationToken);
        Assert.True(ocr.Message.Success, ocr.Message.ErrorCode); Assert.Empty(ocr.Message.Lines ?? []);
    }

    private static void AssertPreviewBudget(BitmapSource preview)
    {
        Assert.True(preview.IsFrozen); Assert.InRange(preview.PixelWidth, 1, 320); Assert.InRange(preview.PixelHeight, 1, 640);
    }

    private static CaptureFrame Frame(int bodyOffset)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                WritePixel(pixels, (y * Width + x) * 4, x,
                    y < Header ? y : y >= Height - Footer ? y - (Height - Footer) : bodyOffset + y - Header,
                    y < Header ? 1u : y >= Height - Footer ? 2u : 3u);
        return new CaptureFrame(new PixelPoint(10, 20), Width, Height, Width * 4, pixels);
    }

    private static byte[] Golden(int finalBodyOffset)
    {
        int height = Height + finalBodyOffset;
        byte[] pixels = new byte[Width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < Width; x++)
                WritePixel(pixels, (y * Width + x) * 4, x,
                    y < Header ? y : y >= height - Footer ? y - (height - Footer) : y - Header,
                    y < Header ? 1u : y >= height - Footer ? 2u : 3u);
        return pixels;
    }

    private static void WritePixel(byte[] pixels, int index, int x, int y, uint section)
    {
        uint value = unchecked((uint)y * 2654435761u ^ (uint)x * 2246822519u ^ section * 3266489917u);
        value ^= value >> 16; value = unchecked(value * 2246822519u); value ^= value >> 13;
        pixels[index] = (byte)value; pixels[index + 1] = (byte)(value >> 8); pixels[index + 2] = (byte)(value >> 16); pixels[index + 3] = 255;
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        byte[] pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0); return pixels;
    }
}
