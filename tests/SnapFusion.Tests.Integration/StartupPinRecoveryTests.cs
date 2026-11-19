using System.IO;
using System.Reflection;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task StartupCapacityFailureRetainsOldPinUntilACompleteSnapshotFits() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var settings = new AppSettingsStore(Path.Combine(directory, "config.json"));
        settings.Save(settings.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        string root = Path.Combine(directory, "pins");
        var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        Guid oldId;
        using (var initial = new PinManager())
        {
            var pin = initial.Create(Fixture()); pin.Topmost = false; pin.SetGroup("previous"); oldId = pin.Id;
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        byte[] committed = File.ReadAllBytes(Path.Combine(root, "session.json"));
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken); bool held = true;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(window.PersistenceReady.IsCompleted);
            for (int index = 0; index < 50; index++)
            { var pin = window.Pins.Create(Fixture()); pin.Topmost = false; pin.SetGroup("current"); }
            gate.Release(); held = false; await window.PersistenceReady;
            Assert.Equal(50, window.Pins.Count);
            await window.CloseSessionAsync();
            var after = System.Text.Json.JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(Path.Combine(root, "session.json")))!;
            Assert.True(after.Pins.Any(pin => pin.Id == oldId), "Existing saved pin was removed from the committed manifest.");
            Assert.True(window.IsVisible, "An incomplete snapshot must not close the only live copies.");
            Assert.Equal(committed, File.ReadAllBytes(Path.Combine(root, "session.json")));
            window.Pins.Windows[0].Close();
            await window.CloseSessionAsync();
            Assert.False(window.IsVisible);
            await saved.ConfigureAsync(true, false);
            var restored = await saved.LoadAsync();
            Assert.Equal(50, restored.Count);
            var old = Assert.Single(restored, item => item.State.GroupName == "previous");
            Assert.Equal(oldId, old.State.Id);
            Assert.Equal(ImageTransfer.EncodePng(Fixture()), ImageTransfer.EncodePng(old.Image));
            Assert.Equal(49, restored.Count(item => item.State.GroupName == "current"));
        }
        finally
        {
            if (held) gate.Release();
            window.Pins.CloseAll(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task TemporarilyLockedSnapshotSurvivesExitAndSubsequentCheckpoints(bool clearPolicy, bool fillCapacity) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var settings = new AppSettingsStore(Path.Combine(directory, "config.json"));
        settings.Save(settings.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        string root = Path.Combine(directory, "pins");
        var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var blocked = initial.Create(Fixture()); blocked.Topmost = false; blocked.SetGroup("blocked"); blocked.Rotate90();
            var available = initial.Create(Fixture()); available.Topmost = false; available.SetGroup("available");
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        byte[] committed = File.ReadAllBytes(Path.Combine(root, "session.json"));
        var manifest = System.Text.Json.JsonSerializer.Deserialize<PinSessionManifest>(committed)!;
        var blockedState = manifest.Pins.Single(pin => pin.GroupName == "blocked");
        string path = Path.Combine(root, "generation-" + manifest.Generation.ToString("N"), blockedState.Id.ToString("N") + ".png");
        byte[] expectedBlockedPng = File.ReadAllBytes(path);
        FileStream? held = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); Assert.Single(window.Pins.Windows);
            var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.Equal(0, sessions.LastSkippedCount); Assert.Equal(1, sessions.LastDeferredCount);
            window.SetImage(Fixture()); var editor = window.Editor; Assert.NotNull(editor);
            if (fillCapacity)
                for (int index = 0; index < 49; index++)
                { var pin = window.Pins.Create(Fixture()); pin.Topmost = false; pin.SetGroup("new"); }
            await window.CloseSessionAsync();
            Assert.True(window.IsVisible); Assert.True(window.IsEnabled); Assert.Same(editor, window.Editor);
            Assert.Equal(committed, File.ReadAllBytes(Path.Combine(root, "session.json")));
            held.Dispose(); held = null;
            if (fillCapacity)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => sessions.CheckpointAsync(window.Pins, true));
                Assert.Equal(committed, File.ReadAllBytes(Path.Combine(root, "session.json")));
                window.Pins.Windows.Last().Close();
            }
            await sessions.CheckpointAsync(window.Pins, true);
            await sessions.CheckpointAsync(window.Pins, true);
            if (clearPolicy)
            {
                await sessions.ConfigureAsync(false, true);
                Assert.Equal(0, sessions.LastDeferredCount);
                await sessions.ConfigureAsync(true, false);
            }
            await window.CloseSessionAsync(); Assert.False(window.IsVisible);
            await saved.ConfigureAsync(true, false); var restored = await saved.LoadAsync();
            Assert.Equal(fillCapacity ? 50 : clearPolicy ? 1 : 2, restored.Count);
            if (clearPolicy) Assert.DoesNotContain(restored, pin => pin.State.GroupName == "blocked");
            else
            {
                var blocked = Assert.Single(restored, pin => pin.State.GroupName == "blocked");
                Assert.Equal(blockedState.Id, blocked.State.Id);
                Assert.Equal(expectedBlockedPng, ImageTransfer.EncodePng(blocked.Image));
            }
            Assert.Single(restored, pin => pin.State.GroupName == "available");
            if (fillCapacity) Assert.Equal(48, restored.Count(pin => pin.State.GroupName == "new"));
        }
        finally
        {
            held?.Dispose(); window.Pins.CloseAll(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedSnapshotClearCannotResurrectUnreadPinsAfterOptIn(bool sensitive) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var settings = new AppSettingsStore(Path.Combine(directory, "config.json"));
        settings.Save(settings.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        string root = Path.Combine(directory, "pins");
        var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var deferred = initial.Create(Fixture()); deferred.Topmost = false; deferred.SetGroup("deferred-private");
            var visible = initial.Create(Fixture()); visible.Topmost = false; visible.SetGroup("visible");
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        string ManifestPath() => Path.Combine(root, "session.json");
        string DeferredPath()
        {
            var manifest = System.Text.Json.JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(ManifestPath()))!;
            var pin = manifest.Pins.Single(pin => pin.GroupName == "deferred-private");
            return Path.Combine(root, "generation-" + manifest.Generation.ToString("N"), pin.Id.ToString("N") + ".png");
        }
        FileStream? held = new(DeferredPath(), FileMode.Open, FileAccess.Read, FileShare.None);
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); Assert.Single(window.Pins.Windows);
            var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            held.Dispose(); held = null;
            await sessions.CheckpointAsync(window.Pins, true);
            Assert.Equal(1, sessions.LastDeferredCount);
            held = new FileStream(DeferredPath(), FileMode.Open, FileAccess.Read, FileShare.None);
            string? error = await window.ApplySettingsAsync(sensitive
                ? window.CurrentSettings with { SensitiveMode = true }
                : window.CurrentSettings with { RestorePins = false });
            Assert.NotNull(error);
            Assert.True(sensitive ? window.CurrentSettings.SensitiveMode : !window.CurrentSettings.RestorePins);
            held.Dispose(); held = null;
            Assert.Equal(0, sessions.LastDeferredCount);
            Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = false, RestorePins = true }));
            await sessions.CheckpointAsync(window.Pins);
            var after = System.Text.Json.JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(ManifestPath()))!;
            Assert.DoesNotContain(after.Pins, pin => pin.GroupName == "deferred-private");
            Assert.Equal("visible", Assert.Single(after.Pins).GroupName);
            Assert.Equal(0, sessions.LastDeferredCount);
            await window.CloseSessionAsync();
        }
        finally
        {
            held?.Dispose(); window.Pins.CloseAll(); await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
        }
    });

    [Fact]
    public Task MergedSnapshotOverCapacityPreservesTheCommittedGeneration() => OnSta(async () =>
    {
        using var pins = new PinManager(); pins.Create(Fixture()).Topmost = false;
        string root = Path.Combine(directory, "pins");
        var saved = new PinSessionService(root, new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        try
        {
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(pins, true);
            var original = Assert.Single(await saved.LoadAsync()); byte[] manifest = File.ReadAllBytes(Path.Combine(root, "session.json"));
            var overflow = Enumerable.Range(0, 50).Select(_ => original with { State = original.State with { Id = Guid.NewGuid() } }).ToArray();
            await Assert.ThrowsAsync<InvalidDataException>(() => saved.CheckpointAsync(pins, true, overflow));
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(root, "session.json")));
            Assert.Equal(original.State.Sha256, Assert.Single(await saved.LoadAsync()).State.Sha256);
        }
        finally { await saved.ConfigureAsync(false, false); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NonForcedCheckpointRetainsSameSizePixelTransforms(bool mirror) => OnSta(async () =>
    {
        using var pins = new PinManager(); var pin = pins.Create(Fixture()); pin.Topmost = false;
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        try
        {
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(pins);
            string originalHash = Assert.Single(await saved.LoadAsync()).State.Sha256;
            if (mirror) pin.Mirror(); else { pin.Rotate90(); pin.Rotate90(); }
            byte[] expected = ImageTransfer.EncodePng(pin.GetImage());
            await saved.CheckpointAsync(pins);
            var restored = Assert.Single(await saved.LoadAsync());
            Assert.NotEqual(originalHash, restored.State.Sha256);
            Assert.Equal(expected, ImageTransfer.EncodePng(restored.Image));
        }
        finally { await saved.ConfigureAsync(false, false); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExitWhileStartupRestoreWaitsPreservesOldAndNewPins(bool addNewPin) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        Guid previousId;
        using (var initial = new PinManager())
        {
            var pin = initial.Create(Fixture()); pin.Topmost = false; pin.SetGroup("previous"); pin.SetLocked(true); pin.SetOpacity(.4); pin.Hide(); previousId = pin.Id;
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken); bool held = true;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(window.PersistenceReady.IsCompleted);
            if (addNewPin) { var pin = window.Pins.Create(Fixture()); pin.Topmost = false; pin.Rotate90(); pin.SetGroup("new"); }
            Task exit = window.CloseSessionAsync(); Assert.False(exit.IsCompleted);
            gate.Release(); held = false; await exit;
            Assert.False(window.IsVisible); Assert.Empty(window.Pins.Windows);
            await saved.ConfigureAsync(true, false); var restored = await saved.LoadAsync();
            Assert.Equal(addNewPin ? 2 : 1, restored.Count);
            var previous = Assert.Single(restored, p => p.State.GroupName == "previous");
            Assert.Equal(previousId, previous.State.Id); Assert.True(previous.State.Locked);
            Assert.False(previous.State.Visible); Assert.False(previous.State.Topmost); Assert.Equal(.4, previous.State.Opacity);
            Assert.Equal(48, previous.Image.PixelWidth); Assert.Equal(32, previous.Image.PixelHeight);
            if (addNewPin) { var added = Assert.Single(restored, p => p.State.GroupName == "new"); Assert.Equal(32, added.Image.PixelWidth); Assert.Equal(48, added.Image.PixelHeight); }
            Assert.False(File.Exists(Path.Combine(directory, "session.running")));
        }
        finally
        {
            if (held) gate.Release();
            await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
        }
    });

    [Fact]
    public Task PinsClosedAfterCompletedStartupAreNotResurrectedOnExit() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        { initial.Create(Fixture()).Topmost = false; await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false); }
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); Assert.Single(window.Pins.Windows);
            window.Pins.CloseAll(); await window.CloseSessionAsync();
            await saved.ConfigureAsync(true, false); Assert.Empty(await saved.LoadAsync());
        }
        finally { await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false); }
    });
}
