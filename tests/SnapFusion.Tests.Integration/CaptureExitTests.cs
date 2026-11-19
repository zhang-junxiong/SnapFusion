using System.IO;
using System.Reflection;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData("area", false)]
    [InlineData("screen", false)]
    [InlineData("color", false)]
    [InlineData("scroll", false)]
    [InlineData("record", false)]
    [InlineData("area", true)]
    [InlineData("screen", true)]
    [InlineData("color", true)]
    [InlineData("scroll", true)]
    [InlineData("record", true)]
    public Task ExitCancelsPendingCaptureAndRejectsLateFrames(string mode, bool failExit) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var provider = new DelayedExitCapture();
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        var sessions = ExitField<PinSessionService>(window, "pinSessions");
        var gate = ExitField<SemaphoreSlim>(sessions, "storage");
        bool held = false; FileStream? locked = null; Task? capture = null; Task? exit = null;
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            window.SetImage(Fixture()); var original = window.Editor;
            window.Pins.Create(Fixture()).Topmost = false;
            typeof(WorkbenchWindow).GetMethod("OpenPinManagement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            var management = ExitField<PinManagementView>(window, "pinManagementPage");
            await sessions.CheckpointAsync(window.Pins, true);
            if (failExit) locked = new(Path.Combine(directory, "pins", "session.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            capture = StartExitCapture(window, mode); await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(management.IsVisible);
            await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            exit = window.CloseSessionAsync(); Assert.False(exit.IsCompleted);
            await capture.WaitAsync(TimeSpan.FromSeconds(5)); // A stuck provider must not hold the UI operation open.
            if (failExit) { gate.Release(); held = false; await exit; }
            provider.Release.TrySetResult(ExitCaptureFrame());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.WhenAny(capture, Task.Delay(250));
            Assert.Null(ExitField<CaptureOverlayWindow?>(window, "overlay"));
            Assert.True(capture.IsCompleted, "Canceled capture must not wait for a new selection.");
            await capture; Assert.Same(original, window.Editor);
            Assert.True(provider.Token.IsCancellationRequested);
            if (failExit)
            {
                Assert.True(management.IsVisible); Assert.True(management.IsEnabled);
                await window.CaptureAsync(false); Assert.NotSame(original, window.Editor);
            }
        }
        finally
        {
            provider.Release.TrySetResult(ExitCaptureFrame());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ExitField<CaptureOverlayWindow?>(window, "overlay")?.Close();
            if (held) gate.Release();
            if (capture is not null) { try { await capture; } catch (OperationCanceledException) { } }
            if (exit is not null) await exit;
            locked?.Dispose(); await window.CloseSessionAsync();
        }
    });

    [Theory]
    [InlineData("area")]
    [InlineData("scroll")]
    [InlineData("record")]
    public Task ExitClosesAnExistingCaptureOverlayBeforeSnapshotCompletes(string mode) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var provider = new DelayedExitCapture();
        provider.Release.SetResult(ExitCaptureFrame());
        var window = new WorkbenchWindow(false, directory, provider) { ShowActivated = false };
        var sessions = ExitField<PinSessionService>(window, "pinSessions");
        var gate = ExitField<SemaphoreSlim>(sessions, "storage");
        bool held = false; Task? capture = null; Task? exit = null;
        try
        {
            await ShowReadyAsync(window); await window.ApplySettingsAsync(window.CurrentSettings with { RestorePins = true });
            window.SetImage(Fixture()); var original = window.Editor;
            capture = StartExitCapture(window, mode);
            await WaitForExitUiAsync(() => ExitField<CaptureOverlayWindow?>(window, "overlay")?.IsVisible == true);
            var overlay = ExitField<CaptureOverlayWindow>(window, "overlay");
            nint handle = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
            await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            exit = window.CloseSessionAsync(); Assert.False(exit.IsCompleted);
            Assert.False(overlay.IsVisible); Assert.False(IsWindow(handle));
            await capture.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Same(original, window.Editor);
            Assert.Null(ExitField<CaptureOverlayWindow?>(window, "overlay"));
        }
        finally
        {
            ExitField<CaptureOverlayWindow?>(window, "overlay")?.Close();
            if (held) gate.Release(); if (capture is not null) await capture;
            if (exit is not null) await exit; await window.CloseSessionAsync();
        }
    });

    private static Task StartExitCapture(WorkbenchWindow window, string mode) => mode switch
    {
        "scroll" => (Task)typeof(WorkbenchWindow).GetMethod("StartScrollCaptureAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!,
        "record" => (Task)typeof(WorkbenchWindow).GetMethod("StartRecordingAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false])!,
        _ => window.CaptureAsync(mode != "screen", pickColor: mode == "color")
    };

    private static CaptureFrame ExitCaptureFrame() => new(new(0, 0), 48, 32, 192,
        Enumerable.Repeat((byte)255, 48 * 32 * 4).ToArray());

    private sealed class DelayedExitCapture : ICaptureProvider
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CaptureFrame> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; private set; }
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            if (Entered.Task.IsCompleted) return Task.FromResult(ExitCaptureFrame());
            Token = cancellationToken; Entered.SetResult(); return Release.Task; // Deliberately ignores cancellation.
        }
    }
}
