using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App.Services;

internal sealed record SavedPin(Guid Id, int X, int Y, double Zoom, double Opacity, bool Topmost, bool Visible,
    int Width, int Height, string Sha256)
{
    public string GroupName { get; init; } = "";
    public bool Locked { get; init; }
}
internal sealed record PinSessionManifest(int SchemaVersion, Guid Generation, IReadOnlyList<SavedPin> Pins);
internal sealed record PinRestoreItem(SavedPin State, BitmapSource Image);

/// <summary>Opt-in local snapshots, separate from history. Generation directories are committed by one atomic pointer.</summary>
internal sealed class PinSessionService
{
    private readonly string directory;
    private readonly SafeDiagnosticsLog log;
    private readonly SemaphoreSlim storage = new(1, 1);
    private CancellationTokenSource policy = new();
    private bool enabled;
    private Task pending = Task.CompletedTask;
    private string? lastSignature;
    private readonly List<(Guid Generation, SavedPin State)> unreadPins = [];
    private readonly List<PinRestoreItem> retainedUnreadPins = [];
    private long unreadBytesRemaining;
    internal int LastDeferredCount { get; private set; }
    internal int LastSkippedCount { get; private set; }
    internal PinSessionService(string directory, SafeDiagnosticsLog log) { this.directory = Path.GetFullPath(directory); this.log = log; }

    // Called on the owning UI dispatcher; it only freezes references/geometry, never encodes or writes there.
    public Task CheckpointAsync(PinManager pins, bool force = false, IReadOnlyList<PinRestoreItem>? unrestored = null)
    {
        if (!enabled) return Task.CompletedTask;
        if (!pending.IsCompleted) return force ? SaveAfterPendingAsync(pins, unrestored) : pending;
        var frames = pins.Windows.Select(pin =>
        {
            var state = pin.GetSnapshot(); var image = pin.GetImage();
            return (State: new SavedPin(state.Id, state.Bounds.X, state.Bounds.Y, state.Zoom, state.Opacity,
                state.Topmost, state.Visible, image.PixelWidth, image.PixelHeight, "") { GroupName = state.GroupName, Locked = state.Locked }, Image: image);
        }).ToArray();
        if (unrestored is { Count: > 0 })
        {
            var currentIds = frames.Select(frame => frame.State.Id).ToHashSet();
            frames = unrestored.Where(item => !currentIds.Contains(item.State.Id))
                .Select(item => (State: item.State, Image: item.Image)).Concat(frames).ToArray();
        }
        // ContentRevision and transform flags include same-size edits such as redaction.
        // Window geometry by itself cannot tell whether the restored pixels are current.
        string signature = JsonSerializer.Serialize(new { Current = pins.Windows.Select(pin => pin.GetSnapshot()), Unrestored = unrestored?.Select(item => item.State) });
        if (!force && signature == lastSignature) return Task.CompletedTask;
        var token = policy.Token;
        pending = Task.Run(async () =>
        {
            await storage.WaitAsync(token).ConfigureAwait(false);
            try { Save(frames, token); lastSignature = signature; }
            finally { storage.Release(); }
        }, token);
        return pending;
    }

    private async Task SaveAfterPendingAsync(PinManager pins, IReadOnlyList<PinRestoreItem>? unrestored)
    {
        try { await pending; }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException) { log.Write(DiagnosticEventCode.PinSnapshotFailed, error); }
        await CheckpointAsync(pins, force: true, unrestored);
    }

    public async Task ConfigureAsync(bool allowSnapshots, bool clearExisting)
    {
        enabled = false; policy.Cancel();
        try { await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException) { log.Write(DiagnosticEventCode.PinSnapshotFailed, error); }
        await storage.WaitAsync().ConfigureAwait(false);
        try
        {
            if (clearExisting)
            {
                // A failed disk cleanup must not retain images eligible for later opt-in.
                lastSignature = null;
                unreadPins.Clear(); retainedUnreadPins.Clear(); LastDeferredCount = 0;
                await Task.Run(Clear).ConfigureAwait(false);
            }
            policy.Dispose(); policy = new CancellationTokenSource(); enabled = allowSnapshots;
        }
        finally { storage.Release(); }
    }

    public async Task<IReadOnlyList<PinRestoreItem>> LoadAsync()
    {
        if (!enabled) return [];
        CancellationToken token = policy.Token;
        await storage.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Load(token), token).ConfigureAwait(false); }
        finally { storage.Release(); }
    }

    private void Save((SavedPin State, BitmapSource Image)[] frames, CancellationToken token)
    {
        frames = IncludeUnreadPins(frames, token);
        if (frames.Length > 50) throw new InvalidDataException("Too many saved pins.");
        token.ThrowIfCancellationRequested();
        EnsureSafeAncestors(directory);
        Directory.CreateDirectory(directory);
        Guid generation = Guid.NewGuid();
        string generationDirectory = GenerationPath(generation);
        Directory.CreateDirectory(generationDirectory);
        bool committed = false;
        string temporary = Path.Combine(directory, generation.ToString("N") + ".tmp");
        try
        {
            List<SavedPin> saved = [];
            long bytes = 0, pixels = 0;
            foreach (var frame in frames)
            {
                token.ThrowIfCancellationRequested();
                pixels += checked((long)frame.Image.PixelWidth * frame.Image.PixelHeight);
                if (pixels > 64_000_000) throw new InvalidDataException("Pin snapshot pixel budget exceeded.");
                byte[] png = ImageTransfer.EncodePng(frame.Image); bytes += png.Length;
                if (bytes > 256L * 1024 * 1024) throw new InvalidDataException("Pin snapshot storage budget exceeded.");
                token.ThrowIfCancellationRequested();
                using (var file = new FileStream(Path.Combine(generationDirectory, frame.State.Id.ToString("N") + ".png"), FileMode.CreateNew, FileAccess.Write))
                { file.Write(png); file.Flush(true); }
                var state = frame.State;
                saved.Add(new SavedPin(state.Id, state.X, state.Y, state.Zoom, state.Opacity, state.Topmost,
                    state.Visible, frame.Image.PixelWidth, frame.Image.PixelHeight, Convert.ToHexString(SHA256.HashData(png)))
                    { GroupName = state.GroupName, Locked = state.Locked });
            }
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            { JsonSerializer.Serialize(file, new PinSessionManifest(2, generation, saved)); file.Flush(true); }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, Path.Combine(directory, "session.json"), overwrite: true); committed = true;
            CleanupGenerations(generation);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (!committed) DeleteGeneration(generationDirectory);
        }
    }

    private IReadOnlyList<PinRestoreItem> Load(CancellationToken token)
    {
        LastSkippedCount = 0;
        EnsureSafeAncestors(directory);
        string manifestPath = Path.Combine(directory, "session.json");
        EnsureSafeAncestors(manifestPath);
        if (!File.Exists(manifestPath)) { CleanupGenerations(null); return []; }
        if (new FileInfo(manifestPath).Length > 128 * 1024) throw new InvalidDataException("Pin snapshot manifest too large.");
        var manifest = JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(manifestPath)) ?? throw new InvalidDataException("Invalid pin session.");
        if (manifest.SchemaVersion is not (1 or 2) || manifest.Generation == Guid.Empty || manifest.Pins is null || manifest.Pins.Count > 50)
            throw new InvalidDataException("Unsupported pin session.");
        unreadPins.Clear(); retainedUnreadPins.Clear(); LastDeferredCount = 0; lastSignature = null;
        HashSet<Guid> identifiers = [];
        List<PinRestoreItem> restored = [];
        long pixels = 0, bytes = 0;
        foreach (var pin in manifest.Pins)
        {
            token.ThrowIfCancellationRequested();
            if (pin is null) { LastSkippedCount++; log.Write(DiagnosticEventCode.PinRecoveryFailed); continue; }
            if (!identifiers.Add(pin.Id)) throw new InvalidDataException("Duplicate saved pin ID.");
            try
            {
            if (pin.Id == Guid.Empty || pin.Width <= 0 || pin.Height <= 0 ||
                !double.IsFinite(pin.Zoom) || pin.Zoom <= 0 || pin.Zoom > 16 || !double.IsFinite(pin.Opacity) || pin.Opacity < .1 || pin.Opacity > 1)
                throw new InvalidDataException("Invalid pin state.");
            if (PinNames.Normalize(pin.GroupName) != pin.GroupName) throw new InvalidDataException("Invalid pin group.");
            long candidatePixels = checked(pixels + (long)pin.Width * pin.Height);
            if (candidatePixels > 64_000_000) throw new InvalidDataException("Saved pin pixel budget exceeded.");
            BitmapSource image = ReadStoredImage(pin, manifest.Generation, 256L * 1024 * 1024 - bytes, token, out int encodedLength);
            restored.Add(new PinRestoreItem(pin, image));
            pixels = candidatePixels; bytes += encodedLength;
            }
            catch (Exception error) when (error is UnauthorizedAccessException ||
                error is IOException and not FileNotFoundException and not DirectoryNotFoundException)
            { unreadPins.Add((manifest.Generation, pin)); log.Write(DiagnosticEventCode.PinRecoveryFailed, error); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException or OverflowException)
            { LastSkippedCount++; log.Write(DiagnosticEventCode.PinRecoveryFailed, error); }
        }
        unreadBytesRemaining = 256L * 1024 * 1024 - bytes;
        LastDeferredCount = unreadPins.Count;
        CleanupGenerations(manifest.Generation);
        return restored;
    }

    // Called only under the storage gate. Keep successfully retried rasters for every later
    // checkpoint: they have not been opened in the UI and are absent from the live manager.
    private (SavedPin State, BitmapSource Image)[] IncludeUnreadPins((SavedPin State, BitmapSource Image)[] frames, CancellationToken token)
    {
        var currentIds = frames.Select(frame => frame.State.Id).ToHashSet();
        unreadPins.RemoveAll(pin => currentIds.Contains(pin.State.Id));
        retainedUnreadPins.RemoveAll(pin => currentIds.Contains(pin.State.Id));
        LastDeferredCount = unreadPins.Count + retainedUnreadPins.Count;
        long pixels = frames.Sum(frame => (long)frame.Image.PixelWidth * frame.Image.PixelHeight)
            + retainedUnreadPins.Sum(pin => (long)pin.Image.PixelWidth * pin.Image.PixelHeight)
            + unreadPins.Sum(pin => (long)pin.State.Width * pin.State.Height);
        if (frames.Length + LastDeferredCount > 50 || pixels > 64_000_000)
            throw new InvalidDataException("Deferred pin snapshot budget exceeded.");
        while (unreadPins.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var pending = unreadPins[0];
            var image = ReadStoredImage(pending.State, pending.Generation, unreadBytesRemaining, token, out int encodedLength);
            retainedUnreadPins.Add(new PinRestoreItem(pending.State, image));
            unreadPins.RemoveAt(0); unreadBytesRemaining -= encodedLength;
        }
        return retainedUnreadPins.Select(pin => (pin.State, pin.Image)).Concat(frames).ToArray();
    }

    private BitmapSource ReadStoredImage(SavedPin pin, Guid generation, long remainingBytes, CancellationToken token, out int encodedLength)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(GenerationPath(generation), pin.Id.ToString("N") + ".png");
        EnsureSafeAncestors(path);
        byte[] png;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            long size = file.Length;
            if (size > 128 * 1024 * 1024 || size > remainingBytes) throw new InvalidDataException("Saved pin storage budget exceeded.");
            png = new byte[checked((int)size)]; file.ReadExactly(png);
        }
        token.ThrowIfCancellationRequested();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(png)), pin.Sha256, StringComparison.Ordinal)) throw new InvalidDataException("Saved pin checksum mismatch.");
        BitmapSource image = ImageTransfer.LoadPng(png);
        if (image.PixelWidth != pin.Width || image.PixelHeight != pin.Height) throw new InvalidDataException("Saved pin dimensions mismatch.");
        token.ThrowIfCancellationRequested();
        encodedLength = png.Length;
        return image;
    }

    public static PinWindow Restore(PinManager manager, PinRestoreItem item)
    {
        var pin = manager.Create(item.Image, new PixelPoint(item.State.X, item.State.Y));
        try
        {
            pin.SetZoom(item.State.Zoom, new PixelPoint(pin.PhysicalBounds.X, pin.PhysicalBounds.Y));
            pin.SetOpacity(item.State.Opacity); pin.Topmost = item.State.Topmost;
            pin.SetGroup(item.State.GroupName); pin.SetLocked(item.State.Locked);
            // Pass-through is deliberately never restored: every restored window must remain recoverable.
            if (!item.State.Visible) pin.Hide();
            return pin;
        }
        catch { pin.Close(); throw; }
    }

    private string GenerationPath(Guid generation) => Path.Combine(directory, "generation-" + generation.ToString("N"));
    private void Clear()
    {
        EnsureSafeAncestors(directory);
        if (!Directory.Exists(directory)) return;
        File.Delete(Path.Combine(directory, "session.json"));
        CleanupGenerations(null);
    }
    private void CleanupGenerations(Guid? preserve)
    {
        EnsureSafeAncestors(directory);
        if (!Directory.Exists(directory)) return;
        foreach (string path in Directory.EnumerateDirectories(directory, "generation-*"))
        {
            string name = Path.GetFileName(path);
            if (Guid.TryParseExact(name[11..], "N", out var generation) && generation != preserve) DeleteGeneration(path);
        }
        foreach (string path in Directory.EnumerateFiles(directory, "*.tmp"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) File.Delete(path);
    }
    private void DeleteGeneration(string path)
    {
        string fullPath = Path.GetFullPath(path);
        EnsureSafeAncestors(fullPath);
        string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(fullPath)) return;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || new DirectoryInfo(fullPath).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Unexpected pin session location.");
        foreach (string file in Directory.EnumerateFiles(fullPath, "*.png"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) File.Delete(file);
        // Never recursively remove unknown files or folders.
        if (!Directory.EnumerateFileSystemEntries(fullPath).Any()) Directory.Delete(fullPath);
    }

    private static void EnsureSafeAncestors(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Pin session paths cannot traverse a link or junction.");
    }
}
