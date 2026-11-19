using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Xunit;

namespace SnapFusion.Tests.Integration;

public sealed class M0ProbeTests
{
    [Fact]
    public async Task RealWindowsProbeCapturesOwnPatternAndReleasesResources()
    {
        string root = FindProjectRoot();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string app = Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        string report = Path.Combine(root, "artifacts", "M0", "probe.json");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--poc");
        start.ArgumentList.Add(report);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(File.Exists(report), "Probe did not create a report.");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken));
        var failures = json.RootElement.GetProperty("results").EnumerateArray().Where(x => x.GetProperty("Status").GetString() == "FAIL").Select(x => x.GetProperty("Name").GetString());
        Assert.True(process.ExitCode == 0, "Probe failure: " + string.Join(", ", failures));
        Assert.Equal(30, json.RootElement.GetProperty("captureSampleCount").GetInt32());
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }
}
