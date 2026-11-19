using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed class PrivacyPerformanceTests
{
    // SHA256 values captured from the RC16 renderer before the memory change.
    [Theory]
    [InlineData(1920, 1080, "E6B89A2BDD42BA8C59EF183C05B302E4F7C157107E5F5FBD2ED17A696B395B15", "75EB3F1349F2C17076D1962F1B41B95912B4D21D219498A302CDD503C2AAC039")]
    [InlineData(1093, 241, "7C6634932E9A6C7EB4C32716A6F9C42CB110EC7242EEA440F2036E0926493C91", "DFCE7DCAFCBF729D16D584FF5CD1E1943DAE9CA8E059F0C6484DA0253EAAB68A")]
    public async Task RasterMatchesBaselineWithoutFullImageManagedStaging(int width, int height, string cold, string edited)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SnapFusion.slnx"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-privacy-perf-" + Guid.NewGuid().ToString("N"));
        var info = new ProcessStartInfo(Path.Combine(root.FullName, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string argument in new[] { "--privacy-perf", directory, width.ToString(), height.ToString() }) info.ArgumentList.Add(argument);
        info.Environment["DOTNET_ROOT"] = Path.Combine(root.FullName, ".tools", "dotnet");
        try
        {
            using var process = Process.Start(info)!;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cancel.CancelAfter(TimeSpan.FromSeconds(45));
            try { await process.WaitForExitAsync(cancel.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "report.json"), TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, json);
            using var report = JsonDocument.Parse(json);
            Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("failure").ValueKind);
            var samples = report.RootElement.GetProperty("samples").EnumerateArray().ToArray();
            Assert.Equal(new[] { "cold", "cached", "invalidated" }, samples.Select(s => s.GetProperty("Phase").GetString()));
            Assert.Equal(new[] { cold, cold, edited }, samples.Select(s => s.GetProperty("OutputSha256").GetString()));
            // A single full-image BGRA array would exceed this bound. Native raster
            // allocations and process peaks are measured separately, not hidden here.
            Assert.All(samples, s => Assert.InRange(s.GetProperty("ManagedAllocatedBytes").GetInt64(), 0, (long)width * height * 4 - 1));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
