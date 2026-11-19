using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace SnapFusion.App.Services;

internal sealed class CapturePreparationException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed partial class CaptureWindowTransitions
{
    private static readonly DesktopCompositionSynchronizer Desktop = new(DwmFlush);
    internal const int DesktopReadyTimeoutMilliseconds = 100;

    internal Task WaitForHiddenDesktopAsync(CancellationToken cancellationToken) =>
        WaitForHiddenDesktopAsync(cancellationToken, Desktop);

    internal async Task WaitForHiddenDesktopAsync(CancellationToken cancellationToken, DesktopCompositionSynchronizer synchronizer)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        nint[] hiddenWindows = handles.Select(entry => entry.Handle).ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(DesktopReadyTimeoutMilliseconds);
        try
        {
            // Hide has set the native visibility. Let WPF submit any remaining render work,
            // then require a compositor present; elapsed time alone is not a ready signal.
            await dispatcher.InvokeAsync(() => VerifyHidden(hiddenWindows), DispatcherPriority.Render, deadline.Token).Task;
            await synchronizer.FlushAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            VerifyHidden(hiddenWindows);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CapturePreparationException("桌面画面尚未准备好，本次截图已取消。请稍后重试。", error);
        }
    }

    private static void VerifyHidden(IEnumerable<nint> windows)
    {
        foreach (nint window in windows)
            if (IsWindow(window) && IsWindowVisible(window))
                throw new CapturePreparationException("截图工具窗口尚未完全隐藏，本次截图已取消。请重试。");
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}

/// <summary>One native present wait at a time, even when a caller cancels or times out.</summary>
internal sealed class DesktopCompositionSynchronizer(Func<int> flush)
{
    private readonly object sync = new();
    private Task<int>? inFlight;

    internal async Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<int> pending;
        lock (sync)
        {
            if (inFlight is { IsCompleted: false })
                throw new CapturePreparationException("桌面同步仍在进行，本次截图已取消。请稍后重试。");
            // This delegate has no reference to a capture scope, HWND, or WPF window.
            pending = inFlight = Task.Run(flush);
            _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        int result;
        try { result = await pending.WaitAsync(cancellationToken); }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        { throw new CapturePreparationException("无法同步桌面画面，本次截图已取消。请检查显示器或桌面会话后重试。", error); }
        if (result < 0)
            throw new CapturePreparationException("无法同步桌面画面，本次截图已取消。请检查显示器或桌面会话后重试。",
                new COMException("DWM_PRESENT_FAILED", result));
    }
}
