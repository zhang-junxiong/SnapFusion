using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed class InlineRecognitionServiceTests
{
    [Fact]
    public async Task QrReadsOnlyProvidedCroppedCompositeAndReturnsItsLocalPixelBounds()
    {
        var token = TestContext.Current.CancellationToken;
        const string visible = "https://example.org/device/snapfusion-test";
        using var worker = new WorkerClient();
        var qr = await worker.RunAsync(new WorkerRequest(WorkerOperation.GenerateQr, Text:visible), ReadOnlyMemory<byte>.Empty,token);
        Assert.True(qr.Message.Success);
        int width = qr.Message.Width+62, height = qr.Message.Height+22;
        var pixels=Enumerable.Repeat((byte)255,width*height*4).ToArray();
        for(int row=0;row<qr.Message.Height;row++)
            Buffer.BlockCopy(qr.Pixels,row*qr.Message.Width*4,pixels,((row+10)*width+50)*4,qr.Message.Width*4);
        var composite = Snapshot(pixels,width,height);
        var items = await LocalRecognitionService.RecognizeQrAsync(composite,token);
        var item=Assert.Single(items);
        Assert.Equal(visible,item.Text);
        Assert.True(item.Bounds.HasValue);
        Assert.True(item.Bounds.Value.X>=50 && item.Bounds.Value.Y>=10);
        Assert.True(item.Bounds.Value.X+item.Bounds.Value.Width<=width && item.Bounds.Value.Y+item.Bounds.Value.Height<=height);

        // The new exported bitmap obscures the code. The prior invocation must not leak a cached result.
        Array.Fill(pixels,(byte)255);
        Assert.Empty(await LocalRecognitionService.RecognizeQrAsync(Snapshot(pixels,width,height),token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>LocalRecognitionService.RecognizeTextAsync(composite,cancelled.Token));
    }

    private static BitmapSource Snapshot(byte[] pixels,int width,int height)
    {
        var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
        source.Freeze();
        return source;
    }
}
