using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Services;

internal sealed record ScrollStepResult(bool Success, ScrollCaptureErrorCode? ErrorCode = null, string? Message = null);

/// <summary>Only captures selected pixels and sends a bounded wheel message to the selected HWND.</summary>
internal sealed class ScrollCaptureDriver
{
    private readonly GdiCaptureProvider capture = new(16_777_216 * 4);

    public void Validate(ScrollTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var dpi = new ScrollNative.DpiScope(); ScrollNative.Validate(target);
    }

    public async Task<CaptureFrame> CaptureAsync(ScrollTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();
        CaptureFrame? frame = null;
        try
        {
            await Task.Run(() => Validate(target), cancellationToken).ConfigureAwait(false);
            frame = await capture.CaptureAsync(new CaptureRequest(target.Bounds), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() => Validate(target), cancellationToken).ConfigureAwait(false);
            return frame;
        }
        catch (Exception error)
        {
            if (frame is not null) CryptographicOperations.ZeroMemory(frame.Bgra32);
            if (error is OperationCanceledException or ScrollCaptureException or OutOfMemoryException) throw;
            throw new ScrollCaptureException(ScrollCaptureErrorCode.CaptureFailed);
        }
    }

    // Success means the target processed the message, not proof of visible movement.
    // The stitcher must detect unchanged frames and distinguish them from usable overlap.
    public async Task<ScrollStepResult> AutoStepAsync(ScrollTarget target, int wheelDelta = -360,
        CancellationToken cancellationToken = default, bool horizontal = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (wheelDelta is < -1200 or > 1200 || wheelDelta == 0 || wheelDelta % 120 != 0)
            throw new ArgumentOutOfRangeException(nameof(wheelDelta));
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var dpi = new ScrollNative.DpiScope();
                ScrollNative.Validate(target);
                nint position = EncodeWheelPoint(target.Anchor);
                if (IntegrityLevel(target.ProcessId) > IntegrityLevel((uint)Environment.ProcessId))
                    throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.SetLastPInvokeError(0);
                nuint wheel = (nuint)((uint)(ushort)(short)wheelDelta << 16);
                nint sent = SendMessageTimeoutW(target.InputHwnd, horizontal ? 0x020Eu : 0x020Au, wheel, position, 0x0001 | 0x0002 | 0x0020, 150, out _);
                int error = Marshal.GetLastPInvokeError();
                cancellationToken.ThrowIfCancellationRequested();
                if (sent == 0) throw new ScrollCaptureException(error switch
                {
                    5 => ScrollCaptureErrorCode.AutomaticAccessDenied,
                    1460 => ScrollCaptureErrorCode.AutomaticTimedOut,
                    _ => ScrollCaptureErrorCode.AutomaticUnavailable
                });
                ScrollNative.Validate(target);
                return new ScrollStepResult(true);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ScrollCaptureException error) { return new(false, error.Code, error.Message); }
    }

    internal static nint EncodeWheelPoint(PixelPoint point)
    {
        if (point.X is < short.MinValue or > short.MaxValue || point.Y is < short.MinValue or > short.MaxValue)
            throw new ScrollCaptureException(ScrollCaptureErrorCode.WheelCoordinateLimit);
        return unchecked((nint)((uint)(ushort)(short)point.X | ((uint)(ushort)(short)point.Y << 16)));
    }

    private static uint IntegrityLevel(uint processId)
    {
        // Query only documented token metadata. No process memory, titles, paths or privileges are read/changed.
        using SafeProcessHandle process = OpenProcess(0x1000, false, processId);
        if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out var token))
            throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
        using (token)
        {
            _ = GetTokenInformation(token, 25, 0, 0, out uint length);
            if (length is < 16 or > 4096) throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
            nint buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetTokenInformation(token, 25, buffer, length, out _))
                    throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
                nint sid = Marshal.ReadIntPtr(buffer);
                if (sid == 0 || !IsValidSid(sid)) throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
                byte count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                if (count == 0) throw new ScrollCaptureException(ScrollCaptureErrorCode.AutomaticAccessDenied);
                return unchecked((uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1))));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, nint information, uint length, out uint returnedLength);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsValidSid(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint subAuthority);
}
