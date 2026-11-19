using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed class M3SecurityTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionSecurityTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DiagnosticArchiveAllowsOnlyNamedLogsAndSanitizedMetadata()
    {
        string logs = Path.Combine(directory, "logs"); Directory.CreateDirectory(logs);
        const string secret = "SCREEN_OCR_CLIPBOARD_SECRET_C:\\private\\document.png";
        string validWithPrivateExtras = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, eventCode = "CaptureFailed", exceptionType = "IOException",
            hResult = -1, elapsedMilliseconds = 18, itemCount = 2,
            message = secret, stackTrace = secret, path = secret, sourceApp = secret, clipboard = secret
        });
        string unsafeType = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, eventCode = "ExportFailed", exceptionType = secret, hResult = -2
        });
        File.WriteAllLines(Path.Combine(logs, "diagnostics.jsonl"), [validWithPrivateExtras, "bad json " + secret, unsafeType]);
        File.WriteAllText(Path.Combine(logs, "diagnostics.1.jsonl"), validWithPrivateExtras);
        File.WriteAllText(Path.Combine(logs, "diagnostics.10.jsonl"), secret);
        File.WriteAllText(Path.Combine(logs, "config.json"), secret);
        File.WriteAllText(Path.Combine(logs, "screenshot.png"), secret);
        File.WriteAllText(Path.Combine(logs, "history.db"), secret);
        Directory.CreateDirectory(Path.Combine(logs, "nested"));
        File.WriteAllText(Path.Combine(logs, "nested", "diagnostics.jsonl"), secret);
        string destination = Path.Combine(directory, "diagnostics.zip");
        await DiagnosticExport.SaveAsync(logs, destination);
        using var archive = ZipFile.OpenRead(destination);
        Assert.Equal(new[] { "diagnostics.1.jsonl", "diagnostics.jsonl", "environment.json" }, archive.Entries.Select(entry => entry.FullName).Order());
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            string contents = reader.ReadToEnd();
            Assert.DoesNotContain(secret, contents);
            Assert.DoesNotContain(directory, contents, StringComparison.OrdinalIgnoreCase);
            if (entry.Name == "environment.json")
            {
                using var environment = JsonDocument.Parse(contents);
                string[] allowed = ["schemaVersion", "exportedAtUtc", "appVersion", "osVersion", "architecture"];
                Assert.All(environment.RootElement.EnumerateObject(), property => Assert.Contains(property.Name, allowed));
            }
            else
            {
                string[] allowed = ["schemaVersion", "timestampUtc", "eventCode", "exceptionType", "hResult", "elapsedMilliseconds", "itemCount"];
                foreach (string line in contents.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    using var json = JsonDocument.Parse(line);
                    Assert.All(json.RootElement.EnumerateObject(), property => Assert.Contains(property.Name, allowed));
                    Assert.NotNull(json.RootElement.GetProperty("eventCode").GetString());
                }
            }
        }
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task DiagnosticArchiveDropsMalformedTypesUnknownCodesAndOversizedInput()
    {
        string logs = Path.Combine(directory, "logs"); Directory.CreateDirectory(logs);
        var time = DateTimeOffset.UtcNow;
        string[] malformed =
        [
            JsonSerializer.Serialize(new { timestampUtc = time, eventCode = "private-arbitrary-event" }),
            JsonSerializer.Serialize(new { timestampUtc = time, eventCode = "CaptureFailed", itemCount = "private-number" }),
            JsonSerializer.Serialize(new { timestampUtc = time, eventCode = "CaptureFailed", hResult = new { body = "private" } }),
            JsonSerializer.Serialize(new { timestampUtc = "private-invalid-time", eventCode = "CaptureFailed" }),
            "[]"
        ];
        File.WriteAllLines(Path.Combine(logs, "diagnostics.jsonl"), malformed);
        using (var oversized = File.Create(Path.Combine(logs, "diagnostics.1.jsonl"))) oversized.SetLength(1024 * 1024 + 1);
        string destination = Path.Combine(directory, "diagnostics.zip");
        await DiagnosticExport.SaveAsync(logs, destination);
        using var archive = ZipFile.OpenRead(destination);
        Assert.Null(archive.GetEntry("diagnostics.1.jsonl"));
        using var reader = new StreamReader(archive.GetEntry("diagnostics.jsonl")!.Open());
        Assert.True(string.IsNullOrWhiteSpace(reader.ReadToEnd()));
    }

    [Fact]
    public async Task DiagnosticReplacementFailurePreservesDestinationAndRemovesTemporaryArchive()
    {
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, "diagnostics.zip");
        File.WriteAllText(destination, "previous export");
        using (var locked = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => DiagnosticExport.SaveAsync(Path.Combine(directory, "missing-logs"), destination));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Expected a storage failure; got {error?.GetType().Name ?? "no exception"}.");
        }
        Assert.Equal("previous export", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryPolicyBarrierStopsQueuedImagesBeforeReturningAndRejectsLaterImages(bool editable)
    {
        var fixture = await CreateFixtureAsync();
        string historyPath = Path.Combine(directory, "history");
        await using var history = new HistoryService(historyPath, new SafeDiagnosticsLog(Path.Combine(directory, "logs")), _ => { });
        await history.ConfigureAsync(true, 128L * 1024 * 1024);
        Guid first = Guid.NewGuid();
        Assert.True(history.TryEnqueue(first, fixture, "capture", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null));
        await history.DrainAsync();
        Assert.NotNull(await history.ReadAsync(repository => repository.Get(first), TestContext.Current.CancellationToken));
        for (int index = 0; index < 3; index++) history.TryEnqueue(Guid.NewGuid(), fixture, "capture", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null);
        await history.ConfigureAsync(false, 128L * 1024 * 1024);
        var filesAfterBarrier = SnapshotFiles(historyPath);
        Assert.False(history.TryEnqueue(Guid.NewGuid(), fixture, "clipboard", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null));
        await history.DrainAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var filesAfterWait = SnapshotFiles(historyPath);
        Assert.Equal(filesAfterBarrier.Keys.Order(), filesAfterWait.Keys.Order());
        foreach (var pair in filesAfterBarrier) Assert.Equal(pair.Value, filesAfterWait[pair.Key]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PermanentRemovalInvalidatesWaitingWritesAndExplicitNewOutputCanRecreateSession(bool previouslySaved, bool editable)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var fixture = await CreateFixtureAsync(2000, 1500);
        string historyPath = Path.Combine(directory, "history");
        await using var history = new HistoryService(historyPath, new SafeDiagnosticsLog(Path.Combine(directory, "logs")), _ => { });
        await history.ConfigureAsync(true, 128L * 1024 * 1024);
        Guid session = Guid.NewGuid();
        if (previouslySaved)
        {
            Assert.True(history.TryEnqueue(session, fixture, "capture", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null));
            await history.DrainAsync();
            Assert.NotNull(await history.ReadAsync(repository => repository.Get(session), token));
        }

        // Hold the real repository gate while an image is encoded, so deletion overlaps queued/in-flight work.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        Task<bool> blockedReader = history.ReadAsync(_ => { entered.SetResult(); release.Wait(token); return true; }, token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task removal;
        try
        {
            Assert.True(history.TryEnqueue(session, fixture, "capture", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null));
            removal = history.RemoveAsync(session, permanently: true, token);
            Assert.False(removal.IsCompleted);
        }
        finally { release.Set(); }
        await blockedReader;
        await removal;
        await history.DrainAsync();
        Assert.Null(await history.ReadAsync(repository => repository.Get(session), token));
        Assert.DoesNotContain(await history.ReadAsync(repository => repository.List(includeRemoved: true), token), entry => entry.Id == session);
        Assert.False(File.Exists(Path.Combine(historyPath, "images", session.ToString("N") + ".png")));
        Assert.False(File.Exists(Path.Combine(historyPath, "editables", session.ToString("N") + ".edit")));

        Assert.True(history.TryEnqueue(session, fixture, "capture", original: editable ? fixture : null, annotationsJson: editable ? "{}" : null));
        await history.DrainAsync();
        Assert.NotNull(await history.ReadAsync(repository => repository.Get(session), token));
    }

    private static async Task<BitmapSource> CreateFixtureAsync(int width = 900, int height = 600)
    {
        var completed = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                byte[] bytes = new byte[width * height * 4];
                new Random(71).NextBytes(bytes);
                for (int index = 3; index < bytes.Length; index += 4) bytes[index] = 255;
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
                image.Freeze(); completed.SetResult(image);
            }
            catch (Exception error) { completed.SetException(error); }
        }) { IsBackground = true, Name = "SnapFusion synthetic policy fixture" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    private static Dictionary<string, byte[]> SnapshotFiles(string root) => Directory.Exists(root)
        ? Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(path) != "store.lock") // Empty exclusive ownership lock contains no history data.
            .ToDictionary(path => Path.GetRelativePath(root, path), ReadSharedBytes)
        : [];

    private static byte[] ReadSharedBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var bytes = new MemoryStream(); stream.CopyTo(bytes); return bytes.ToArray();
    }

    public void Dispose()
    {
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionSecurityTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
