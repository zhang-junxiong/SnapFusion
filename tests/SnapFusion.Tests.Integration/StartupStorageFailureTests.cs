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
    [Theory]
    [InlineData("exit")]
    [InlineData("settings")]
    [InlineData("sensitive")]
    [InlineData("sensitive-while-locked")]
    [InlineData("settings-while-locked")]
    public Task StartupStorageFailureCanRecoverWithoutLosingOldOrNewPins(string action) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var previous = initial.Create(Fixture()); previous.Topmost = false; previous.SetGroup("previous");
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        string marker = Path.Combine(directory, "session.running");
        FileStream? locked = new(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Assert.ThrowsAsync<IOException>(() => window.PersistenceReady);
            var added = window.Pins.Create(Fixture()); added.Topmost = false; added.SetGroup("new");
            window.SetImage(Fixture());
            await window.CloseSessionAsync(); Assert.True(window.IsVisible); Assert.Single(window.Pins.Windows);
            if (!action.EndsWith("while-locked", StringComparison.Ordinal)) { locked.Dispose(); locked = null; }
            if (action != "exit")
            {
                bool sensitive = action.StartsWith("sensitive", StringComparison.Ordinal);
                int before = window.Pins.Count;
                Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = sensitive, HistoryEnabled = !sensitive }));
                Assert.Equal(sensitive || locked is not null ? before : 2, window.Pins.Count);
                Assert.Equal(sensitive, store.Load().Settings.SensitiveMode);
                if (!sensitive && locked is null)
                {
                    Assert.True(window.PersistenceReady.IsCompletedSuccessfully);
                    await window.ApplySettingsAsync(window.CurrentSettings); Assert.Equal(2, window.Pins.Count);
                    Guid id = Guid.NewGuid(); window.SetImage(Fixture(), sessionId: id);
                    await window.SaveCurrentAsync(bitmap => { ImageTransfer.Save(bitmap, Path.Combine(directory, "after-retry.png")); return true; });
                    await window.History.DrainAsync(); Assert.NotNull(await window.History.ReadAsync(repository => repository.Get(id)));
                }
                if (!sensitive && locked is not null)
                {
                    string manifest = Path.Combine(directory, "pins", "session.json"); byte[] original = File.ReadAllBytes(manifest);
                    var timer = (DispatcherTimer)typeof(WorkbenchWindow).GetField("checkpointTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                    int ticks = 0; var observed = new TaskCompletionSource();
                    timer.Tick += (_, _) => { if (++ticks >= 3) observed.TrySetResult(); };
                    timer.Interval = TimeSpan.FromMilliseconds(20); timer.Start();
                    await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)); timer.Stop();
                    Assert.Equal(original, File.ReadAllBytes(manifest)); Assert.True(window.PersistenceReady.IsFaulted);
                }
            }
            locked?.Dispose(); locked = null;
            await window.CloseSessionAsync();
            Assert.False(window.IsVisible); Assert.Empty(window.Pins.Windows); Assert.False(File.Exists(marker));
            await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
            Assert.Equal(action.StartsWith("sensitive", StringComparison.Ordinal) ? 0 : 2, loaded.Count);
            if (loaded.Count > 0)
            {
                Assert.Contains(loaded, pin => pin.State.GroupName == "previous");
                Assert.Contains(loaded, pin => pin.State.GroupName == "new");
            }
        }
        finally
        {
            locked?.Dispose(); await window.CloseSessionAsync();
            // Also releases windows on the deliberately failing pre-fix run.
            window.Pins.CloseAll(); await saved.ConfigureAsync(false, false);
        }
    });
}
