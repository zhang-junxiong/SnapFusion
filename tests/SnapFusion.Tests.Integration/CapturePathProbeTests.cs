using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class CapturePathProbeTests
{
    [Fact]
    public async Task RealCaptureButtonsHideOwnedWindowsWithoutTransitionResidueAndRecoverAfterCancelOrFailure()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SnapFusion.slnx"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string directory = Path.Combine(root.FullName, "artifacts", "M8", "capture-path-integration-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo(Path.Combine(root.FullName, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--capture-path"); start.ArgumentList.Add(directory);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root.FullName, ".tools", "dotnet");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Owned capture-path probe did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        Assert.True(File.Exists(Path.Combine(directory, "report.json")), $"Capture-path report missing, exit {process.ExitCode}. Evidence: {directory}");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "report.json"), TestContext.Current.CancellationToken));
        var result = report.RootElement;
        Assert.True(process.ExitCode == 0, $"Capture path failed at {result.GetProperty("stage")}: {result.GetProperty("failure")}. Evidence: {directory}");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("failure").ValueKind);
        Assert.Equal(30, result.GetProperty("warmSamples").GetInt32());
        Assert.Equal(37, result.GetProperty("VerifiedFrames").GetInt32());
        var checks = result.GetProperty("checks").EnumerateObject().ToArray();
        // Includes the delayed hidden editor warm-up. The UI and the .20 control build both report 20 checks.
        Assert.Equal(20,checks.Length);
        Assert.Contains(checks,c=>c.Name=="delayed-editor-preparation-stays-hidden-with-one-pixel-seed");
        var memory=result.GetProperty("memory").EnumerateArray().ToArray();
        Assert.Equal(new[]{"beforeCaptures","afterCold","afterWarm10","afterWarm20","afterWarm30"},
            memory.Select(row=>row.GetProperty("Stage").GetString()));
        Assert.All(memory,row=>
        {
            Assert.True(row.GetProperty("PrivateBytes").GetInt64()>0);
            Assert.True(row.GetProperty("WorkingSet").GetInt64()>0);
            Assert.True(row.GetProperty("Handles").GetInt32()>0);
        });
        Assert.All(checks, check => Assert.True(check.Value.GetBoolean(), check.Name));
        Assert.All(result.GetProperty("samples").EnumerateArray(), sample =>
        {
            double captured = sample.GetProperty("TriggerToCaptureMs").GetDouble();
            double presented = sample.GetProperty("TriggerToOverlayMs").GetDouble();
            Assert.True(double.IsFinite(captured) && captured > 0 && double.IsFinite(presented) && presented >= captured);
        });
        Assert.Empty(Directory.GetFiles(directory, "*.png", SearchOption.AllDirectories));
    }
}
