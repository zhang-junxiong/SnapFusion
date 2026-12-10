using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.App.Diagnostics;

/// <summary>
/// Runs only in a disposable --clipboard-poc process, before WPF/OLE initialization.
/// A window station, not a desktop alone, owns an independent clipboard.
/// https://learn.microsoft.com/windows/win32/winstation/window-stations
/// </summary>
public static partial class ClipboardProbe
{
    public static int Run(string reportPath, bool series = false)
    {
        var report = new ProbeReport();
        string stage = "startup-preconditions";
        try
        {
            Require(Environment.GetCommandLineArgs().Contains(series ? "--clipboard-warm" : "--clipboard-poc"), "dedicated-process-required");
            Require(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "sta-required");

            stage = "create-private-window-station";
            string originalStationName = GetObjectName(Native.GetProcessWindowStation());
            nint station = CreatePrivateStation();
            Require(station != 0, "station-not-created");
            Check(Native.SetProcessWindowStation(station));

            string isolatedStationName = GetObjectName(Native.GetProcessWindowStation());
            Require(!string.Equals(isolatedStationName, originalStationName, StringComparison.OrdinalIgnoreCase), "station-not-isolated");
            Require(!string.Equals(isolatedStationName, "WinSta0", StringComparison.OrdinalIgnoreCase), "interactive-station-forbidden");
            var flags = new Native.UserObjectFlags();
            Check(Native.GetUserObjectFlags(station, 1, ref flags, Marshal.SizeOf<Native.UserObjectFlags>(), out _));
            Require((flags.Flags & 1) == 0, "visible-station-forbidden");

            stage = "create-private-desktop";
            string desktopName = "SnapFusionClipboard_" + Guid.NewGuid().ToString("N");
            nint desktop = Native.CreateDesktop(desktopName, 0, 0, 0, 0x10000000, 0);
            if (desktop == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            OnPrivateDesktop(desktop, desktopName, () =>
            {
                report.Isolated = true;
                report.NonInteractive = true;
                report.DesktopIsolated = true;
                // WPF/OLE clipboard callbacks stay on this private station until process exit.
                stage = "clipboard-roundtrip";
                if (series) VerifySeries(isolatedStationName, desktopName, report);
                else VerifyRoundTrip(report);
            });
            report.Passed = true;
        }
        catch (Exception error)
        {
            // No image data, clipboard content, user names, or paths enter diagnostics.
            report.FailureStage = stage;
            report.FailureType = error.GetType().Name;
            report.NativeError = error is Win32Exception native ? native.NativeErrorCode : null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));
        return report.Passed ? 0 : 1;
    }

    private static void OnPrivateDesktop(nint desktop, string name, Action work)
    {
        // The apphost's main STA can already own a system window at startup (ERROR_BUSY).
        // Bind a fresh thread before creating WPF visuals or touching OLE.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                Check(Native.SetThreadDesktop(desktop));
                Require(GetObjectName(Native.GetThreadDesktop(Native.GetCurrentThreadId())) == name, "desktop-not-isolated");
                work(); done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        done.Task.GetAwaiter().GetResult();
    }

    private static nint CreatePrivateStation()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("user-sid-unavailable");
        // Explicit protected DACL; never use CreateWindowStation's permissive null DACL.
        Check(Native.ConvertSecurityDescriptor($"D:P(A;;GA;;;SY)(A;;GA;;;{sid})", 1, out nint descriptor, out _));
        try
        {
            var security = new Native.SecurityAttributes
            {
                Length = Marshal.SizeOf<Native.SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false
            };
            // CWF_CREATE_ONLY prevents opening any pre-existing station, including a
            // station used by another process. Named creation may require admin membership.
            nint station = Native.CreateWindowStation("SnapFusionClipboard_" + Guid.NewGuid().ToString("N"), 1, 0x37F, ref security);
            if (station == 0 && Marshal.GetLastPInvokeError() == 5)
                station = Native.CreateWindowStation(null, 1, 0x37F, ref security);
            if (station == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return station;
        }
        finally { Native.LocalFree(descriptor); }
    }

    private static void VerifyRoundTrip(ProbeReport report)
    {
        // This is the first access to any Clipboard API, after every isolation check.
        Require(report.Isolated && report.NonInteractive && report.DesktopIsolated, "isolation-required");
        byte[] expected =
        [
            0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255,
            17, 71, 131, 255, 233, 19, 53, 255, 31, 211, 149, 255
        ];
        var image = BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null, expected, 12);
        image.Freeze();

        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        Task copy = ImageTransfer.CopyAsync(image);
        if (!copy.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = copy.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        copy.GetAwaiter().GetResult();

        Require(Clipboard.ContainsData("PNG"), "png-format-missing");
        var pngData = Clipboard.GetData("PNG") as MemoryStream ?? throw new InvalidOperationException("png-stream-missing");
        using var encoded = new MemoryStream(pngData.ToArray(), writable: false);
        var png = new PngBitmapDecoder(encoded, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Require(png.Frames.Count == 1 && PixelsMatch(png.Frames[0], expected), "png-pixels-differ");
        report.PngRoundTrip = true;

        Require(Clipboard.ContainsImage(), "bitmap-format-missing");
        BitmapSource bitmap = Clipboard.GetImage() ?? throw new InvalidOperationException("bitmap-missing");
        Require(PixelsMatch(bitmap, expected), "bitmap-pixels-differ");
        report.BitmapRoundTrip = true;
        report.PixelWidth = 3;
        report.PixelHeight = 2;
        dispatcher.InvokeShutdown();
    }

    private static bool PixelsMatch(BitmapSource image, byte[] expected)
    {
        if (image.PixelWidth != 3 || image.PixelHeight != 2) return false;
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        byte[] actual = new byte[expected.Length];
        bgra.CopyPixels(actual, 12, 0);
        return actual.AsSpan().SequenceEqual(expected);
    }

    private static string GetObjectName(nint handle)
    {
        if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var name = new StringBuilder(512);
        Check(Native.GetUserObjectName(handle, 2, name, name.Capacity * sizeof(char), out _));
        return name.ToString();
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private sealed class ProbeReport
    {
        public bool Passed { get; set; }
        public bool Isolated { get; set; }
        public bool NonInteractive { get; set; }
        public bool DesktopIsolated { get; set; }
        public bool PngRoundTrip { get; set; }
        public bool BitmapRoundTrip { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        public string? FailureStage { get; set; }
        public string? FailureType { get; set; }
        public int? NativeError { get; set; }
        public List<ClipboardTimingResult>? Measurements { get; set; }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SecurityAttributes
        {
            internal int Length;
            internal nint SecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)] internal bool InheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct UserObjectFlags
        {
            internal int Inherit;
            internal int Reserved;
            internal uint Flags;
        }

        [DllImport("user32.dll", EntryPoint = "CreateWindowStationW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint CreateWindowStation(string? name, uint flags, uint access, ref SecurityAttributes attributes);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetProcessWindowStation(nint station);
        [DllImport("user32.dll")]
        internal static extern nint GetProcessWindowStation();
        [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetThreadDesktop(nint desktop);
        [DllImport("user32.dll")]
        internal static extern nint GetThreadDesktop(uint threadId);
        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetUserObjectName(nint handle, int index, StringBuilder information, int length, out uint needed);
        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetUserObjectFlags(nint handle, int index, ref UserObjectFlags information, int length, out uint needed);
        [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertSecurityDescriptor(string sddl, uint revision, out nint descriptor, out uint size);
        [DllImport("kernel32.dll")]
        internal static extern nint LocalFree(nint memory);
    }
}
