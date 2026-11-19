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
    public Task ExitWaitsForHistoryExportsAcrossPageNavigation(bool reopen) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? first = null, second = null, exit = null;
        try
        {
            await ShowReadyAsync(window); Assert.True(window.History.TryEnqueue(Guid.NewGuid(), Fixture(), "capture")); await window.History.DrainAsync();
            nint handle = new WindowInteropHelper(window).Handle;
            async Task<HistoryView> Open()
            {
                typeof(WorkbenchWindow).GetMethod("OpenHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                var history = ExitField<HistoryView>(window, "historyPage");
                await WaitForExitUiAsync(() => Descendants<ListBox>(history).SingleOrDefault()?.Items.Count == 1);
                Descendants<ListBox>(history).Single().SelectedIndex = 0;
                await WaitForExitUiAsync(() => ExitField<Image>(history, "preview").Source is not null && !ExitField<bool>(history, "busy"));
                return history;
            }
            async Task Begin(HistoryView history, TaskCompletionSource gate, Action<Task> remember, string name)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                remember(history.ExportSelectedAsync(() => Path.Combine(directory, name), async (image, path, token) =>
                { entered.SetResult(); await gate.Task; await ImageTransfer.SaveAsync(image, path, token); }));
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            var firstWindow = await Open(); await Begin(firstWindow, release, task => first = task, "first.png");
            if (reopen)
            {
                window.NavigateTo(WorkbenchPage.Tools);
                window.NavigateTo(WorkbenchPage.History);
                Assert.Same(firstWindow, window.HistoryPage);
                Assert.False(first!.IsCompleted);
            }
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [null]);
            var recording = ExitField<RecordingWindow>(window, "recordingWindow");
            exit = window.CloseSessionAsync();
            await WaitForExitUiAsync(() => !recording.IsVisible);
            Assert.True(recording.CleanupTask.IsCompletedSuccessfully);
            Assert.False(exit.IsCompleted); window.Close(); Assert.True(IsWindow(handle));
            release.SetResult(); await first!;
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
