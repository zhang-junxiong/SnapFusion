using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StartupOverflowRetainsUnopenedPinsUntilRetryOrPrivacyChange(bool sensitiveMode) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var pin = initial.Create(Fixture()); pin.Topmost = false; pin.SetGroup("previous");
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        string manifest = Path.Combine(directory, "pins", "session.json"); byte[] original = File.ReadAllBytes(manifest);
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken); bool held = true;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            for (int index = 0; index < 50; index++) window.Pins.Create(Fixture()).Topmost = false;
            Task exit = window.CloseSessionAsync(); gate.Release(); held = false; await exit;
            Assert.True(window.IsEnabled); Assert.True(window.IsVisible); Assert.Equal(50, window.Pins.Count);
            Assert.Equal(original, File.ReadAllBytes(manifest));
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text.Contains("1 张旧贴图暂未打开"));
            window.Pins.Windows[0].Close();
            if (sensitiveMode)
            {
                Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = true }));
                Assert.False(File.Exists(manifest));
                Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = false }));
            }
            else
            {
                // Exercise the resumed timer, not just the forced retry path.
                var timer = (DispatcherTimer)typeof(WorkbenchWindow).GetField("checkpointTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                timer.Interval = TimeSpan.FromMilliseconds(20);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (true)
                {
                    // Observe committed snapshots under the same gate as the writer. Opening
                    // session.json concurrently can itself prevent its atomic Windows rename.
                    await gate.WaitAsync(deadline.Token);
                    bool unchanged;
                    try { unchanged = File.ReadAllBytes(manifest).SequenceEqual(original); }
                    finally { gate.Release(); }
                    if (!unchanged) break;
                    await Task.Delay(25, deadline.Token);
                }
                timer.Stop();
                await (Task)typeof(PinSessionService).GetField("pending", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
                await saved.ConfigureAsync(true, false); var periodic = await saved.LoadAsync();
                Assert.Equal(50, periodic.Count); Assert.Contains(periodic, item => item.State.GroupName == "previous");
                await saved.ConfigureAsync(false, false);
            }
            await window.CloseSessionAsync();
            await saved.ConfigureAsync(true, false); var loaded = await saved.LoadAsync();
            Assert.Equal(sensitiveMode ? 49 : 50, loaded.Count);
            Assert.Equal(!sensitiveMode, loaded.Any(item => item.State.GroupName == "previous"));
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
    [InlineData(true, true)]
    public Task SnapshotFailureCancelsExitAndRetainsPinsForRetry(bool duringStartup, bool removePrevious) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var store = new AppSettingsStore(Path.Combine(directory, "config.json"));
        store.Save(store.Load().Settings with { RestorePins = true, HistoryEnabled = false });
        var saved = new PinSessionService(Path.Combine(directory, "pins"), new SafeDiagnosticsLog(Path.Combine(directory, "test-logs")));
        using (var initial = new PinManager())
        {
            var previous = initial.Create(Fixture()); previous.Topmost = false; previous.SetGroup("previous"); previous.Hide();
            await saved.ConfigureAsync(true, false); await saved.CheckpointAsync(initial, true); await saved.ConfigureAsync(false, false);
        }
        string manifest = Path.Combine(directory, "pins", "session.json"); byte[] original = File.ReadAllBytes(manifest);
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = (PinSessionService)typeof(WorkbenchWindow).GetField("pinSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var gate = (SemaphoreSlim)typeof(PinSessionService).GetField("storage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sessions)!;
        bool held = false;
        try
        {
            if (duringStartup) { await gate.WaitAsync(TestContext.Current.CancellationToken); held = true; window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
            else await ShowReadyAsync(window);
            window.SetImage(Fixture()); byte[] currentImage = ImageTransfer.EncodePng(window.Editor!.Export());
            var added = window.Pins.Create(Fixture()); added.Topmost = false; added.Rotate90(); added.SetGroup("new");
            using (var locked = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Task exit = window.CloseSessionAsync();
                if (held)
                {
                    Assert.False(exit.IsCompleted);
                    window.Close(); Assert.True(window.IsVisible); // A concurrent native close cannot bypass the checkpoint.
                    bool pinActionRan = false;
                    typeof(WorkbenchWindow).GetMethod("RunPinAction", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [new Action(() => pinActionRan = true)]);
                    Assert.False(pinActionRan);
                    gate.Release(); held = false;
                }
                await exit;
                Assert.True(window.IsVisible); Assert.True(window.IsEnabled);
                Assert.Equal(2, window.Pins.Windows.Count);
                Assert.Contains(window.Pins.Windows, pin => pin.GetSnapshot().GroupName == "previous" && !pin.IsVisible);
                Assert.Contains(window.Pins.Windows, pin => ReferenceEquals(pin, added));
                Assert.Equal(currentImage, ImageTransfer.EncodePng(window.Editor.Export()));
                Assert.Equal(original, File.ReadAllBytes(manifest));
                Assert.True(File.Exists(Path.Combine(directory, "session.running")));
                Assert.Contains(Descendants<TextBlock>(window), text => text.Text.Contains("退出已取消"));
                // A second failed attempt must remain recoverable and must not duplicate startup pins.
                await window.CloseSessionAsync(); Assert.Equal(2, window.Pins.Windows.Count); Assert.True(window.IsEnabled);
                string exported = Path.Combine(directory, "after-failure.png");
                await window.SaveCurrentAsync(bitmap => { ImageTransfer.Save(bitmap, exported); return true; });
                Assert.True(File.Exists(exported));
                if (removePrevious) window.Pins.Windows.Single(pin => pin.GetSnapshot().GroupName == "previous").Close();
            }
            await window.CloseSessionAsync(); Assert.False(window.IsVisible); Assert.Empty(window.Pins.Windows);
            await saved.ConfigureAsync(true, false); var restored = await saved.LoadAsync(); Assert.Equal(removePrevious ? 1 : 2, restored.Count);
            Assert.Equal(!removePrevious, restored.Any(pin => pin.State.GroupName == "previous"));
            Assert.Contains(restored, pin => pin.State.GroupName == "new" && pin.Image.PixelWidth == 32 && pin.Image.PixelHeight == 48);
            Assert.False(File.Exists(Path.Combine(directory, "session.running")));
        }
        finally
        {
            if (held) gate.Release();
            await window.CloseSessionAsync(); await saved.ConfigureAsync(false, false);
        }
    });
}
