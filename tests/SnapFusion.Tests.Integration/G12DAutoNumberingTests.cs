using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

/// <summary>G12D: opt-in auto numbering of the default saved file name. Decision recorded in tasks/Handoff-G12-P2.md:
/// numbering applies to the file name only (never image content, history internals or the clipboard) and is off by default.</summary>
[Collection("desktop-fixtures")]
public sealed class G12DAutoNumberingTests
{
    [Fact]
    public Task AutoNumberEnabledAppendsSequentialSuffixToSaveDialogFileName() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12D", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        File.WriteAllText(Path.Combine(database, "config.json"),
            JsonSerializer.Serialize(new { schemaVersion = 2, autoNumberFiles = true }));
        try
        {
            var window = new WorkbenchWindow(false, database) { ShowActivated = false };
            try
            {
                string first = window.ComposeDefaultSaveFileName();
                string second = window.ComposeDefaultSaveFileName();
                Assert.Matches(@"^SnapFusion-\d{8}-\d{6}-0001\.png$", first);
                Assert.Matches(@"^SnapFusion-\d{8}-\d{6}-0002\.png$", second);
                Assert.NotEqual(first, second);
            }
            finally { window.Close(); await window.CloseSessionAsync(); }
        }
        finally { try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public Task DisabledByDefaultAndKeepsTimestampOnlyName() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12D", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        try
        {
            var window = new WorkbenchWindow(false, database) { ShowActivated = false };
            try
            {
                string first = window.ComposeDefaultSaveFileName();
                string second = window.ComposeDefaultSaveFileName();
                Assert.Matches(@"^SnapFusion-\d{8}-\d{6}\.png$", first);
                Assert.DoesNotContain("-000", first);
                Assert.Equal(first[..^4], second[..^4]);
            }
            finally { window.Close(); await window.CloseSessionAsync(); }
        }
        finally { try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public Task SettingRoundTripsThroughSettingsStore() => OnSta(async () =>
    {
        string database = Path.Combine(Path.GetTempPath(), "SnapFusionG12D", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(database);
        try
        {
            string path = Path.Combine(database, "config.json");
            var store = new AppSettingsStore(path);
            store.Save(new AppSettings { AutoNumberFiles = true });
            var reloaded = new AppSettingsStore(path).Load();
            Assert.Null(reloaded.WarningCode);
            Assert.True(reloaded.Settings.AutoNumberFiles);
            var before = File.ReadAllBytes(path);
            store.Save(reloaded.Settings with { AutoNumberFiles = false });
            Assert.False(new AppSettingsStore(path).Load().Settings.AutoNumberFiles);
            Assert.NotEqual(before, File.ReadAllBytes(path));
            await Task.CompletedTask;
        }
        finally { try { Directory.Delete(database, recursive: true); } catch (IOException) { } }
    });

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion isolated auto-number test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}