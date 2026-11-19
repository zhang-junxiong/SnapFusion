using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.ClipboardAcceptance;

/// <summary>Explicit, bounded manual clipboard lease; never part of unattended tests.</summary>
internal static class ManualClipboardLease
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(30);

    internal static int RunMain(string outputArgument, string publisherArgument, string fixtureArgument)
    {
        if (!int.TryParse(publisherArgument, out int publisherPid) || publisherPid <= 0 || publisherPid == Environment.ProcessId) return 2;
        string output = Path.GetFullPath(outputArgument), fixturePath = Path.GetFullPath(fixtureArgument);
        if (Directory.Exists(output) || File.Exists(output) || !File.Exists(fixturePath)) return 2;
        Directory.CreateDirectory(output);
        int result = 2;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { result = await RunAsync(output, publisherPid, fixturePath); }
            catch (Exception error)
            {
                Write(output, "bridge-error.json", new { passed = false, failure = SafeFailure(error), finalRestorationVerified = false });
            }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        return result;
    }

    private static async Task<int> RunAsync(string output, int publisherPid, string fixturePath)
    {
        using var publisher = Process.GetProcessById(publisherPid);
        DateTime publisherStarted = publisher.StartTime.ToUniversalTime();
        if (publisher.HasExited) throw new InvalidOperationException("PUBLISHER_ALREADY_EXITED");
        string publisherName = publisher.ProcessName;
        var fixture = ImageTransfer.LoadFile(fixturePath);
        int width = fixture.PixelWidth, height = fixture.PixelHeight;
        if (width < 1 || height < 1 || (long)width * height > 16 * 1024 * 1024) throw new InvalidOperationException("FIXTURE_SIZE_UNSUPPORTED");
        byte[] expectedPixels = Pixels(fixture);
        string fixtureFileHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixturePath)));
        string fixturePixelsHash = Convert.ToHexString(SHA256.HashData(expectedPixels));
        using var owner = new HwndSource(new HwndSourceParameters("SnapFusion Manual Clipboard Lease " + Guid.NewGuid().ToString("N"))
        { Width = 1, Height = 1, WindowStyle = 0, ParentWindow = -3 });
        using var original = NativeClipboard.Snapshot(owner.Handle);
        uint originalSequence = original.CapturedSequence;
        uint? adoptedSequence = null;
        bool restored = false, preservedUnverified = false, endedExplicitly = false, restorationAttempted = false;
        string? failure = null, restoreFailure = null;
        string restorationStatus = "pending";
        var observations = new List<Observation>();
        var adoptedSequences = new HashSet<uint>();
        var elapsed = Stopwatch.StartNew();
        int nextId = 1;
        try
        {
            Write(output, "ready.json", new
            {
                ready = true, pid = Environment.ProcessId, publisherPid, publisherName, publisherStarted,
                originalSequence, originalFormatCount = original.Entries.Count,
                fixture = new { width, height, fileSha256 = fixtureFileHash, pixelsSha256 = fixturePixelsHash },
                budgetSeconds = Budget.TotalSeconds, nextCommandId = nextId,
                examples = new object[] { new { id = 1, kind = "image" }, new { id = 2, kind = "hex", expected = "#123456" },
                    new { id = 3, kind = "rgb", expected = "RGB(18, 52, 86)" } },
                protocol = "Atomically rename a complete ADOPT.json into this directory. IDs start at 1 and increase after each adoption; choose any example kind. Optional sequence pins an already observed clipboard sequence. Wait for state.json before the next copy. Create RESTORE or STOP to finish. Only the declared publisher PID is accepted."
            });
            WriteState("ready");
            while (true)
            {
                if (File.Exists(Path.Combine(output, "RESTORE")) || File.Exists(Path.Combine(output, "STOP")))
                { endedExplicitly = true; break; }
                if (elapsed.Elapsed > Budget) throw new TimeoutException("MANUAL_CLIPBOARD_LEASE_BUDGET_EXCEEDED");
                string commandPath = Path.Combine(output, "ADOPT.json");
                if (!File.Exists(commandPath)) { await Task.Delay(100); continue; }
                if (new FileInfo(commandPath).Length > 4096) throw new InvalidOperationException("COMMAND_TOO_LARGE");
                Command command = JsonSerializer.Deserialize<Command>(File.ReadAllText(commandPath), Json)
                    ?? throw new InvalidOperationException("COMMAND_MISSING");
                File.Delete(commandPath);
                if (command.Id != nextId) throw new InvalidOperationException("COMMAND_ID_OUT_OF_ORDER");
                if (nextId > 128) throw new InvalidOperationException("TOO_MANY_MANUAL_CLIPBOARD_ROUNDS");
                ValidateCommand(command);
                if (publisher.HasExited || publisher.StartTime.ToUniversalTime() != publisherStarted)
                    throw new InvalidOperationException("DECLARED_PUBLISHER_EXITED_OR_CHANGED");
                if (!NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint sequence, publisherPid))
                    throw new InvalidOperationException("CLIPBOARD_NOT_OWNED_BY_DECLARED_PUBLISHER");
                if (command.Sequence is uint requested && requested != sequence)
                    throw new InvalidOperationException("COMMAND_CLIPBOARD_SEQUENCE_CHANGED");
                if (sequence == originalSequence || adoptedSequences.Contains(sequence))
                    throw new InvalidOperationException("CLIPBOARD_ROUND_HAS_NO_NEW_COPY");
                uint pngFormat = NativeClipboard.PngFormat;
                if (pngFormat == 0) throw new InvalidOperationException("PNG_NATIVE_FORMAT_UNAVAILABLE");
                // Snapshot checks PID and this exact sequence under OpenClipboard before
                // reading. Only requested test formats are copied; unrelated content is not logged.
                using var candidate = NativeClipboard.Snapshot(owner.Handle,
                    command.Kind == "image" ? [pngFormat, 2] : [13], publisherPid, sequence);
                bool? pngMatches = null, bitmapMatches = null, textMatches = null;
                string expectedHash;
                if (command.Kind == "image")
                {
                    var png = candidate.Entries.SingleOrDefault(entry => entry.Format == pngFormat);
                    var bitmap = candidate.Entries.SingleOrDefault(entry => entry.Format == 2);
                    if (png is not null) pngMatches = Matches(ImageTransfer.LoadPng(png.Bytes), expectedPixels, width, height);
                    if (bitmap is not null)
                    {
                        var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap.Bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bitmapMatches = Matches(image, expectedPixels, width, height);
                    }
                    expectedHash = fixturePixelsHash;
                }
                else
                {
                    var text = candidate.Entries.SingleOrDefault(entry => entry.Format == 13);
                    textMatches = text is not null && TextEquals(text.Bytes, command.Expected!);
                    expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command.Expected!)));
                }
                bool matched = command.Kind == "image"
                    ? (pngMatches is true || bitmapMatches is true) && pngMatches is not false && bitmapMatches is not false
                    : textMatches is true;
                bool stillOwned = NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint afterSequence, publisherPid)
                    && afterSequence == candidate.CapturedSequence;
                observations.Add(new Observation(nextId, command.Kind!, sequence, candidate.CapturedSequence,
                    expectedHash, pngMatches, bitmapMatches, textMatches, matched, stillOwned, DateTime.UtcNow));
                if (!matched) throw new InvalidOperationException("DECLARED_TEST_CLIPBOARD_CONTENT_MISMATCH");
                if (!stillOwned) throw new InvalidOperationException("CLIPBOARD_CHANGED_DURING_VALIDATION");
                adoptedSequence = candidate.CapturedSequence;
                adoptedSequences.Add(adoptedSequence.Value); nextId++;
                WriteState("adopted");
            }
        }
        catch (Exception error) { failure = SafeFailure(error); }
        finally
        {
            try
            {
                if (adoptedSequence is uint adopted)
                {
                    int restoreOwner = publisherPid;
                    for (int attempt = 0; attempt < 5 && !restored; attempt++)
                    {
                        if (!NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint current, restoreOwner) || current != adopted)
                        { preservedUnverified = true; restorationStatus = "current-clipboard-not-proven-owned-preserved"; break; }
                        try
                        {
                            restorationAttempted = true;
                            // Publish rechecks both owner PID and exact adopted sequence in
                            // its own OpenClipboard critical section immediately before EmptyClipboard.
                            original.Publish(owner.Handle, adopted, restoreOwner);
                            if (!NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint restoredSequence))
                                throw new InvalidOperationException("RESTORE_OWNERSHIP_NOT_PROVEN");
                            using var after = NativeClipboard.Snapshot(owner.Handle, requiredOwnerProcess: Environment.ProcessId, requiredSequence: restoredSequence);
                            restored = original.SameData(after);
                            if (!restored) restoreFailure = "RESTORED_FORMAT_DATA_MISMATCH";
                            else { restoreFailure = null; restorationStatus = "original-restored-and-verified"; }
                        }
                        catch (Exception error) { restoreFailure = SafeFailure(error); }
                        if (restored) break;
                        // A partial restore can now be owned only by this lease process.
                        // Retry that sequence, or the unchanged declared publisher's original
                        // sequence; never adopt an unrelated writer's data for restoration.
                        if (NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint retry))
                        { restoreOwner = Environment.ProcessId; adopted = retry; }
                        else if (!(NativeClipboard.TryGetOwnedSequence(owner.Handle, out uint unchanged, restoreOwner) && unchanged == adopted))
                        { preservedUnverified = true; restorationStatus = "newer-or-unverified-clipboard-preserved"; break; }
                        await Task.Delay(100);
                    }
                    if (!restored && !preservedUnverified) restorationStatus = "restore-failed";
                }
                else
                {
                    restored = NativeClipboard.Sequence == originalSequence;
                    preservedUnverified = !restored;
                    restorationStatus = restored ? "original-unchanged-no-adoption" : "unadopted-clipboard-preserved";
                }
            }
            catch (Exception error) { restoreFailure = SafeFailure(error); restorationStatus = "restore-failed"; }
            finally
            {
                CryptographicOperations.ZeroMemory(expectedPixels);
                bool passed = endedExplicitly && observations.Count > 0 && observations.All(item => item.Matched && item.StillOwned)
                    && restored && failure is null && restoreFailure is null;
                Write(output, "report.json", new
                {
                    passed, ready = true, publisherPid, publisherName, publisherStarted, endedExplicitly,
                    adoptedRounds = adoptedSequences.Count, observations, originalFormatCount = original.Entries.Count,
                    originalClipboardRestored = restored, restorationAttempted, restorationStatus,
                    newerOrUnverifiedClipboardPreserved = preservedUnverified, failure, restoreFailure,
                    scope = "Manual native clipboard payload verification and protected restoration only. A round passes only for explicitly matched fixture image formats or the command's exact HEX/RGB string. Image format fields left null were not available and are not tested. This does not itself prove a screen-picker click, Paint paste, SnapFusion pin, or other UI workflow; those need separate observed evidence. No original clipboard bytes, text, images or content hashes are persisted."
                });
            }
        }
        return endedExplicitly && observations.Count > 0 && observations.All(item => item.Matched && item.StillOwned)
            && restored && failure is null && restoreFailure is null ? 0 : 1;

        void WriteState(string stage) => Write(output, "state.json", new
        { stage, publisherPid, nextCommandId = nextId, adoptedSequence, completedRounds = observations.Count, observations });
    }

    private static void ValidateCommand(Command command)
    {
        if (command.Kind == "image")
        {
            if (command.Expected is not null) throw new InvalidOperationException("IMAGE_COMMAND_USES_FIXED_FIXTURE_ONLY");
            return;
        }
        if (command.Expected is null || command.Expected.Length > 64) throw new InvalidOperationException("EXPECTED_COLOR_MISSING_OR_TOO_LONG");
        if (command.Kind == "hex" && Regex.IsMatch(command.Expected, @"\A#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant)) return;
        if (command.Kind == "rgb")
        {
            Match match = Regex.Match(command.Expected, @"\ARGB\(([0-9]{1,3}), ([0-9]{1,3}), ([0-9]{1,3})\)\z", RegexOptions.CultureInvariant);
            if (match.Success && Enumerable.Range(1, 3).All(index => int.Parse(match.Groups[index].Value) <= 255)) return;
        }
        throw new InvalidOperationException("COMMAND_REQUIRES_IMAGE_OR_EXPLICIT_HEX_RGB");
    }

    private static bool TextEquals(byte[] bytes, string expected)
    {
        if ((bytes.Length & 1) != 0) return false;
        int end = 0;
        while (end + 1 < bytes.Length && (bytes[end] != 0 || bytes[end + 1] != 0)) end += 2;
        if (end + 1 >= bytes.Length) return false;
        byte[] expectedBytes = Encoding.Unicode.GetBytes(expected);
        try { return bytes.AsSpan(0, end).SequenceEqual(expectedBytes); }
        finally { CryptographicOperations.ZeroMemory(expectedBytes); }
    }

    private static bool Matches(BitmapSource source, byte[] expected, int width, int height)
    {
        if (source.PixelWidth != width || source.PixelHeight != height) return false;
        byte[] actual = Pixels(source);
        try { return actual.AsSpan().SequenceEqual(expected); }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }

    private static byte[] Pixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[checked(source.PixelWidth * source.PixelHeight * 4)];
        converted.CopyPixels(pixels, source.PixelWidth * 4, 0); return pixels;
    }

    private static string SafeFailure(Exception error) => error is InvalidOperationException or TimeoutException ? error.Message : error.GetType().Name;
    private static void Write(string directory, string file, object value)
    {
        string temporary = Path.Combine(directory, file + ".tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
        File.Move(temporary, Path.Combine(directory, file), true);
    }

    private sealed record Command(int Id, string? Kind, string? Expected, uint? Sequence);
    private sealed record Observation(int Id, string Kind, uint RequestedSequence, uint ValidatedSequence,
        string ExpectedSha256, bool? PngPixelsMatch, bool? BitmapPixelsMatch, bool? ExactTextMatch, bool Matched, bool StillOwned, DateTime AtUtc);
}
