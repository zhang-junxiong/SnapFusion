using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using SnapFusion.App.Diagnostics;

namespace SnapFusion.Tests.Integration;

public sealed class M8SoakProbeTests
{
    [Fact]
    public Task SixSecondProbeProducesACompletedReportAndReleasesWindows() => OnSta(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusionSoakProbe", Guid.NewGuid().ToString("N"));
        try
        {
            int exit = await M8SoakProbe.RunAsync(directory, 6);
            Assert.Equal(0, exit);
            string path = Path.Combine(directory, "report.json");
            Assert.True(File.Exists(path));
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            var root = report.RootElement;
            Assert.Equal("finished", root.GetProperty("phase").GetString());
            Assert.Equal("passed", root.GetProperty("outcome").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("failure").ValueKind);
            Assert.True(root.GetProperty("elapsedLoadSeconds").GetDouble() >= 6);
            Assert.True(root.GetProperty("allWindowsReleased").GetBoolean());
            Assert.True(root.GetProperty("pinCount").GetInt32() == 0);
            Assert.True(File.Exists(Path.Combine(directory, "samples.jsonl")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    });

    private static async Task OnSta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
