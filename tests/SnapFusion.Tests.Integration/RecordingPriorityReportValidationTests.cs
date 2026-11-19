using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnapFusion.Tests.Integration;

public sealed class RecordingPriorityReportValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalColdSampleAndOneWarmTailRemainInTheEvidence(bool blocked)
    {
        JsonObject report = Report(blocked);
        // The contractual P95 permits one warm tail above 200, and does not measure the
        // cold sample. Both still have to be present and valid; this is not an all-samples gate.
        report["samples"]![0]!["CompositedMs"] = 500d;
        report["samples"]![29]!["CompositedMs"] = 200d;
        report["samples"]![30]!["CompositedMs"] = 250d;
        report["compositedP95Ms"] = 200d;
        using var document = JsonDocument.Parse(report.ToJsonString());
        RecordingWorkerTests.VerifyRecordingPriorityApphostReport(document.RootElement, blocked);
    }

    [Theory]
    [InlineData("missing-warm")]
    [InlineData("duplicate-index")]
    [InlineData("extra-cold")]
    [InlineData("false-summary")]
    [InlineData("pixels-failed")]
    [InlineData("wrong-renderer")]
    [InlineData("nonmonotonic-timing")]
    [InlineData("lost-confirmed-frame")]
    [InlineData("worker-alive")]
    [InlineData("preparation-boundary")]
    [InlineData("composition-over-limit")]
    public void InvalidReportsCannotPassByReportingSuccessfulChecks(string mutation)
    {
        JsonObject report = Report(blocked: true);
        JsonArray samples = report["samples"]!.AsArray();
        switch (mutation)
        {
            case "missing-warm": samples.RemoveAt(10); break;
            case "duplicate-index": samples[10]!["Index"] = 9; break;
            case "extra-cold": samples[5]!["Cold"] = true; break;
            case "false-summary": report["compositedP95Ms"] = 1d; break;
            case "pixels-failed": report["checks"]!["all-readbacks-match-the-complete-owned-interior"] = false; break;
            case "wrong-renderer": report["observations"]!["processRenderMode"] = "Default"; break;
            case "nonmonotonic-timing": samples[5]!["VerifiedMs"] = 79d; break;
            case "lost-confirmed-frame": samples[5]!["RecoveredFrames"] = 1; break;
            case "worker-alive": samples[5]!["ProcessExited"] = false; break;
            case "preparation-boundary":
                foreach (int index in new[] { 29, 30 })
                {
                    samples[index]!["CaptureStartMs"] = 160d; samples[index]!["CapturedMs"] = 170d;
                    samples[index]!["VerifiedMs"] = 171d; samples[index]!["OverlayMs"] = 180d; samples[index]!["CompositedMs"] = 190d;
                }
                report["preparationP95Ms"] = 160d; report["compositedP95Ms"] = 190d;
                break;
            case "composition-over-limit":
                samples[29]!["CompositedMs"] = 200.001d; samples[30]!["CompositedMs"] = 250d;
                report["compositedP95Ms"] = 200.001d;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        using var document = JsonDocument.Parse(report.ToJsonString());
        Assert.NotNull(Record.Exception(() => RecordingWorkerTests.VerifyRecordingPriorityApphostReport(document.RootElement, blocked: true)));
    }

    private static JsonObject Report(bool blocked)
    {
        var checks = new JsonObject();
        foreach (string name in new[]
        {
            "product-process-is-already-software-only", "benchmark-is-the-complete-physical-display",
            "one-cold-and-thirty-warm-samples", "all-readbacks-match-the-complete-owned-interior",
            "workbench-and-recorder-hidden-at-readback", "workbench-and-recorder-hidden-at-presentation",
            "recorder-pauses-or-fails-with-the-same-confirmed-job", "cancel-restores-windows-and-releases-overlays",
            "warm-preparation-p95-less-than-160ms", "warm-composited-p95-at-most-200ms",
            blocked ? "every-terminated-worker-releases-confirmed-recoverable-frames" : "every-paused-recording-stops-normally"
        }) checks[name] = true;
        var samples = new JsonArray();
        for (int index = 0; index < 31; index++)
            samples.Add(new JsonObject
            {
                ["Index"] = index, ["Cold"] = index == 0, ["JobId"] = Guid.NewGuid().ToString("D"), ["ProcessId"] = 10 + index,
                ["ConfirmedFrames"] = 2, ["RecoveredFrames"] = 2, ["ProcessExited"] = blocked,
                ["CaptureStartMs"] = 50d, ["CapturedMs"] = 80d, ["VerifiedMs"] = 81d, ["OverlayMs"] = 100d, ["CompositedMs"] = 120d,
                ["GcBefore"] = new JsonArray(0, 0, 0), ["GcAfter"] = new JsonArray(0, 0, 0)
            });
        return new JsonObject
        {
            ["passed"] = true, ["failure"] = null, ["stage"] = "completed", ["blocked"] = blocked,
            ["checks"] = checks, ["samples"] = samples, ["preparationP95Ms"] = 50d, ["compositedP95Ms"] = 120d,
            ["observations"] = new JsonObject
            {
                ["processRenderMode"] = "SoftwareOnly",
                // A different full physical display remains valid; do not hardcode the local benchmark size.
                ["physicalBounds"] = new JsonObject { ["X"] = -1920, ["Y"] = 0, ["Width"] = 1920, ["Height"] = 1080 }
            }
        };
    }
}
