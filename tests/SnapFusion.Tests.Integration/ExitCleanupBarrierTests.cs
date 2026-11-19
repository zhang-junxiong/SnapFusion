using System.IO;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task RepeatedCloseCannotBypassPendingHistoryCleanup(bool discard, bool queuedWrite) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        using var release = new ManualResetEventSlim(); Task<bool>? reader = null; Task? exit = null; FileStream? locked = null;
        try
        {
            await ShowReadyAsync(window); var pin = window.Pins.Create(Fixture()); pin.Topmost = false;
            nint handle = new WindowInteropHelper(window).Handle, pinHandle = new WindowInteropHelper(pin).Handle;
            if (discard)
            {
                Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true }));
                // Force a failed final commit without changing the user's filesystem.
                string manifest = Path.Combine(directory, "pins", "session.json"); Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                locked = new(manifest, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                await window.CloseSessionAsync(); Assert.True(window.IsVisible);
            }
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reader = window.History.ReadAsync(_ => { entered.SetResult(); release.Wait(TestContext.Current.CancellationToken); return true; });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Guid id = Guid.NewGuid();
            if (queuedWrite) Assert.True(window.History.TryEnqueue(id, Fixture(), "capture", null));
            exit = discard ? window.DiscardFailedExitAsync(() => true) : window.CloseSessionAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(exit.IsCompleted);
            int heartbeats = 0;
            await window.Dispatcher.InvokeAsync(() => heartbeats++);
            Assert.Equal(1, heartbeats); // Waiting for owned storage must leave the dispatcher responsive.
            window.Close(); window.Close();
            Assert.True(window.IsVisible); Assert.True(IsWindow(handle)); Assert.True(IsWindow(pinHandle));
            release.Set(); await reader; await exit;
            Assert.False(window.IsVisible); Assert.False(IsWindow(handle)); Assert.False(IsWindow(pinHandle));
            Assert.Equal(discard, File.Exists(Path.Combine(directory, "session.running")));
            if (queuedWrite)
            {
                await using var verify = new HistoryService(Path.Combine(directory, "history"), new SnapFusion.Infrastructure.SafeDiagnosticsLog(Path.Combine(directory, "verify-log")), _ => { });
                Assert.NotNull(await verify.ReadAsync(repository => repository.Get(id)));
            }
        }
        finally
        {
            release.Set(); if (reader is not null) await reader; if (exit is not null) await exit;
            locked?.Dispose(); await window.CloseSessionAsync();
        }
    });
}
