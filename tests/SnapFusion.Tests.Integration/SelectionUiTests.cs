using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class SelectionUiTests
{
    [Fact]
    public async Task ActualWpfOverlayHandlesNativeEscapeArrowsAndEnter()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) directory = directory.Parent;
        string root = directory?.FullName ?? throw new DirectoryNotFoundException();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string report = Path.Combine(root, "artifacts", "M1", "selection-probe.json");
        var start = new ProcessStartInfo(Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe")) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--selection-poc"); start.ArgumentList.Add(report);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.True(File.Exists(report), "Selection UI probe did not produce a report.");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken));
        var failures = json.RootElement.GetProperty("results").EnumerateArray().Where(x => !x.GetProperty("passed").GetBoolean()).Select(x => x.GetProperty("name").GetString());
        Assert.True(process.ExitCode == 0, string.Join(", ", failures));
    }
}
