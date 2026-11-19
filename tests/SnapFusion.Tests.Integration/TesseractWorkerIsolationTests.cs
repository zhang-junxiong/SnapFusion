using System.ComponentModel;
using System.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed class TesseractWorkerIsolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadedNativeWorkerCanBeCancelledOrKilledAndTheProcessingGateRecovers(bool kill)
    {
        using var client = new WorkerClient();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        byte[] pixels = new byte[4096 * 2048 * 4]; Array.Fill(pixels, (byte)255);
        var pending = client.RunAsync(new(WorkerOperation.Ocr, 4096, 2048, Language: "en"), pixels, cancellation.Token);
        bool loaded = false;
        int? processId = client.ActiveProcessId;
        try
        {
            Assert.NotNull(processId);
            var timer = Stopwatch.StartNew();
            while (!pending.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                try
                {
                    using var process = Process.GetProcessById(processId.Value);
                    loaded = process.Modules.Cast<ProcessModule>().Any(x => x.ModuleName.Equals("tesseract50.dll", StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException) { }
                if (loaded) break;
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.True(loaded, "The owned worker must actually load the native engine before fault injection.");
            if (kill)
            {
                using var process = Process.GetProcessById(processId.Value); process.Kill();
                await Assert.ThrowsAnyAsync<Exception>(() => pending);
            }
            else
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            }
        }
        finally
        {
            cancellation.Cancel();
            try { await pending; } catch (Exception) { }
        }
        Assert.Null(client.ActiveProcessId);
        var next = await client.RunAsync(new(WorkerOperation.GenerateQr, Text: "native worker recovered"), ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        Assert.True(next.Message.Success);
    }
}
