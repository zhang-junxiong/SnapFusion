using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

/// <summary>Explicit own-scene runs; these move the pointer and must run serially on an interactive desktop.</summary>
public sealed class InlineUxProbeTests
{
    [Fact]
    public Task RealApplicationCapturesNineQuickEditStatesInBothThemes() => RunAsync("--inline-ux-probe", "visual");

    [Fact]
    public Task RealSelectionReleaseReachesAnInteractiveToolWithinTheWarmBudget() => RunAsync("--inline-ux-latency", "latency");

    private static async Task RunAsync(string command, string mode)
    {
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_UX_INLINE_EVIDENCE_DIR");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(evidence),
            "Opt-in owned-scene UX evidence: set SNAPFUSION_UX_INLINE_EVIDENCE_DIR; native dragging briefly moves the pointer, then restores it only if the user has not moved it.");
        string root = FindRoot();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string directory = Path.Combine(Path.GetFullPath(evidence!), mode + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        string executable = Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add(command); start.ArgumentList.Add(directory);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Owned UX probe did not start.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(cancellation.Token); }
        catch (Exception error)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception cleanupError) { error.Data["OwnedProcessCleanupFailure"] = cleanupError.ToString(); }
            throw;
        }
        string reportPath = Path.Combine(directory, "report.json");
        Assert.True(File.Exists(reportPath), "The UX probe did not write its report: " + directory);
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken));
        JsonElement result = report.RootElement;
        Assert.True(process.ExitCode == 0 && result.GetProperty("passed").GetBoolean(),
            $"UX probe failed at {result.GetProperty("stage")}: {result.GetProperty("failure")}. Evidence: {directory}");
        Assert.All(result.GetProperty("checks").EnumerateObject(), check => Assert.True(check.Value.GetBoolean(), check.Name));
        if (mode == "latency")
        {
            Assert.Equal(30, result.GetProperty("samples").EnumerateArray().Count(sample => sample.GetProperty("Phase").GetString() == "measured"));
            Assert.InRange(result.GetProperty("p95Ms").GetDouble(), 0, 100);
        }
        else
        {
            string[] required = ["empty-workbench", "selection-ready", "rectangle-selected", "mosaic-pending",
                "inline-text", "save-failed", "small-edge-selection", "full-editor", "settings"];
            foreach (string theme in new[] { "Light", "Dark" })
                foreach (string state in required)
                {
                    JsonElement shot = result.GetProperty("shots").EnumerateArray().Single(item =>
                        item.GetProperty("theme").GetString() == theme && item.GetProperty("state").GetString() == state);
                    Assert.True(File.Exists(Path.Combine(directory, shot.GetProperty("file").GetString()!)));
                }
        }
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }
}
