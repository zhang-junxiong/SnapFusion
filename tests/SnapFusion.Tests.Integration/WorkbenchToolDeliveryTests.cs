using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WorkbenchReportsRejectedToolDeliveryDuringExitAndAcceptsRetryAfterFailure(bool edit) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var sessions = ExitField<PinSessionService>(window, "pinSessions");
        var gate = ExitField<SemaphoreSlim>(sessions, "storage");
        bool held = false; FileStream? locked = null; Task? exit = null;
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            window.SetImage(Fixture()); var original = window.Editor;
            window.Pins.Create(Fixture()).Topmost = false;
            await (Task)typeof(WorkbenchWindow).GetMethod("OpenAdvancedToolsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            var tools = ExitField<AdvancedToolsWindow>(window, "advancedWindow");
            var deliver = ExitField<Func<BitmapSource, bool>>(tools, edit ? "useImage" : "pin");
            await sessions.CheckpointAsync(window.Pins, true);
            locked = new(Path.Combine(directory, "pins", "session.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            exit = window.CloseSessionAsync(); Assert.False(exit.IsCompleted);
            Assert.False(deliver(Fixture())); Assert.Same(original, window.Editor); Assert.Single(window.Pins.Windows);
            gate.Release(); held = false; await exit;
            Assert.True(tools.IsEnabled); Assert.True(deliver(Fixture()));
            if (edit) Assert.NotSame(original, window.Editor); else Assert.Equal(2, window.Pins.Count);
        }
        finally
        {
            if (held) gate.Release(); if (exit is not null) await exit;
            locked?.Dispose(); await window.CloseSessionAsync();
        }
    });
}
