using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFusion.Infrastructure;

public enum DiagnosticEventCode
{
    ApplicationStarted, ApplicationStopped, ConfigurationLoaded, ConfigurationSaved, ConfigurationRecovery,
    ConfigurationFailed, HotkeyRegistrationFailed, CaptureCompleted, CaptureFailed, ExportFailed,
    HistoryWriteFailed, HistoryReadFailed, HistoryCleanupFailed, PinRecoveryFailed, PinSnapshotFailed,
    StartupRegistrationFailed, UnhandledError, OperationCompleted, WindowPlacementFailed, HistoryDeliveryFailed
}

/// <summary>Local JSON lines with a fixed schema. No message, path, stack, content or arbitrary properties are accepted.</summary>
public sealed class SafeDiagnosticsLog
{
    private readonly object gate = new();
    private readonly string directory;
    private readonly int maxFileBytes;
    private readonly int retainedFiles;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public SafeDiagnosticsLog(string directory, int maxFileBytes = 262144, int retainedFiles = 3)
    {
        if (maxFileBytes is < 1024 or > 16 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        if (retainedFiles is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(retainedFiles));
        this.directory = Path.GetFullPath(directory);
        this.maxFileBytes = maxFileBytes; this.retainedFiles = retainedFiles;
    }

    /// <returns>False on storage failure; diagnostics must not interrupt capture or pins.</returns>
    public bool Write(DiagnosticEventCode code, Exception? exception = null, long? elapsedMilliseconds = null, long? itemCount = null)
    {
        if (!Enum.IsDefined(code)) throw new ArgumentOutOfRangeException(nameof(code));
        if (elapsedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(elapsedMilliseconds));
        if (itemCount < 0) throw new ArgumentOutOfRangeException(nameof(itemCount));
        byte[] record = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, timestampUtc = DateTimeOffset.UtcNow, eventCode = code.ToString(),
            exceptionType = SafeExceptionType(exception), hResult = exception?.HResult, elapsedMilliseconds, itemCount
        }, JsonOptions);
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string current = Path.Combine(directory, "diagnostics.jsonl");
                if (File.Exists(current) && new FileInfo(current).Length + record.Length + 1 > maxFileBytes) Rotate(current);
                using var stream = new FileStream(current, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(record); stream.WriteByte((byte)'\n'); stream.Flush();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private void Rotate(string current)
    {
        if (retainedFiles == 1) { File.Delete(current); return; }
        for (int index = retainedFiles - 1; index >= 1; index--)
        {
            string previous = index == 1 ? current : Path.Combine(directory, $"diagnostics.{index - 1}.jsonl");
            if (File.Exists(previous)) File.Move(previous, Path.Combine(directory, $"diagnostics.{index}.jsonl"), overwrite: true);
        }
    }

    private static string? SafeExceptionType(Exception? exception) => exception switch
    {
        null => null,
        UnauthorizedAccessException => nameof(UnauthorizedAccessException),
        InvalidDataException => nameof(InvalidDataException),
        IOException => nameof(IOException),
        Win32Exception => nameof(Win32Exception),
        JsonException => nameof(JsonException),
        ArgumentException => nameof(ArgumentException),
        InvalidOperationException => nameof(InvalidOperationException),
        OperationCanceledException => nameof(OperationCanceledException),
        TimeoutException => nameof(TimeoutException),
        _ => "OtherException"
    };
}
