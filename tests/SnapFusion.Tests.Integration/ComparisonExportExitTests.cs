using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Interop;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExitWaitsForCurrentAndPreviouslyClosedDifferenceExports(bool reopen) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? first = null, second = null, exit = null;
        try
        {
            await ShowReadyAsync(window);
            nint handle = new WindowInteropHelper(window).Handle;
            async Task<ComparisonWindow> Open()
            {
                await (Task)typeof(WorkbenchWindow).GetMethod("OpenComparisonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                var comparison = ExitField<ComparisonWindow>(window, "comparisonWindow");
                await comparison.PendingCommand;
                await comparison.SetImageAsync(true, Fixture()); await comparison.SetImageAsync(false, Fixture());
                await comparison.PendingOperation; Assert.NotNull(comparison.CurrentMetrics);
                return comparison;
            }
            async Task Begin(ComparisonWindow tools, TaskCompletionSource gate, Action<Task> remember, string name)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                remember(tools.SaveDifferenceToAsync(() => Path.Combine(directory, name), async (image, path, token) =>
                { entered.SetResult(); await gate.Task; await ImageTransfer.SaveAsync(image, path, token); }));
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            var firstWindow = await Open(); await Begin(firstWindow, release, task => first = task, "first.png");
            if (reopen)
            {
                firstWindow.Close(); var secondWindow = await Open();
                await Begin(secondWindow, secondRelease, task => second = task, "second.png");
            }
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [null]);
            var recording = ExitField<RecordingWindow>(window, "recordingWindow");
            exit = window.CloseSessionAsync();
            await WaitForExitUiAsync(() => !recording.IsVisible);
            Assert.True(recording.CleanupTask.IsCompletedSuccessfully);
            Assert.False(exit.IsCompleted); window.Close(); Assert.True(IsWindow(handle));
            release.SetResult(); await first!;
            if (reopen) { Assert.False(exit.IsCompleted); Assert.True(IsWindow(handle)); secondRelease.SetResult(); await second!; }
            await exit; Assert.False(IsWindow(handle));
            Assert.False(File.Exists(Path.Combine(directory, "first.png"))); Assert.False(File.Exists(Path.Combine(directory, "second.png")));
        }
        finally
        {
            release.TrySetResult(); secondRelease.TrySetResult();
            if (first is not null) await first; if (second is not null) await second;
            if (exit is not null) await exit; await window.CloseSessionAsync();
        }
    });
}
