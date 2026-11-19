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
    public Task ExitWaitsForCurrentAndPreviouslyClosedQrExports(bool reopen) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? first = null, second = null, exit = null;
        try
        {
            await ShowReadyAsync(window);
            nint handle = new WindowInteropHelper(window).Handle;
            async Task<AdvancedToolsWindow> Open()
            {
                await (Task)typeof(WorkbenchWindow).GetMethod("OpenAdvancedToolsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                var tools = ExitField<AdvancedToolsWindow>(window, "advancedWindow");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Descendants<TabControl>(tools).Single().SelectedIndex = 2;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Descendants<TextBox>(tools).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "用于生成二维码的文本").Text = "owned exit cleanup fixture";
                Descendants<Button>(tools).Single(button => Equals(button.Content, "生成二维码")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                await tools.PendingOperation;
                Assert.NotNull(Descendants<Image>(tools).Single(image => System.Windows.Automation.AutomationProperties.GetName(image) == "生成的二维码预览").Source);
                return tools;
            }
            async Task Begin(AdvancedToolsWindow tools, TaskCompletionSource gate, Action<Task> remember, string name)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                remember(tools.SaveGeneratedToAsync(() => Path.Combine(directory, name), async (image, path, token) =>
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
