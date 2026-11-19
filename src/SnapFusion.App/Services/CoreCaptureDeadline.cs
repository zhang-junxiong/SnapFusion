using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SnapFusion.App.Services;

/// <summary>A private one-shot deadline; never changes the system timer resolution.</summary>
internal sealed class CoreCaptureDeadline : IDisposable
{
    private readonly object sync = new();
    private readonly CancellationTokenSource cancellation = new();
    private TimerWaitHandle? timer;
    private RegisteredWaitHandle? registration;
    private Timer? managedTimer;
    private bool disposed;
    private int callbackDepth;
    internal string Mode { get; private set; } = "managed";
    internal int? NativeError { get; private set; }
    internal long StartedQpc { get; } = Stopwatch.GetTimestamp();
    internal long DueQpc { get; }
    internal long ArmedQpc { get; private set; }
    internal long SignalQpc { get; private set; }
    // These describe owner references, not completion of every queued callback.
    // RegisteredWaitHandle keeps its own SafeHandle reference until removal.
    internal bool NativeHandleOwnerDisposed { get; private set; } = true;
    internal bool RegistrationOwnerReleased { get; private set; } = true;
    internal bool? UnregisterSucceeded { get; private set; }
    internal bool IsDisposed { get { lock (sync) return disposed; } }
    internal CancellationToken Token => cancellation.Token;
    internal object Diagnostics => new
    {
        Mode, NativeError, StartedQpc, DueQpc, ArmedQpc, SignalQpc,
        NativeHandleOwnerDisposed, RegistrationOwnerReleased, UnregisterSucceeded, IsDisposed
    };

    internal CoreCaptureDeadline(TimeSpan timeout, bool enableHighResolution = true)
    {
        DueQpc = StartedQpc + (long)Math.Ceiling(timeout.TotalSeconds * Stopwatch.Frequency);
        // Ordinary pause commands keep their existing managed timer. Only the 80 ms
        // core-capture deadline needs a timer unaffected by the coarse clock tick.
        if (timeout != TimeSpan.FromMilliseconds(80))
        {
            cancellation.CancelAfter(timeout);
            ArmedQpc = Stopwatch.GetTimestamp();
            return;
        }
        if (!enableHighResolution) { ArmManagedRemainder(); return; }
        try
        {
            SafeWaitHandle handle = CreateWaitableTimerExW(0, null, 0x2, 0x00100002); // HIGH_RESOLUTION; SYNCHRONIZE | TIMER_MODIFY_STATE.
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error);
            }
            timer = new TimerWaitHandle(handle); NativeHandleOwnerDisposed = false;
            registration = ThreadPool.RegisterWaitForSingleObject(timer, static (state, _) =>
                ((CoreCaptureDeadline)state!).OnTimer(), this, Timeout.Infinite, executeOnlyOnce: false);
            RegistrationOwnerReleased = false;
            Mode = "high-resolution";
            ArmNative();
            ArmedQpc = Stopwatch.GetTimestamp();
        }
        catch (Exception error) when (error is Win32Exception or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            NativeError = error is Win32Exception native ? native.NativeErrorCode : error.HResult;
            ReleaseNative();
            ArmManagedRemainder();
        }
    }

    private void ArmNative()
    {
        long remaining = Math.Max(0, DueQpc - Stopwatch.GetTimestamp());
        long due = -Math.Max(1, (long)Math.Ceiling(remaining * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
        if (!SetWaitableTimerEx(timer!.SafeWaitHandle, ref due, 0, 0, 0, 0, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private void ArmManagedRemainder()
    {
        Mode = "managed-fallback";
        // A managed timer can wake before the QPC deadline despite millisecond rounding.
        // Route it through the same deadline check as the native timer before cancellation.
        double milliseconds = Math.Max(0, (DueQpc - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency);
        managedTimer ??= new Timer(static state => ((CoreCaptureDeadline)state!).OnTimer(), this, Timeout.Infinite, Timeout.Infinite);
        managedTimer.Change(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(milliseconds))), Timeout.InfiniteTimeSpan);
        ArmedQpc = Stopwatch.GetTimestamp();
    }

    private void OnTimer()
    {
        lock (sync)
        {
            if (disposed) return;
            if (Stopwatch.GetTimestamp() < DueQpc)
            {
                // Hardware signaling is not permission to interrupt before 80 ms.
                try { if (Mode == "managed-fallback") ArmManagedRemainder(); else ArmNative(); }
                catch (Win32Exception error)
                {
                    NativeError = error.NativeErrorCode;
                    ReleaseNative(); ArmManagedRemainder();
                }
                return;
            }
            SignalQpc = Stopwatch.GetTimestamp();
            callbackDepth++;
            try { cancellation.Cancel(); }
            finally
            {
                callbackDepth--;
                // A synchronous continuation may dispose this scope inside Cancel.
                if (disposed && callbackDepth == 0) cancellation.Dispose();
            }
        }
    }

    private void ReleaseNative()
    {
        if (registration is not null)
        {
            UnregisterSucceeded = registration.Unregister(null);
            registration = null; RegistrationOwnerReleased = true;
        }
        if (timer is not null)
        {
            _ = CancelWaitableTimer(timer.SafeWaitHandle);
            timer.Dispose(); timer = null; NativeHandleOwnerDisposed = true;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            ReleaseNative();
            managedTimer?.Dispose(); managedTimer = null;
            if (callbackDepth == 0) cancellation.Dispose();
        }
    }

    private sealed class TimerWaitHandle : WaitHandle
    {
        internal TimerWaitHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimerEx(SafeWaitHandle timer, ref long dueTime, int period, nint callback,
        nint argument, nint wakeContext, uint tolerableDelay);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
}
