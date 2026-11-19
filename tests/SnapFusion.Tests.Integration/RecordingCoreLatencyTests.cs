using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Integration;

public sealed partial class RecordingWorkerTests
{
    private static Action<CaptureOverlayWindow>? observePriorityOverlay;
    private static bool priorityOverlayHandlerRegistered;
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation(bool blocked)
    {
        // ADR-0014 configures the shipped app before creating WPF windows. An in-process
        // test STA does not run that entry point and remains an explicit alternate-host diagnostic.
        string? host = Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_HOST");
        return host switch
        {
            null or "" or "apphost" => RunRecordingPriorityApphostAsync(blocked),
            "alternate-host" => RecordingQueueOnAlternateHostAsync(blocked),
            _ => throw new InvalidOperationException("SNAPFUSION_PRIORITY_HOST must be empty, apphost or alternate-host.")
        };
    }

    private static Task RecordingQueueOnAlternateHostAsync(bool blocked) => OnSta(() => WithPriorityRenderModeAsync(async () =>
    {
        string renderMode = RenderOptions.ProcessRenderMode.ToString();
        string? requestedRenderMode = Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_RENDER_MODE");
        if (!priorityOverlayHandlerRegistered)
        {
            EventManager.RegisterClassHandler(typeof(CaptureOverlayWindow), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => observePriorityOverlay?.Invoke((CaptureOverlayWindow)sender)));
            priorityOverlayHandlerRegistered = true;
        }
        using var directory = new TestDirectory();
        new AppSettingsStore(Path.Combine(directory.Path, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false
        });
        var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
        var fixture = Fixture(bounds); fixture.Topmost = true; fixture.Show();
        var provider = new PriorityTimedCapture(bounds);
        var workbench = new WorkbenchWindow(false, directory.Path, provider) { Left = 700, Top = 100, Topmost = true, ShowActivated = false };
        RecordingWindow? controls = null; SemaphoreSlim? gate = null; bool held = false;
        var samples = new List<PriorityLatencySample>();
        CaptureOverlayWindow? overlay = null;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(PriorityDwmFlush());
            Assert.Equal(bounds, ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle));
            // Keep the source's exact RGB target, but measure the actual desktop color independently
            // of the capture provider. WPF/DWM can quantize 220 to 219 on the current display path.
            // This latency test checks that every captured interior pixel is the owned scene,
            // not whether the desktop compositor preserves a brush's original channel values.
            Assert.Equal(Color.FromRgb(220, 40, 60), Assert.IsType<SolidColorBrush>(fixture.Background).Color);
            provider.ExpectedSceneColor = ReadPrioritySceneColor(fixture, bounds);
            TestContext.Current.TestOutputHelper!.WriteLine($"ownedScene sourceRgb=220,40,60;desktopRgb={provider.ExpectedSceneColor.R},{provider.ExpectedSceneColor.G},{provider.ExpectedSceneColor.B};physicalSize={bounds.Width}x{bounds.Height}");
            workbench.Show(); await workbench.PersistenceReady;
            var target = new RecordingTarget(RecordingTargetKind.Window, new WindowInteropHelper(fixture).Handle,
                (uint)Environment.ProcessId, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workbench, [target]);
            controls = PriorityField<RecordingWindow>(workbench, "recordingWindow"); controls.Topmost = true;
            await controls.PendingOperation; PriorityField<DispatcherTimer>(controls, "timer").Stop();
            provider.Hidden = () =>
            {
                Assert.Equal(bounds, ScrollNative.WindowBounds(new WindowInteropHelper(fixture).Handle));
                return !workbench.IsVisible && !controls.IsVisible;
            };
            // One cold sample, thirty warm samples; the busy queue belongs only to this test's actual worker.
            for (int index = 0; index < 31; index++)
            {
                await Click(controls, "开始录制");
                var client = PriorityField<RecordingWorkerClient>(controls, "client");
                var before = await Until(client, x => x.FrameCount >= 2);
                using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
                if (blocked) { gate = PriorityField<SemaphoreSlim>(client, "exchange"); await gate.WaitAsync(TestContext.Current.CancellationToken); held = true; }
                var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                observePriorityOverlay = created =>
                {
                    overlay = created;
                    created.ContentRendered += (_, _) =>
                    { if (created.IsReadyForInitialPresentation) presented.TrySetResult(); };
                };
                int gc0Before = GC.CollectionCount(0), gc1Before = GC.CollectionCount(1), gc2Before = GC.CollectionCount(2);
                var elapsed = Stopwatch.StartNew(); provider.Elapsed = elapsed;
                var captureButton = Descendants(workbench).OfType<Button>().Single(x => Equals(x.Content, "区域 / 窗口截图"));
                Assert.True(captureButton.IsEnabled);
                captureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Task capture = workbench.PendingCommand;
                await Task.WhenAny(capture, presented.Task).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
                Assert.False(capture.IsCompleted, provider.Failure ?? PriorityField<TextBlock>(workbench, "status").Text);
                await presented.Task;
                double renderedMs = elapsed.Elapsed.TotalMilliseconds;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Marshal.ThrowExceptionForHR(PriorityDwmFlush());
                double compositedMs = elapsed.Elapsed.TotalMilliseconds;
                samples.Add(new(index, provider.EnterMs, provider.CapturedMs, provider.VerifiedMs, renderedMs, compositedMs,
                    gc0Before, gc1Before, gc2Before, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)));
                Assert.False(workbench.IsVisible); Assert.False(controls.IsVisible);
                Assert.Equal(blocked ? RecordingState.Failed : RecordingState.Paused, controls.CurrentStatus.State);
                Assert.Equal(before.JobId, controls.CurrentStatus.JobId);
                overlay!.Close(); overlay = null; await capture;
                Assert.True(workbench.IsVisible); Assert.True(controls.IsVisible);
                if (held) { gate!.Release(); held = false; }
                if (blocked)
                {
                    await Click(controls, "刷新列表"); Assert.True(process.HasExited);
                    Assert.Contains(controls.CurrentStatus.Jobs!, x => x.Id == before.JobId && !x.Active && x.FrameCount >= before.FrameCount);
                }
                else await Click(controls, "停止录制");
            }
            double p95 = samples.Skip(1).Select(x => x.OverlayMs).Order().ElementAt(28);
            double compositedP95 = samples.Skip(1).Select(x => x.CompositedMs).Order().ElementAt(28);
            double preparationP95 = samples.Skip(1).Select(x => x.CaptureStartMs).Order().ElementAt(28);
            TestContext.Current.TestOutputHelper!.WriteLine($"recordingOverlay host=alternate-host;blocked={blocked};size={bounds.Width}x{bounds.Height};renderMode={renderMode};requestedRenderMode={requestedRenderMode ?? "unchanged"};warm=30;preparationP95Ms={preparationP95:F1};overlayP95Ms={p95:F1};compositedP95Ms={compositedP95:F1};samples={JsonSerializer.Serialize(samples)}");
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_LATENCY_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                Directory.CreateDirectory(evidence);
                await using var output = new FileStream(Path.Combine(evidence, $"recording-overlay-{blocked}.json"), FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(output, new { host = "alternate-host", blocked, bounds.Width, bounds.Height, renderMode, requestedRenderMode,
                    oracle = "exact-vector-all-interior-BGRA", preparationP95, p95, compositedP95, samples }, cancellationToken: TestContext.Current.CancellationToken);
            }
            Assert.True(preparationP95 < 160, $"Preparation P95 was {preparationP95:F1} ms; an unresponsive recorder must not add its old 250 ms deadline.");
            Assert.True(compositedP95 <= 200, $"Composited overlay P95 was {compositedP95:F1} ms on the stated local benchmark.");
        }
        finally
        {
            observePriorityOverlay = null; overlay?.Close(); if (held) gate!.Release();
            await workbench.CloseSessionAsync(); fixture.Close();
        }
    }));

    private static async Task WithPriorityRenderModeAsync(Func<Task> action)
    {
        RenderMode original = RenderOptions.ProcessRenderMode;
        string? requested = Environment.GetEnvironmentVariable("SNAPFUSION_PRIORITY_RENDER_MODE");
        if (!string.IsNullOrWhiteSpace(requested) && requested != nameof(RenderMode.SoftwareOnly))
            throw new InvalidOperationException("SNAPFUSION_PRIORITY_RENDER_MODE must be empty or SoftwareOnly.");
        try
        {
            if (requested == nameof(RenderMode.SoftwareOnly)) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            await action();
        }
        finally { RenderOptions.ProcessRenderMode = original; }
    }

    [Fact]
    public Task ExitDuringRecorderSuspensionNeverCapturesOrRestoresWindows() => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        new AppSettingsStore(Path.Combine(directory.Path, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false
        });
        var fixture = Fixture(); fixture.Show(); var provider = new ForbiddenPriorityCapture();
        var workbench = new WorkbenchWindow(false, directory.Path, provider) { Left = 700, Top = 100, ShowActivated = false };
        SemaphoreSlim? gate = null; bool held = false;
        try
        {
            workbench.Show(); await workbench.PersistenceReady;
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workbench, [Target(fixture)]);
            var controls = PriorityField<RecordingWindow>(workbench, "recordingWindow");
            await controls.PendingOperation; PriorityField<DispatcherTimer>(controls, "timer").Stop();
            await Click(controls, "开始录制");
            var client = PriorityField<RecordingWorkerClient>(controls, "client");
            var before = await Until(client, x => x.FrameCount >= 2);
            using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
            gate = PriorityField<SemaphoreSlim>(client, "exchange"); await gate.WaitAsync(TestContext.Current.CancellationToken); held = true;
            Task capture = workbench.CaptureAsync(false);
            Assert.False(controls.IsVisible); Assert.False(capture.IsCompleted);
            Task exit = workbench.CloseSessionAsync();
            await capture.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            Assert.Equal(0, provider.Calls); Assert.Null(workbench.Editor);
            Assert.Null(PriorityField<CaptureOverlayWindow?>(workbench, "overlay"));
            Assert.False(workbench.IsVisible); Assert.False(controls.IsVisible);
            gate.Release(); held = false;
            await exit.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(process.HasExited);
            await WaitForLeaseReleaseAsync(Path.Combine(directory.Path, "recordings"), before.JobId!.Value);
            Assert.True(SnapFusion.Recording.Journal.RecordingJournal.Recover(Path.Combine(directory.Path, "recordings"), before.JobId!.Value).Frames.Count >= before.FrameCount);
        }
        finally { if (held) gate!.Release(); await workbench.CloseSessionAsync(); fixture.Close(); }
    });

    private sealed class ForbiddenPriorityCapture : ICaptureProvider
    {
        public int Calls { get; private set; }
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        { Calls++; throw new InvalidOperationException("Canceled capture must not reach the provider."); }
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmFlush")] private static extern int PriorityDwmFlush();
    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern nint PriorityGetDC(nint window);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int PriorityReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint PriorityGetPixel(nint dc, int x, int y);

    private static PixelColor ReadPrioritySceneColor(Window fixture, PixelRect bounds)
    {
        int x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        Assert.Equal(new WindowInteropHelper(fixture).Handle, CursorWindowFromPoint(new CursorPoint { X = x, Y = y }));
        nint dc = PriorityGetDC(0);
        Assert.NotEqual(0, dc);
        try
        {
            uint color = PriorityGetPixel(dc, x, y);
            Assert.NotEqual(uint.MaxValue, color);
            return new((byte)color, (byte)(color >> 8), (byte)(color >> 16), 255);
        }
        finally { Assert.Equal(1, PriorityReleaseDC(0, dc)); }
    }

    private sealed record PriorityLatencySample(int Index, double CaptureStartMs, double CapturedMs, double VerifiedMs,
        double OverlayMs, double CompositedMs, int Gen0Before, int Gen1Before, int Gen2Before, int Gen0After, int Gen1After, int Gen2After);
    private sealed class PriorityTimedCapture(PixelRect bounds) : ICaptureProvider
    {
        public Stopwatch? Elapsed { get; set; }
        public Func<bool> Hidden { get; set; } = () => false;
        public PixelColor ExpectedSceneColor { get; set; }
        public string? Failure { get; private set; }
        public double EnterMs { get; private set; }
        public double CapturedMs { get; private set; }
        public double VerifiedMs { get; private set; }
        public async Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            Assert.True(Hidden()); EnterMs = Elapsed!.Elapsed.TotalMilliseconds;
            var frame = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(bounds), cancellationToken);
            CapturedMs = Elapsed.Elapsed.TotalMilliseconds;
            // WGC deliberately draws its system indicator at the captured window edge.
            // Inspect the full interior; this latency probe does not claim border removal.
            int mismatch = ExactScenePixelVerifier.FindFirstMismatch(frame, ExpectedSceneColor);
            VerifiedMs = Elapsed.Elapsed.TotalMilliseconds;
            if (mismatch >= 0)
            {
                var point = new PixelPoint(mismatch % frame.Width, mismatch / frame.Width);
                int p = point.Y * frame.Stride + point.X * 4;
                Failure = $"Owned capture pixel mismatch at ({point.X},{point.Y}): BGRA={frame.Bgra32[p]},{frame.Bgra32[p+1]},{frame.Bgra32[p+2]},{frame.Bgra32[p+3]}; desktop reference BGRA={ExpectedSceneColor.B},{ExpectedSceneColor.G},{ExpectedSceneColor.R},{ExpectedSceneColor.A}";
                throw new InvalidOperationException(Failure);
            }
            return frame;
        }
    }
}
