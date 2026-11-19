using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.ClipboardAcceptance;

/// <summary>Actual captured frame -> production Workbench copy -> separate native clipboard reader.</summary>
internal static partial class ClipboardLatencyProbe
{
    private const int Width = 2560, Height = 1440, SampleCount = 36;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal static async Task<int> RunAsync(string directory)
    {
        nint priorDpi = SetThreadDpiAwarenessContext(-4);
        if (priorDpi == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var samples = new List<Sample>();
        var testedAssemblies = new List<AssemblyEvidence>();
        NativeClipboard? original = null;
        HwndSource? leaseWindow = null;
        WorkbenchWindow? workbench = null;
        Window? fixture = null;
        SnapFusion.App.App? application = null;
        Process? readerProcess = null;
        nint workbenchHandle = 0, fixtureHandle = 0;
        uint? ownedSequence = null;
        bool restored = false, interrupted = false, readerReleased = false, windowsReleased = false;
        string? failure = null;
        string stage = "preflight";
        PixelRect? sourceBounds = null;
        double dpiX = 0, dpiY = 0;
        string nonce = Guid.NewGuid().ToString("N"), pipeName = "SnapFusion.ClipboardLatency." + nonce;
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            testedAssemblies = AssemblyManifest();
            // Load the production resource dictionaries without calling App.Run/OnStartup,
            // which would acquire the normal singleton and user's default profile.
            if (Application.Current is not null) throw new InvalidOperationException("DEDICATED_LATENCY_PROCESS_REQUIRED");
            application = new SnapFusion.App.App(); application.InitializeComponent(); UiTheme.Initialize();
            leaseWindow = new HwndSource(new HwndSourceParameters("SnapFusion Clipboard Latency Lease " + nonce)
            { Width = 1, Height = 1, WindowStyle = 0, ParentWindow = -3 });
            original = NativeClipboard.Snapshot(leaseWindow.Handle);
            var display = new DisplayGeometryService().GetDisplays().FirstOrDefault(item => item.WorkingArea.Width >= Width && item.WorkingArea.Height >= Height)
                ?? throw new InvalidOperationException("NO_2560X1440_PHYSICAL_WORK_AREA");
            var desired = new PixelRect(display.WorkingArea.X, display.WorkingArea.Y, Width, Height);
            byte[] expected = Pattern();
            var source = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, expected, Width * 4); source.Freeze();
            // Raw BGRA avoids prewarming the production PNG encoder before the cold sample.
            string fixturePath = Path.Combine(directory, "owned-fixture.bgra");
            File.WriteAllBytes(fixturePath, expected);
            string data = Path.Combine(directory, "isolated-data");
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
            {
                CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false,
                PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, RestorePins = false, StartupEnabled = false,
                HistoryEnabled = true, SensitiveMode = false
            });
            workbench = new WorkbenchWindow(false, data) { ShowActivated = false };
            workbench.Show();
            workbenchHandle = new WindowInteropHelper(workbench).Handle;
            await TaskProperty(workbench, "PersistenceReady");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Button copy = Descendants(workbench).OfType<Button>().Single(button => Equals(button.Content, "复制  Ctrl+C"));
            workbench.Hide();
            var image = new Image { Source = source, Stretch = Stretch.Fill, SnapsToDevicePixels = true, UseLayoutRounding = true };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            fixture = new Window
            {
                Title = "SnapFusion Clipboard Latency Source " + nonce, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false, ShowInTaskbar = true, Topmost = true, Width = 320, Height = 200,
                Content = image, Background = Brushes.Black, UseLayoutRounding = true
            };
            fixture.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(fixture)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            fixture.Show();
            fixtureHandle = new WindowInteropHelper(fixture).Handle;
            sourceBounds = PlaceFixture(fixture, desired);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(200);
            Marshal.ThrowExceptionForHR(DwmFlush());
            var dpi = VisualTreeHelper.GetDpi(fixture); dpiX = dpi.PixelsPerInchX; dpiY = dpi.PixelsPerInchY;
            VerifyFixture(fixture, desired);
            stage = "reader-start";
            readerProcess = StartReader(pipeName, fixturePath, nonce);
            await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint connectedProcess) || connectedProcess != readerProcess.Id)
                throw new InvalidOperationException("PIPE_CLIENT_PROCESS_NOT_OWNED");
            using var input = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
            using var output = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            string? readyLine = await input.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var ready = JsonSerializer.Deserialize<Ready>(readyLine ?? "") ?? throw new InvalidOperationException("READER_READY_MISSING");
            if (ready.Token != nonce || ready.ProcessId != readerProcess.Id) throw new InvalidOperationException("READER_READY_NOT_OWNED");
            Write(directory, "ready.json", new
            {
                publisherPid = Environment.ProcessId, readerPid = readerProcess.Id, pipeCurrentUserOnly = true,
                sourceBounds, dpiX, dpiY, historyEnabled = true, originalFormatCount = original.Entries.Count,
                fixtureFormat = "2560x1440 top-down BGRA32, 10240-byte stride", fixtureSha256 = Convert.ToHexString(SHA256.HashData(expected)),
                testedAssemblies,
                scope = "Owned native 2560x1440 source; protected original clipboard; 1 cold + 5 warmup + 30 hot samples."
            });
            var capture = new GdiCaptureProvider();
            for (int index = 0; index < SampleCount; index++)
            {
                var sample = new Sample { Index = index, Phase = index == 0 ? "cold" : index <= 5 ? "warmup" : "hot", Token = nonce + ":" + index };
                samples.Add(sample);
                stage = "sample-" + index;
                VerifyFixture(fixture, desired);
                if (ownedSequence is uint previous)
                {
                    if (!NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out uint current) || current != previous)
                        throw new InvalidOperationException("CLIPBOARD_CHANGED_BETWEEN_SAMPLES");
                }
                else if (NativeClipboard.Sequence != original.CapturedSequence) throw new InvalidOperationException("CLIPBOARD_CHANGED_BEFORE_FIRST_SAMPLE");
                sample.PreviousClipboardSequence = ownedSequence ?? original.CapturedSequence;
                Marshal.ThrowExceptionForHR(DwmFlush());
                sample.CaptureStartedQpc = Stopwatch.GetTimestamp();
                var frame = await capture.CaptureAsync(new CaptureRequest(desired));
                sample.CaptureCompletedQpc = Stopwatch.GetTimestamp(); // T0, before source verification and all output work.
                if (frame.Width != Width || frame.Height != Height || frame.Stride != Width * 4 || !frame.Bgra32.AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException("OWNED_SOURCE_FULL_PIXELS_DIFFER");
                sample.SourcePixelsMatch = true;
                var bitmap = ImageTransfer.ToBitmap(frame);
                typeof(WorkbenchWindow).GetMethod("SetImage", PrivateInstance)!.Invoke(workbench, [bitmap, null, "capture", null, null, null]);
                if (!copy.IsEnabled) throw new InvalidOperationException("PRODUCTION_COPY_DISABLED");
                try
                {
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await TaskProperty(workbench, "PendingCommand").WaitAsync(TimeSpan.FromSeconds(15));
                }
                finally { if (NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out uint published)) ownedSequence = published; }
                sample.CopyCompletedQpc = Stopwatch.GetTimestamp();
                if (ownedSequence is not uint sequence || !NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out uint checkedSequence) || checkedSequence != sequence)
                    throw new InvalidOperationException("PRODUCTION_COPY_OWNER_MISMATCH");
                if (sequence == sample.PreviousClipboardSequence) throw new InvalidOperationException("PRODUCTION_COPY_DID_NOT_PUBLISH_NEW_DATA");
                sample.ClipboardSequence = sequence;
                await output.WriteLineAsync(JsonSerializer.Serialize(new ReadRequest(index, sample.Token, sequence)));
                var line = await input.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                var response = JsonSerializer.Deserialize<ReadResult>(line ?? "") ?? throw new InvalidOperationException("READER_RESULT_MISSING");
                if (response.Index != index || response.Token != sample.Token || response.ProcessId != readerProcess.Id)
                    throw new InvalidOperationException("READER_RESULT_TOKEN_MISMATCH");
                sample.ReaderStartedQpc = response.StartedQpc; sample.ReaderVerifiedQpc = response.CompletedQpc;
                sample.PngPixelsMatch = response.PngPixelsMatch; sample.BitmapPixelsMatch = response.BitmapPixelsMatch;
                if (!response.Passed || response.Sequence != sequence) throw new InvalidOperationException("PUBLIC_CLIPBOARD_READ_FAILED_" + response.Failure);
                if (response.StartedQpc < sample.CopyCompletedQpc || response.CompletedQpc < response.StartedQpc)
                    throw new InvalidOperationException("READER_TIMESTAMPS_OUT_OF_ORDER");
                if (!NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out uint finalSequence) || finalSequence != sequence)
                    throw new InvalidOperationException("CLIPBOARD_CHANGED_DURING_READER_RESULT");
                sample.VerifiedQpc = Stopwatch.GetTimestamp(); // Conservative T1: full result + current ownership verified at publisher.
                if (sample.VerifiedQpc < sample.ReaderVerifiedQpc) throw new InvalidOperationException("PUBLISHER_TIMESTAMP_BEFORE_READER");
                sample.CompletedToVerifiedMs = Milliseconds(sample.CaptureCompletedQpc, sample.VerifiedQpc);
                sample.CompletedToReaderVerifiedMs = Milliseconds(sample.CaptureCompletedQpc, sample.ReaderVerifiedQpc);
                sample.CaptureStartedToVerifiedMs = Milliseconds(sample.CaptureStartedQpc, sample.VerifiedQpc);
                sample.Passed = true;
                Write(directory, "samples.json", samples);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            await output.WriteLineAsync("STOP");
            await readerProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (readerProcess.ExitCode != 0) throw new InvalidOperationException("READER_EXIT_FAILED");
            stage = "complete";
        }
        catch (Exception error) { failure = SafeFailure(error); }
        finally
        {
            try
            {
                if (original is not null && leaseWindow is not null)
                {
                    if (ownedSequence is uint owned)
                    {
                        if (NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out uint current) && current == owned)
                        {
                            for (int attempt = 0; attempt < 5 && !restored; attempt++)
                            {
                                try
                                {
                                    original.Publish(leaseWindow.Handle, owned);
                                    using var after = NativeClipboard.Snapshot(leaseWindow.Handle);
                                    restored = original.SameData(after);
                                }
                                catch (Exception error) { failure ??= SafeFailure(error); }
                                if (restored) break;
                                if (!NativeClipboard.TryGetOwnedSequence(leaseWindow.Handle, out owned)) { interrupted = true; break; }
                                await Task.Delay(100);
                            }
                        }
                        else interrupted = true;
                    }
                    else restored = NativeClipboard.Sequence == original.CapturedSequence;
                }
            }
            catch (Exception error) { failure ??= SafeFailure(error); }
            finally
            {
                try { if (workbench is not null) await InvokeTask(workbench, "CloseSessionAsync").WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (Exception error) { failure ??= SafeFailure(error); }
                finally
                {
                    try
                    {
                        try { fixture?.Close(); }
                        catch (Exception error) { failure ??= SafeFailure(error); }
                        windowsReleased = (fixtureHandle == 0 || !IsWindow(fixtureHandle)) && (workbenchHandle == 0 || !IsWindow(workbenchHandle));
                        if (readerProcess is not null)
                        {
                            try
                            {
                                if (!readerProcess.HasExited) { readerProcess.Kill(true); await readerProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                                readerReleased = readerProcess.HasExited;
                            }
                            catch (Exception error) { failure ??= SafeFailure(error); }
                            finally { readerProcess.Dispose(); }
                        }
                    }
                    finally { original?.Dispose(); leaseWindow?.Dispose(); SetThreadDpiAwarenessContext(priorDpi); }
                }
            }
        }
        var hot = samples.Where(item => item.Phase == "hot" && item.Passed).ToArray();
        bool assembliesUnchanged = testedAssemblies.Count > 0 && testedAssemblies.All(item =>
            File.Exists(item.Path) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.Path))) == item.Sha256);
        if (!assembliesUnchanged) failure ??= "TESTED_ASSEMBLIES_CHANGED_OR_MISSING";
        double? Percentile(double p) => hot.Length == 0 ? null : hot.Select(item => item.CompletedToVerifiedMs).Order().ElementAt((int)Math.Ceiling(hot.Length * p) - 1);
        bool passed = failure is null && samples.Count == SampleCount && samples.All(item => item.Passed)
            && hot.Length == 30 && Percentile(.95) is double p95 && double.IsFinite(p95) && p95 <= 300
            && restored && windowsReleased && readerReleased;
        Write(directory, "samples.json", samples);
        Write(directory, "report.json", new
        {
            passed, failure, stage, width = Width, height = Height, sourceBounds, dpiX, dpiY,
            sampleCount = samples.Count, requiredSamples = SampleCount, coldSamples = samples.Count(item => item.Phase == "cold"),
            warmupSamples = samples.Count(item => item.Phase == "warmup"), hotSamples = hot.Length,
            hotP50Ms = Percentile(.5), hotP95Ms = Percentile(.95), gateMs = 300, stopwatchFrequency = Stopwatch.Frequency,
            originalClipboardRestored = restored, newerClipboardPreserved = interrupted, windowsReleased, readerReleased,
            testedAssemblies, assembliesUnchanged,
            measurement = "T0 immediately after actual CaptureAsync returns. T1 after source BGRA verification, ToBitmap/SetImage, real Workbench copy button, export/PNG/OLE publication, separate-process Win32 GetClipboardData PNG + CF_BITMAP full-pixel validation, IPC return and final owner/sequence check. No validation or IPC time subtracted.",
            scope = "Single monitor at observed physical DPI. Source and output are unannotated opaque synthetic pixels; history enabled in isolated profile. All 36 raw samples retained (1 cold, 5 warmup, 30 hot); nearest-rank P95 only over hot samples. This is capture-completed to clipboard readability, not global hotkey or drag-selection latency."
        });
        application?.Shutdown();
        return passed ? 0 : 1;
    }

    private static Process StartReader(string pipeName, string sourcePath, string nonce)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("HOST_EXECUTABLE_MISSING");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--clipboard-latency-reader"); start.ArgumentList.Add(pipeName); start.ArgumentList.Add(sourcePath);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)); start.ArgumentList.Add(nonce);
        return Process.Start(start) ?? throw new InvalidOperationException("READER_NOT_STARTED");
    }

    private static List<AssemblyEvidence> AssemblyManifest()
    {
        var components = new (string Role, Assembly Assembly)[]
        {
            ("workbench-and-clipboard-transport", typeof(WorkbenchWindow).Assembly),
            ("native-screen-capture", typeof(GdiCaptureProvider).Assembly),
            ("editor-export", typeof(EditorView).Assembly),
            ("capture-model-and-geometry", typeof(CaptureFrame).Assembly),
            ("isolated-profile-and-history", typeof(AppSettingsStore).Assembly),
            ("publisher-reader-and-clipboard-lease-harness", typeof(ClipboardLatencyProbe).Assembly)
        };
        return components.Select(component =>
        {
            string path = component.Assembly.Location;
            var version = FileVersionInfo.GetVersionInfo(path);
            return new AssemblyEvidence(component.Role, component.Assembly.GetName().Name ?? "", path,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), version.FileVersion ?? "", version.ProductVersion ?? "",
                component.Assembly.ManifestModule.ModuleVersionId);
        }).ToList();
    }

    private static Task TaskProperty(object target, string name) => (Task)target.GetType().GetProperty(name, PrivateInstance)!.GetValue(target)!;
    private static Task InvokeTask(object target, string name) => (Task)target.GetType().GetMethod(name, PrivateInstance)!.Invoke(target, null)!;
    private static double Milliseconds(long started, long finished) => (finished - started) * 1000d / Stopwatch.Frequency;
    private static string SafeFailure(Exception error) => error is InvalidOperationException && !error.Message.Contains(' ') ? error.Message : error.GetType().Name + ":" + error.HResult.ToString("X8");
    private static void Write(string directory, string name, object content)
    {
        string path = Path.Combine(directory, name), temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(content, Json)); File.Move(temporary, path, true);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
    private static byte[] Pattern()
    {
        var pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
        { int i = (y * Width + x) * 4; pixels[i] = (byte)((x * 3 + y * 7) & 255); pixels[i + 1] = (byte)((x * 11 + y * 5) & 255); pixels[i + 2] = (byte)((x * 13 + y * 17) & 255); pixels[i + 3] = 255; }
        return pixels;
    }
    private static PixelRect PlaceFixture(Window window, PixelRect desired)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        for (int pass = 0; pass < 2; pass++)
        {
            var dpi = VisualTreeHelper.GetDpi(window); window.Width = desired.Width / dpi.DpiScaleX; window.Height = desired.Height / dpi.DpiScaleY;
            window.UpdateLayout();
            if (!SetWindowPos(handle, -1, desired.X, desired.Y, desired.Width, desired.Height, 0x0010)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        VerifyFixture(window, desired); return desired;
    }
    private static void VerifyFixture(Window window, PixelRect expected)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (!GetClientRect(handle, out var rect)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var origin = new NativePoint();
        if (!ClientToScreen(handle, ref origin) || origin.X != expected.X || origin.Y != expected.Y || rect.Right != Width || rect.Bottom != Height)
            throw new InvalidOperationException("FIXTURE_PHYSICAL_CLIENT_CLIPPED");
        foreach (var point in new[] { new NativePoint(expected.X + 1, expected.Y + 1), new NativePoint(expected.Right - 2, expected.Y + 1),
            new NativePoint(expected.X + 1, expected.Bottom - 2), new NativePoint(expected.Right - 2, expected.Bottom - 2), new NativePoint(expected.X + Width / 2, expected.Y + Height / 2) })
            if (WindowFromPoint(point) != handle) throw new InvalidOperationException("FIXTURE_PHYSICAL_SOURCE_OCCLUDED");
    }

    private sealed class Sample
    {
        public int Index { get; set; } public string Phase { get; set; } = ""; public string Token { get; set; } = "";
        public bool Passed { get; set; } public bool SourcePixelsMatch { get; set; } public bool PngPixelsMatch { get; set; } public bool BitmapPixelsMatch { get; set; }
        public uint PreviousClipboardSequence { get; set; } public uint ClipboardSequence { get; set; }
        public long CaptureStartedQpc { get; set; } public long CaptureCompletedQpc { get; set; } public long CopyCompletedQpc { get; set; }
        public long ReaderStartedQpc { get; set; } public long ReaderVerifiedQpc { get; set; } public long VerifiedQpc { get; set; }
        public double CompletedToVerifiedMs { get; set; } public double CompletedToReaderVerifiedMs { get; set; } public double CaptureStartedToVerifiedMs { get; set; }
    }
    private sealed record Ready(string Token, int ProcessId);
    private sealed record AssemblyEvidence(string Role, string Name, string Path, string Sha256, string FileVersion, string ProductVersion, Guid ModuleVersionId);
    private sealed record ReadRequest(int Index, string Token, uint Sequence);
    private sealed record ReadResult(int Index, string Token, int ProcessId, uint Sequence, long StartedQpc, long CompletedQpc, bool PngPixelsMatch, bool BitmapPixelsMatch, bool Passed, string? Failure);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint(int x, int y) { public int X = x, Y = y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClientRect(nint window, out NativeRect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClientToScreen(nint window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);
}
