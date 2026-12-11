using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.App.Diagnostics;

public static partial class ClipboardProbe
{
    private sealed record ClipboardTimingResult(int Width, int Height, double FirstCopyMs, double[] WarmSamplesMs,
        double P50Ms, double P95Ms, string Scope);

    private static void VerifySeries(string station, string desktop, ProbeReport report)
    {
        Require(report.Isolated && report.NonInteractive && report.DesktopIsolated, "private-station-required");
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ClipboardProbe).Assembly.Location);
        start.ArgumentList.Add("--clipboard-timing-reader");
        start.ArgumentList.Add(station);
        start.ArgumentList.Add(desktop);
        using var reader = Process.Start(start) ?? throw new IOException("reader-start-failed");
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            var measure = MeasureCopiesAsync(reader, report);
            if (!measure.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = measure.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            measure.GetAwaiter().GetResult();
        }
        finally
        {
            reader.StandardInput.Close();
            if (!reader.WaitForExit(2500)) reader.Kill();
            dispatcher.InvokeShutdown();
        }
    }

    private static async Task MeasureCopiesAsync(Process reader, ProbeReport report)
    {
        report.Measurements = [];
        reader.StandardInput.AutoFlush = true;
        foreach (var (width, height) in new[] { (480, 270), (3840, 2160) })
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    pixels[i] = (byte)(x * 5 + y);
                    pixels[i + 1] = (byte)(y * 7 + x / 3);
                    pixels[i + 2] = (byte)((x / 31 ^ y / 23) * 29);
                    pixels[i + 3] = 255;
                }
            var samples = new List<double>();
            for (int trial = 0; trial < 31; trial++)
            {
                // A reader must see both the new clipboard generation and this trial's pixel.
                pixels[0] = (byte)trial;
                var fixture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
                fixture.Freeze();
                await reader.StandardInput.WriteLineAsync(FormattableString.Invariant($"{width} {height} {trial}"));
                if (await reader.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) != "READY")
                    throw new IOException("reader-not-ready");
                long start = Stopwatch.GetTimestamp();
                await ImageTransfer.CopyAsync(fixture).WaitAsync(TimeSpan.FromSeconds(30));
                string? value = await reader.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long end) || end < start)
                    throw new IOException("reader-did-not-verify-pixels");
                samples.Add(Stopwatch.GetElapsedTime(start, end).TotalMilliseconds);
            }
            var warm = samples.Skip(1).ToArray();
            report.Measurements.Add(new(width, height, samples[0], warm, DesktopTimingProbe.Percentile(warm, .50),
                DesktopTimingProbe.Percentile(warm, .95), "Production copy of a synthetic opaque bitmap to first verified pixel read by another process on the same isolated clipboard. Includes encoding, publication, polling and image retrieval; excludes screenshot capture and annotation composition."));
        }
    }

    [DllImport("user32.dll", EntryPoint = "OpenWindowStationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenStation(string name, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [DllImport("user32.dll", EntryPoint = "OpenDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenDesktop(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    // Only the opt-in producer knows its freshly-created private desktop name. Recheck isolation
    // on this process before touching Clipboard. WinSta0 and visible stations are never accepted.
    public static int RunReader(string stationName, string desktopName)
    {
        const string prefix = "SnapFusionClipboard_";
        try
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected ||
                !desktopName.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(desktopName.AsSpan(prefix.Length), "N", out _) ||
                stationName.Equals("WinSta0", StringComparison.OrdinalIgnoreCase)) return 2;
            nint station = OpenStation(stationName, false, 0x37F);
            if (station == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            Check(Native.SetProcessWindowStation(station));
            Require(GetObjectName(Native.GetProcessWindowStation()) == stationName, "unexpected-station");
            var flags = new Native.UserObjectFlags();
            Check(Native.GetUserObjectFlags(station, 1, ref flags, Marshal.SizeOf<Native.UserObjectFlags>(), out _));
            Require((flags.Flags & 1) == 0, "visible-station-forbidden");
            nint desktop = OpenDesktop(desktopName, 0, false, 0x10000000);
            if (desktop == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            int status = 1;
            OnPrivateDesktop(desktop, desktopName, () => status = ReadTrials());
            return status;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return 1; }
    }

    private static int ReadTrials()
    {
            string? command;
            while ((command = Console.ReadLine()) is not null)
            {
                string[] parts = command.Split(' ');
                if (parts.Length != 3 || !int.TryParse(parts[0], out int width) || !int.TryParse(parts[1], out int height) ||
                    (width, height) is not ((480, 270) or (3840, 2160)) || !byte.TryParse(parts[2], out byte expected)) return 2;
                uint previous = GetClipboardSequenceNumber();
                Console.WriteLine("READY"); Console.Out.Flush();
                long start = Stopwatch.GetTimestamp();
                bool verified = false;
                while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(30))
                {
                    if (GetClipboardSequenceNumber() != previous)
                    {
                        try
                        {
                            var image = Clipboard.GetImage();
                            if (image is not null && image.PixelWidth == width && image.PixelHeight == height)
                            {
                                var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                                var pixel = new byte[4];
                                bgra.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                                if (pixel[0] == expected)
                                {
                                    Console.WriteLine(Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture));
                                    Console.Out.Flush(); verified = true; break;
                                }
                            }
                        }
                        catch (ExternalException) { /* Publication can hold the clipboard briefly. */ }
                    }
                    Thread.Sleep(2);
                }
                if (!verified) return 1;
            }
            return 0;
    }
}
