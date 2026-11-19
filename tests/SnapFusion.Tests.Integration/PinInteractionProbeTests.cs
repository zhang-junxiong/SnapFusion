using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class PinInteractionProbeTests
{
    [Fact]
    public async Task TwentyRealPinsPassThroughToOwnedOtherProcessAndRecoverWithoutChangingForeground()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SnapFusion.slnx"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string directory = Path.Combine(root.FullName, "artifacts", "M8", "pin-integration-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo(Path.Combine(root.FullName, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--pin-interaction-poc"); start.ArgumentList.Add(directory);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root.FullName, ".tools", "dotnet");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Owned pin probe did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "report.json"), TestContext.Current.CancellationToken));
        var result = report.RootElement;
        Assert.True(process.ExitCode == 0, $"Pin probe failed at {result.GetProperty("stage")}: {result.GetProperty("failure")}. Evidence: {directory}");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("failure").ValueKind);
        var checks = result.GetProperty("checks").EnumerateObject().ToArray();
        Assert.Equal(19, checks.Length);
        Assert.All(checks, check => Assert.True(check.Value.GetBoolean(), check.Name));
    }
}
