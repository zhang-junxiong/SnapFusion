using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class InfrastructureTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionInfrastructureTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void LogOnlyWritesApprovedMetadataAndNeverReadsExceptionMessageOrData()
    {
        const string secret = "sensitive-screen-clipboard-C:\\private\\photo.png";
        var exception = new PrivateContentException();
        exception.Data["body"] = secret;
        exception.Source = secret;
        var log = new SafeDiagnosticsLog(directory);
        Assert.False(Directory.Exists(directory));
        Assert.True(log.Write(DiagnosticEventCode.CaptureFailed, exception, 19, 2));
        string contents = File.ReadAllText(Path.Combine(directory, "diagnostics.jsonl"));
        Assert.DoesNotContain(secret, contents);
        Assert.DoesNotContain(nameof(PrivateContentException), contents);
        using var json = JsonDocument.Parse(contents);
        var root = json.RootElement;
        Assert.Equal("OtherException", root.GetProperty("exceptionType").GetString());
        Assert.Equal("CaptureFailed", root.GetProperty("eventCode").GetString());
        Assert.Equal(exception.HResult, root.GetProperty("hResult").GetInt32());
        Assert.Equal(19, root.GetProperty("elapsedMilliseconds").GetInt64());
        Assert.Equal(2, root.GetProperty("itemCount").GetInt64());
        string[] allowed = ["schemaVersion", "timestampUtc", "eventCode", "exceptionType", "hResult", "elapsedMilliseconds", "itemCount"];
        Assert.All(root.EnumerateObject(), property => Assert.Contains(property.Name, allowed));
    }

    [Fact]
    public void LogRotationIsBoundedAndKeepsNewestCompleteRecords()
    {
        var log = new SafeDiagnosticsLog(directory, maxFileBytes: 1024, retainedFiles: 3);
        for (int index = 0; index < 200; index++) Assert.True(log.Write(DiagnosticEventCode.OperationCompleted, itemCount: index));
        string[] files = Directory.GetFiles(directory);
        Assert.Equal(3, files.Length);
        Assert.All(files, file =>
        {
            Assert.InRange(new FileInfo(file).Length, 1, 1024);
            foreach (string line in File.ReadAllLines(file))
            {
                using var json = JsonDocument.Parse(line);
                Assert.Equal("OperationCompleted", json.RootElement.GetProperty("eventCode").GetString());
            }
        });
        using var last = JsonDocument.Parse(File.ReadAllLines(Path.Combine(directory, "diagnostics.jsonl"))[^1]);
        Assert.Equal(199, last.RootElement.GetProperty("itemCount").GetInt32());
    }

    [Fact]
    public void LogRejectsUnknownFieldsAndStorageErrorsCannotEscapeIntoCapture()
    {
        var log = new SafeDiagnosticsLog(directory);
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Write((DiagnosticEventCode)900));
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Write(DiagnosticEventCode.ApplicationStarted, elapsedMilliseconds: -1));
        Assert.False(Directory.Exists(directory));
        Directory.CreateDirectory(directory);
        string blocked = Path.Combine(directory, "not-a-directory");
        File.WriteAllText(blocked, "existing");
        Assert.False(new SafeDiagnosticsLog(blocked).Write(DiagnosticEventCode.CaptureFailed));
        Assert.Equal("existing", File.ReadAllText(blocked));
        string current = Path.Combine(directory, "diagnostics.jsonl");
        File.WriteAllText(current, "unchanged");
        using (var locked = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(log.Write(DiagnosticEventCode.ConfigurationFailed, new IOException("private")));
        Assert.Equal("unchanged", File.ReadAllText(current));
    }

    [Fact]
    public void ConcurrentLogWritersKeepValidCompleteJsonLines()
    {
        var log = new SafeDiagnosticsLog(directory, maxFileBytes: 65536);
        Parallel.For(0, 100, index => Assert.True(log.Write(DiagnosticEventCode.OperationCompleted, itemCount: index)));
        string[] lines = File.ReadAllLines(Path.Combine(directory, "diagnostics.jsonl"));
        Assert.Equal(100, lines.Length);
        Assert.Equal(100, lines.Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.GetProperty("itemCount").GetInt32(); }).Distinct().Count());
    }

    [Fact]
    public void StartupCommandsAreQuotedAndCanBeRolledBackWithoutTouchingRegistry()
    {
        var store = new FakeStartupStore { Command = "\"C:\\Old App\\SnapFusion.exe\"" };
        var registration = new StartupRegistration(store);
        string? previous = registration.CaptureState();
        string executable = Path.Combine(Path.GetFullPath(directory), "App folder", "SnapFusion.exe");
        registration.SetEnabled(true, executable);
        Assert.Equal("\"" + executable + "\"", store.Command);
        registration.SetEnabled(false, executable);
        Assert.Null(store.Command);
        registration.RestoreState(previous);
        Assert.Equal(previous, store.Command);
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData("SnapFusion.exe")]
    [InlineData("C:\\Program Files\\SnapFusion.exe\" --other")]
    [InlineData("C:\\Program Files\\SnapFusion.cmd")]
    public void InvalidStartupCommandIsRejectedBeforeStoreWrite(string path)
    {
        var store = new FakeStartupStore { Command = "keep" };
        Assert.Throws<ArgumentException>(() => new StartupRegistration(store).SetEnabled(true, path));
        Assert.Equal("keep", store.Command);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void StartupStoreFailurePropagatesForCallerTransactionRollback()
    {
        var store = new FakeStartupStore { Command = "keep", FailWrite = true };
        var registration = new StartupRegistration(store);
        Assert.Throws<UnauthorizedAccessException>(() => registration.SetEnabled(false, ""));
        Assert.Equal("keep", store.Command);
    }

    private sealed class FakeStartupStore : IStartupStore
    {
        public string? Command { get; set; }
        public bool FailWrite { get; set; }
        public int Writes { get; private set; }
        public string? ReadCommand() => Command;
        public void WriteCommand(string? command)
        {
            if (FailWrite) throw new UnauthorizedAccessException();
            Writes++; Command = command;
        }
    }
    private sealed class PrivateContentException : Exception
    {
        public override string Message => throw new InvalidOperationException("Diagnostics must never read messages.");
        public override string ToString() => throw new InvalidOperationException("Diagnostics must never format exceptions.");
    }

    public void Dispose()
    {
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionInfrastructureTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
