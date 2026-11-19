using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class ClipboardProbeTests
{
    [Fact]
    public async Task IsolatedWindowStationRoundTripsPngAndBitmapWithoutChangingInteractiveClipboard()
    {
        string root = FindProjectRoot();
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string app = Path.Combine(root, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        string report = Path.Combine(root, "artifacts", "M0", "clipboard-probe-" + Guid.NewGuid().ToString("N") + ".json");
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--clipboard-poc");
        start.ArgumentList.Add(report);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root, ".tools", "dotnet");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        // Reads only a counter, never clipboard contents. External clipboard writers can
        // also change it; a failure here therefore requires checking external activity.
        uint before = GetClipboardSequenceNumber();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Probe process did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        uint after = GetClipboardSequenceNumber();

        Assert.True(File.Exists(report), "Isolated clipboard probe did not create a report.");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken));
        var result = json.RootElement;
        string? failureStage = result.GetProperty("failureStage").GetString();
        if (failureStage == "create-private-window-station" && result.GetProperty("nativeError").GetInt32() is 5 or 183)
            Assert.Skip("This Windows session cannot create a fresh isolated clipboard station. No user clipboard content was read or written. T09 remains pending on a dedicated test session.");
        Assert.True(process.ExitCode == 0, $"Isolated clipboard probe failed at {failureStage}; see its metadata-only report.");
        Assert.True(result.GetProperty("passed").GetBoolean());
        Assert.True(result.GetProperty("isolated").GetBoolean());
        Assert.True(result.GetProperty("nonInteractive").GetBoolean());
        Assert.True(result.GetProperty("desktopIsolated").GetBoolean());
        Assert.True(result.GetProperty("pngRoundTrip").GetBoolean());
        Assert.True(result.GetProperty("bitmapRoundTrip").GetBoolean());
        Assert.Equal(3, result.GetProperty("pixelWidth").GetInt32());
        Assert.Equal(2, result.GetProperty("pixelHeight").GetInt32());
        Assert.True(before == after, "Interactive clipboard sequence changed. Check external clipboard activity before rerunning.");
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
