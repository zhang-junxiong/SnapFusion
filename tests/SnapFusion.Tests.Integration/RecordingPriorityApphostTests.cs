using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    private static async Task RunRecordingPriorityApphostAsync(bool blocked)
    {
        Assert.True(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_RENDER_MODE")),
            "SNAPFUSION_PRIORITY_RENDER_MODE is only supported with SNAPFUSION_PRIORITY_HOST=alternate-host. The apphost uses the product's existing rendering policy.");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SnapFusion.slnx"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_LATENCY_EVIDENCE");
        string evidenceRoot = string.IsNullOrWhiteSpace(evidence) ? Path.Combine(root.FullName, "artifacts", "M8") : Path.GetFullPath(evidence);
        string directory = Path.Combine(evidenceRoot, $"recording-priority-apphost-{blocked}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        string executable = Path.Combine(root.FullName, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe");
        var start = new ProcessStartInfo(executable)
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add(blocked ? "--recording-priority-blocked" : "--recording-priority-perf");
        start.ArgumentList.Add(directory);
        start.Environment["DOTNET_ROOT"] = Path.Combine(root.FullName, ".tools", "dotnet");
        TestContext.Current.TestOutputHelper!.WriteLine($"recordingOverlay host=apphost;blocked={blocked};evidence={directory}");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Recording-priority apphost did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (Exception error)
        {
            // Only this test's child and its owned worker tree may be terminated.
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception cleanupError) { error.Data["OwnedProcessCleanupFailure"] = cleanupError.ToString(); }
            throw;
        }
        string reportPath = Path.Combine(directory, "report.json");
        Assert.True(File.Exists(reportPath), $"Recording-priority report missing, exit {process.ExitCode}. Evidence: {directory}");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken));
        JsonElement result = report.RootElement;
        TestContext.Current.TestOutputHelper!.WriteLine($"recordingOverlay host=apphost;exit={process.ExitCode};report={result.GetRawText()}");
        Assert.True(process.ExitCode == 0,
            $"Recording-priority apphost failed at {result.GetProperty("stage")}: {result.GetProperty("failure")}. Evidence: {directory}");
        VerifyRecordingPriorityApphostReport(result, blocked);
        foreach (JsonElement sample in result.GetProperty("samples").EnumerateArray())
        {
            string path = Path.Combine(directory, $"sample-{sample.GetProperty("Index").GetInt32():D2}.json");
            Assert.True(File.Exists(path), "A completed sample was not retained: " + path);
            using var original = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.True(JsonElement.DeepEquals(sample, original.RootElement), "The aggregate changed an original sample: " + path);
        }
    }

    internal static void VerifyRecordingPriorityApphostReport(JsonElement result, bool blocked)
    {
        Assert.True(result.GetProperty("passed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("failure").ValueKind);
        Assert.Equal("completed", result.GetProperty("stage").GetString());
        Assert.Equal(blocked, result.GetProperty("blocked").GetBoolean());
        JsonElement observations = result.GetProperty("observations");
        Assert.Equal("SoftwareOnly", observations.GetProperty("processRenderMode").GetString());
        // The probe independently checks native window bounds and every readback against
        // this actual monitor. Preserve its full physical area; do not substitute a smaller ROI.
        JsonElement bounds = observations.GetProperty("physicalBounds");
        Assert.True(bounds.GetProperty("Width").GetInt32() > 16);
        Assert.True(bounds.GetProperty("Height").GetInt32() > 16);
        JsonElement checks = result.GetProperty("checks");
        Assert.Equal(11, checks.EnumerateObject().Count());
        Assert.All(checks.EnumerateObject(), check => Assert.True(check.Value.GetBoolean(), check.Name));
        string[] requiredChecks =
        [
            "product-process-is-already-software-only", "benchmark-is-the-complete-physical-display", "one-cold-and-thirty-warm-samples",
            "all-readbacks-match-the-complete-owned-interior", "workbench-and-recorder-hidden-at-readback",
            "workbench-and-recorder-hidden-at-presentation", "recorder-pauses-or-fails-with-the-same-confirmed-job",
            "cancel-restores-windows-and-releases-overlays", "warm-preparation-p95-less-than-160ms",
            "warm-composited-p95-at-most-200ms",
            blocked ? "every-terminated-worker-releases-confirmed-recoverable-frames" : "every-paused-recording-stops-normally"
        ];
        Assert.All(requiredChecks, name => Assert.True(checks.GetProperty(name).GetBoolean(), name));
        JsonElement[] samples = result.GetProperty("samples").EnumerateArray().ToArray();
        Assert.Equal(31, samples.Length);
        var jobs = new HashSet<Guid>();
        for (int index = 0; index < samples.Length; index++)
        {
            JsonElement sample = samples[index];
            Assert.Equal(index, sample.GetProperty("Index").GetInt32());
            Assert.Equal(index == 0, sample.GetProperty("Cold").GetBoolean());
            Guid job = sample.GetProperty("JobId").GetGuid();
            Assert.NotEqual(Guid.Empty, job); Assert.True(jobs.Add(job), "Each sample must use its own recording job.");
            Assert.True(sample.GetProperty("ProcessId").GetInt32() > 0);
            int confirmed = sample.GetProperty("ConfirmedFrames").GetInt32();
            Assert.True(confirmed >= 2);
            Assert.True(sample.GetProperty("RecoveredFrames").GetInt32() >= confirmed);
            if (blocked) Assert.True(sample.GetProperty("ProcessExited").GetBoolean());
            double previous = 0;
            foreach (string field in new[] { "CaptureStartMs", "CapturedMs", "VerifiedMs", "OverlayMs", "CompositedMs" })
            {
                double value = sample.GetProperty(field).GetDouble();
                Assert.True(double.IsFinite(value) && value >= previous, $"Sample {index}: {field} must be finite and monotonic.");
                previous = value;
            }
            int[] before = sample.GetProperty("GcBefore").EnumerateArray().Select(item => item.GetInt32()).ToArray();
            int[] after = sample.GetProperty("GcAfter").EnumerateArray().Select(item => item.GetInt32()).ToArray();
            Assert.Equal(3, before.Length); Assert.Equal(3, after.Length);
            for (int generation = 0; generation < 3; generation++) Assert.True(before[generation] >= 0 && after[generation] >= before[generation]);
        }
        // Exactly the original thirty warm samples; no retries, added warm-up, filtering,
        // subtraction of oracle time, or substitution of ContentRendered for composition.
        double preparation = samples.Skip(1).Select(sample => sample.GetProperty("CaptureStartMs").GetDouble()).Order().ElementAt(28);
        double composited = samples.Skip(1).Select(sample => sample.GetProperty("CompositedMs").GetDouble()).Order().ElementAt(28);
        Assert.Equal(preparation, result.GetProperty("preparationP95Ms").GetDouble());
        Assert.Equal(composited, result.GetProperty("compositedP95Ms").GetDouble());
        Assert.True(preparation < 160, $"Preparation P95 was {preparation:F4} ms; the original limit remains <160 ms.");
        Assert.True(composited <= 200, $"Composited overlay P95 was {composited:F4} ms; the original limit remains <=200 ms.");
    }
}
