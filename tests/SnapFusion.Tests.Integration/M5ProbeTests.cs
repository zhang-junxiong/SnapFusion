using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class M5ProbeTests
{
    [Fact]
    public async Task RealApphostStitchesOwnWindowPixelsAndContainsWorkerFailure()
    {
        string root = FindProjectRoot();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string app = Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        string directory = Path.Combine(root, "artifacts", "M5", "integration-probe-" + Guid.NewGuid().ToString("N"));
        string report = Path.Combine(directory, "m5-probe.json");
        Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--m5-poc"); start.ArgumentList.Add(directory);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        DateTimeOffset started = DateTimeOffset.UtcNow;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Apphost did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(File.Exists(report), "M5 probe did not create its report.");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken));
        var result = json.RootElement;
        string[] failed = result.GetProperty("checks").EnumerateObject().Where(item => !item.Value.GetBoolean()).Select(item => item.Name).ToArray();
        Assert.True(result.GetProperty("timestampUtc").GetDateTimeOffset() >= started, "Report predates this run.");
        Assert.True(process.ExitCode == 0 && result.GetProperty("passed").GetBoolean(),
            $"M5 probe failed at {result.GetProperty("stage").GetString()}: {result.GetProperty("failure").GetString()}; checks: {string.Join(", ", failed)}");
        Assert.Empty(failed);
        Assert.Equal(29, result.GetProperty("checks").EnumerateObject().Count());
        Assert.True(File.Exists(Path.Combine(directory, "scroll-controls.png")));
        Assert.True(File.Exists(Path.Combine(directory, "workbench-long-image.png")));
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }
}
