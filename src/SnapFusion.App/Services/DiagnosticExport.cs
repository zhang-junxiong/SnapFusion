using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Services;

internal static class DiagnosticExport
{
    private static readonly HashSet<string> ExceptionTypes = ["UnauthorizedAccessException", "InvalidDataException", "IOException", "Win32Exception", "JsonException", "ArgumentException", "InvalidOperationException", "OperationCanceledException", "TimeoutException", "OtherException"];

    public static Task SaveAsync(string logsDirectory, string destination) => Task.Run(() =>
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var info = new StreamWriter(archive.CreateEntry("environment.json").Open(), Encoding.UTF8))
                        info.Write(JsonSerializer.Serialize(new { schemaVersion = 1, exportedAtUtc = DateTimeOffset.UtcNow,
                            appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
                            osVersion = Environment.OSVersion.Version.ToString(), architecture = RuntimeInformation.ProcessArchitecture.ToString() }));
                    long totalBytes = 0;
                    for (int index = 0; index < 10; index++)
                    {
                        string name = index == 0 ? "diagnostics.jsonl" : $"diagnostics.{index}.jsonl";
                        string path = Path.Combine(logsDirectory, name);
                        if (!File.Exists(path)) continue;
                        long length = new FileInfo(path).Length;
                        if (length > 1024 * 1024 || totalBytes + length > 4 * 1024 * 1024) continue;
                        totalBytes += length;
                        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = new StreamReader(source);
                        using var output = new StreamWriter(archive.CreateEntry(name).Open(), Encoding.UTF8);
                        while (reader.ReadLine() is { } line)
                        {
                            if (line.Length > 4096) continue;
                            string? sanitized = Sanitize(line); if (sanitized is not null) output.WriteLine(sanitized);
                        }
                    }
                }
                file.Flush(true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    });

    private static string? Sanitize(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (!root.TryGetProperty("timestampUtc", out var timestamp) || !timestamp.TryGetDateTimeOffset(out var time) ||
                !root.TryGetProperty("eventCode", out var code) || code.ValueKind != JsonValueKind.String ||
                !Enum.TryParse<DiagnosticEventCode>(code.GetString(), out var eventCode) || !Enum.IsDefined(eventCode)) return null;
            string? exception = root.TryGetProperty("exceptionType", out var type) && type.ValueKind == JsonValueKind.String && ExceptionTypes.Contains(type.GetString()!) ? type.GetString() : null;
            long? Number(string name) => root.TryGetProperty(name, out var value) && value.TryGetInt64(out long number) && number >= 0 ? number : null;
            int? hresult = root.TryGetProperty("hResult", out var result) && result.TryGetInt32(out int number) ? number : null;
            return JsonSerializer.Serialize(new { schemaVersion = 1, timestampUtc = time, eventCode = eventCode.ToString(), exceptionType = exception, hResult = hresult, elapsedMilliseconds = Number("elapsedMilliseconds"), itemCount = Number("itemCount") });
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
