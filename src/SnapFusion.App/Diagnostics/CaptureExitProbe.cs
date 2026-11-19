using System.IO;
using System.Reflection;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static partial class StartupPinRecoveryProbe
{
    private static async Task CheckCaptureExitAsync(string directory, Dictionary<string, bool> checks)
    {
        foreach (string mode in new[] { "area", "scroll", "record" })
        foreach (bool shown in new[] { false, true })
        {
            string scenario = $"capture-{mode}-{(shown ? "shown" : "pending")}";
            string data = Path.Combine(directory, scenario);
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, RestorePins = true, HistoryEnabled = false });
            var provider = new ExitProbeCaptureProvider();
            if (shown) provider.Release.SetResult(ExitProbeCaptureProvider.Frame());
            var window = new WorkbenchWindow(false, data, provider) { ShowActivated = false };
            var sessions = (PinSessionService)CaptureExitField(window, "pinSessions")!;
            var gate = (SemaphoreSlim)CaptureExitField(sessions, "storage")!;
            bool held = false; Task? capture = null, exit = null;
            try
            {
                window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
                window.SetImage(SecondaryWindowProbe.Pattern()); var original = window.Editor;
                capture = mode == "area" ? window.CaptureAsync(true) : (Task)typeof(WorkbenchWindow)
                    .GetMethod(mode == "scroll" ? "StartScrollCaptureAsync" : "StartRecordingAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, mode == "scroll" ? null : [false])!;
                await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (shown)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (CaptureExitField(window, "overlay") is not CaptureOverlayWindow { IsVisible: true })
                    {
                        if (DateTime.UtcNow >= deadline) throw new TimeoutException();
                        await Task.Delay(10);
                    }
                }
                await gate.WaitAsync(); held = true;
                exit = window.CloseSessionAsync();
                await capture.WaitAsync(TimeSpan.FromSeconds(5));
                checks[scenario + "-canceled-before-checkpoint"] = !exit.IsCompleted && provider.Token.IsCancellationRequested;
                provider.Release.TrySetResult(ExitProbeCaptureProvider.Frame());
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                checks[scenario + "-no-overlay"] = CaptureExitField(window, "overlay") is null;
                checks[scenario + "-original-preserved"] = ReferenceEquals(original, window.Editor);
                gate.Release(); held = false; await exit;
            }
            finally
            {
                provider.Release.TrySetResult(ExitProbeCaptureProvider.Frame());
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                (CaptureExitField(window, "overlay") as CaptureOverlayWindow)?.Close();
                if (held) gate.Release(); if (capture is not null) await capture;
                if (exit is not null) await exit; await window.CloseSessionAsync();
            }
        }
    }

    private static object? CaptureExitField(object target, string name) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private sealed class ExitProbeCaptureProvider : ICaptureProvider
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CaptureFrame> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; private set; }
        internal static CaptureFrame Frame() => new(new(0, 0), 48, 32, 192, Enumerable.Repeat((byte)255, 48 * 32 * 4).ToArray());
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        { Token = cancellationToken; Entered.TrySetResult(); return Release.Task; }
    }
}
