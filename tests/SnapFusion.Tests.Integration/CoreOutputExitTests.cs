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
    [InlineData("pin-save")]
    [InlineData("pin-copy")]
    [InlineData("editor-save")]
    [InlineData("editor-copy")]
    public Task ExitCancelsAndWaitsForCoreOutputCleanupBeforeReleasingMainWindow(string kind) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? output = null, exit = null; CancellationToken observed = default; int copies = 0;
        string path = Path.Combine(directory, "existing.png"); byte[] before = ImageTransfer.EncodePng(Fixture());
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture()); window.Pins.Create(Fixture()).Topmost = false;
            File.WriteAllBytes(path, before); nint handle = new WindowInteropHelper(window).Handle;
            async Task Transfer(System.Windows.Media.Imaging.BitmapSource bitmap, CancellationToken token)
            {
                observed = token; entered.SetResult(); await release.Task;
                if (kind.EndsWith("save", StringComparison.Ordinal)) await ImageTransfer.SaveAsync(bitmap, path, token);
                else { token.ThrowIfCancellationRequested(); copies++; }
            }
            output = kind switch
            {
                "pin-save" => window.SavePinnedImageAsync(window.Pins.Windows[0].GetImage(), () => path, (bitmap, _, token) => Transfer(bitmap, token)),
                "pin-copy" => window.CopyPinnedImageAsync(window.Pins.Windows[0].GetImage(), Transfer),
                "editor-save" => window.SaveCurrentAsync(async (bitmap, token) => { await Transfer(bitmap, token); return true; }),
                _ => window.CopyCurrentAsync(Transfer)
            };
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [null]);
            var recording = ExitField<RecordingWindow>(window, "recordingWindow");
            exit = window.CloseSessionAsync(); await WaitForExitUiAsync(() => !recording.IsVisible);
            Assert.True(recording.CleanupTask.IsCompletedSuccessfully); Assert.True(observed.IsCancellationRequested);
            Assert.False(exit.IsCompleted); Assert.False(output.IsCompleted); window.Close(); Assert.True(IsWindow(handle));
            int late = 0;
            await window.SavePinnedImageAsync(Fixture(), () => { late++; return path; });
            await window.CopyPinnedImageAsync(Fixture(), (_, _) => { late++; return Task.CompletedTask; });
            await window.CopyCurrentAsync((_, _) => { late++; return Task.CompletedTask; }); Assert.Equal(0, late);
            bool dispatched = false; await window.Dispatcher.InvokeAsync(() => dispatched = true); Assert.True(dispatched);
            release.SetResult(); await output; await exit;
            Assert.False(IsWindow(handle)); Assert.Equal(0, copies); Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally { release.TrySetResult(); if (output is not null) await output; if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PinSavePickerCancelOrReentrantExitNeverWrites(bool close) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false }; Task? exit = null; int writes = 0;
        try
        {
            await ShowReadyAsync(window); window.Pins.Create(Fixture()).Topmost = false;
            await window.SavePinnedImageAsync(window.Pins.Windows[0].GetImage(), () =>
            { if (close) exit = window.CloseSessionAsync(); return close ? Path.Combine(directory, "unused.png") : null; },
                (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(0, writes);
            if (exit is not null) { await exit; Assert.False(window.IsVisible); }
            else { Assert.Single(window.Pins.Windows); Assert.Contains("已取消保存", ExitField<TextBlock>(window, "status").Text); }
        }
        finally { if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    public Task LockedPinSaveKeepsPinAndEditorAndCanRetryWithoutRecordingHistory(string extension) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        string path = Path.Combine(directory, "private-target" + extension);
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture()); var editor = window.Editor;
            var pin = window.Pins.Create(Fixture()); pin.Topmost = false; var bitmap = pin.GetImage();
            ImageTransfer.Save(bitmap, path); byte[] before = File.ReadAllBytes(path);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await window.SavePinnedImageAsync(bitmap, () => path);
                Assert.Equal(before, File.ReadAllBytes(path)); Assert.Single(window.Pins.Windows); Assert.Same(editor, window.Editor);
                string status = ExitField<TextBlock>(window, "status").Text;
                Assert.Contains("文件是否被占用", status); Assert.Contains("贴图仍保留", status); Assert.DoesNotContain(path, status);
                Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            }
            await window.SavePinnedImageAsync(bitmap, () => path); Assert.Equal(48, ImageTransfer.LoadFile(path).PixelWidth);
            await window.History.DrainAsync(); Assert.Empty(await window.History.ReadAsync(repository => repository.List()));
            Assert.Single(window.Pins.Windows); Assert.Same(editor, window.Editor);
        }
        finally { await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task FailedExitCancelsPinOutputAndAllowsFreshSaveAfterStorageRecovery() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? output = null; FileStream? locked = null; CancellationToken observed = default;
        string path = Path.Combine(directory, "retry.png");
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            var pin = window.Pins.Create(Fixture()); pin.Topmost = false;
            var sessions = ExitField<PinSessionService>(window, "pinSessions"); await sessions.CheckpointAsync(window.Pins, true);
            locked = new FileStream(Path.Combine(directory, "pins", "session.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            output = window.SavePinnedImageAsync(pin.GetImage(), () => path, async (image, file, token) =>
            { observed = token; await release.Task; await ImageTransfer.SaveAsync(image, file, token); });
            await window.CloseSessionAsync(); Assert.True(window.IsVisible); Assert.True(observed.IsCancellationRequested); Assert.False(output.IsCompleted);
            release.SetResult(); await output; Assert.False(File.Exists(path)); Assert.Single(window.Pins.Windows);
            locked.Dispose(); locked = null;
            await window.SavePinnedImageAsync(pin.GetImage(), () => path); Assert.Equal(48, ImageTransfer.LoadFile(path).PixelWidth);
        }
        finally { release.TrySetResult(); if (output is not null) await output; locked?.Dispose(); await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task ExitWaitsForEveryConcurrentPinAndEditorOutput() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var releases = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var entered = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        Task[] outputs = []; Task? exit = null;
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture()); nint handle = new WindowInteropHelper(window).Handle;
            async Task Copy(int index, CancellationToken token) { entered[index].SetResult(); await releases[index].Task; token.ThrowIfCancellationRequested(); }
            outputs = [window.CopyPinnedImageAsync(Fixture(), (_, token) => Copy(0, token)),
                window.CopyPinnedImageAsync(Fixture(), (_, token) => Copy(1, token)), window.CopyCurrentAsync((_, token) => Copy(2, token))];
            await Task.WhenAll(entered.Select(item => item.Task)).WaitAsync(TimeSpan.FromSeconds(5)); exit = window.CloseSessionAsync();
            for (int i = 0; i < 3; i++)
            {
                Assert.False(exit.IsCompleted); Assert.True(IsWindow(handle)); releases[i].SetResult(); await outputs[i];
            }
            await exit; Assert.False(IsWindow(handle));
        }
        finally { foreach (var release in releases) release.TrySetResult(); await Task.WhenAll(outputs); if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });
}
