using System.Diagnostics;
using System.IO;
using System.Text.Json;
using SnapFusion.App.Services;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed class WorkerIsolationTests
{
    [Fact]
    public async Task ActualAppProcessKeepsCaptureAndPinsAliveAcrossWorkerFailureCancellationAndTimeout()
    {
        string root = FindRoot();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string app = Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        string report = Path.Combine(root, "artifacts", "M4", "integration-probe");
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--m4-poc"); start.ArgumentList.Add(report);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        for (int run = 0; run < 2; run++)
        {
            using var process = Process.Start(start)!;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cancellation.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(cancellation.Token); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
            string json = await File.ReadAllTextAsync(Path.Combine(report, "m4-probe.json"), TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, json);
            using var result = JsonDocument.Parse(json);
            Assert.True(result.RootElement.GetProperty("passed").GetBoolean());
        }
    }

    [Fact]
    public async Task ASecondClientCannotQueueImagesBehindAnActiveWorker()
    {
        using var first = new WorkerClient(); using var second = new WorkerClient();
        using var cancellation = new CancellationTokenSource();
        var pending = first.RunAsync(new(WorkerOperation.Ocr, 4096, 4096), new byte[4096 * 4096 * 4], cancellation.Token);
        try
        {
            Assert.NotNull(first.ActiveProcessId);
            await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(new(WorkerOperation.GenerateQr, Text: "busy"), ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken));
        }
        finally
        {
            cancellation.Cancel();
            try { await pending; } catch (OperationCanceledException) { }
        }
        Assert.Null(first.ActiveProcessId);
        var next = await second.RunAsync(new(WorkerOperation.GenerateQr, Text: "after cancellation"), ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);
        Assert.True(next.Message.Success);
    }

    [Theory]
    [InlineData("app.exe", "app.exe")]
    [InlineData("C:\\private\\app.exe", null)]
    [InlineData("https://private/app.exe", null)]
    [InlineData(" app.exe", null)]
    [InlineData("private\napp.exe", null)]
    public void SourceApplicationKeepsOnlySafeExecutableBasename(string value, string? expected)
        => Assert.Equal(expected, SourceApplication.NormalizeName(value));

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
