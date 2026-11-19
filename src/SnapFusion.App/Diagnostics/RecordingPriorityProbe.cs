using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Actual apphost rendering and capture entry, with only an owned desktop scene and worker.</summary>
public static class RecordingPriorityProbe
{
    private static Action<CaptureOverlayWindow>? observeLoaded;
    static RecordingPriorityProbe() => EventManager.RegisterClassHandler(typeof(CaptureOverlayWindow), FrameworkElement.LoadedEvent,
        new RoutedEventHandler((sender, _) => observeLoaded?.Invoke((CaptureOverlayWindow)sender)));

    public static async Task<int> RunAsync(string directory, bool blocked = false)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("RECORDING_PRIORITY_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        string data = Path.Combine(directory, "local-data"), jobs = Path.Combine(data, "recordings");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false, StartupEnabled = false
        });
        var checks = new Dictionary<string, bool>(); var observations = new Dictionary<string, object?>();
        var samples = new List<PrioritySample>(); string stage = "setup"; string? failure = null;
        var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
        var fixture = new Window
        {
            Title = "SnapFusion owned recording-priority scene", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(220, 40, 60))
        };
        var provider = new TimedOwnedCapture(bounds);
        var workbench = new WorkbenchWindow(false, data, provider) { Left = 700, Top = 100, Topmost = true, ShowActivated = false };
        RecordingWindow? controls = null; CaptureOverlayWindow? overlay = null;
        SemaphoreSlim? gate = null; bool held = false;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        bool hiddenAtPresentation = true, preservedJobs = true, restoredWindows = true, releasedOverlays = true,
            correctRecorderState = true, completedRecordings = true;
        try
        {
            // Read the product's process-wide choice; the probe must never switch a failing renderer to another mode.
            observations["processRenderMode"] = RenderOptions.ProcessRenderMode.ToString();
            observations["qpcFrequency"] = Stopwatch.Frequency;
            checks["product-process-is-already-software-only"] = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
            Require(checks["product-process-is-already-software-only"], "PRODUCT_RENDER_MODE_MISMATCH");
            checks["benchmark-is-the-complete-physical-display"] = bounds.Width > 16 && bounds.Height > 16;
            Require(checks["benchmark-is-the-complete-physical-display"], "BENCHMARK_PHYSICAL_INTERIOR_EMPTY");
            fixture.Show(); nint fixtureHandle = new WindowInteropHelper(fixture).Handle;
            Require(SetWindowPos(fixtureHandle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010), "FIXTURE_PLACEMENT_FAILED");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Marshal.ThrowExceptionForHR(DwmFlush());
            Require(WindowBounds(fixtureHandle) == bounds, "FIXTURE_PHYSICAL_BOUNDS_MISMATCH");
            provider.ExpectedSceneColor = ReadSceneColor(fixtureHandle, bounds);
            observations["sourceRgb"] = new[] { 220, 40, 60 };
            observations["desktopRgb"] = new[] { (int)provider.ExpectedSceneColor.R, provider.ExpectedSceneColor.G, provider.ExpectedSceneColor.B };
            observations["physicalBounds"] = bounds;
            observations["fixtureDpi"] = VisualTreeHelper.GetDpi(fixture).PixelsPerInchX;
            observations["fixtureRenderMode"] = ((HwndSource)PresentationSource.FromVisual(fixture)).CompositionTarget.RenderMode.ToString();
            workbench.Show(); await workbench.PersistenceReady.WaitAsync(budget.Token);
            var target = new RecordingTarget(RecordingTargetKind.Window, fixtureHandle, (uint)Environment.ProcessId,
                bounds.X, bounds.Y, bounds.Width, bounds.Height);
            typeof(WorkbenchWindow).GetMethod("OpenRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workbench, [target]);
            controls = Field<RecordingWindow>(workbench, "recordingWindow"); controls.Topmost = true;
            await controls.PendingOperation.WaitAsync(budget.Token); Field<DispatcherTimer>(controls, "timer").Stop();
            provider.Hidden = () => WindowBounds(fixtureHandle) == bounds && !workbench.IsVisible && !controls.IsVisible;
            provider.BarriersSatisfied = () => workbench.CaptureBarriersCompletedQpc >= controls.CorePauseCompletedQpc &&
                controls.CorePauseCompletedQpc > 0 && workbench.CaptureDesktopReadyQpc > 0 &&
                workbench.CaptureBarriersCompletedQpc >= workbench.CaptureDesktopReadyQpc &&
                controls.CurrentStatus.State == (blocked ? RecordingState.Failed : RecordingState.Paused);

            for (int index = 0; index < 31; index++)
            {
                budget.Token.ThrowIfCancellationRequested(); stage = "recording-" + index;
                await ClickRecording(controls, "开始录制", budget.Token);
                var client = Field<RecordingWorkerClient>(controls, "client");
                var before = await UntilFrames(client, budget.Token);
                Require(before.JobId is not null && client.ActiveProcessId is not null, "RECORDING_NOT_ACTIVE");
                using var process = Process.GetProcessById(client.ActiveProcessId!.Value);
                if (blocked)
                {
                    gate = Field<SemaphoreSlim>(client, "exchange");
                    await gate.WaitAsync(budget.Token); held = true;
                }
                var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int ignoredHiddenPresentations = 0;
                observeLoaded = created =>
                {
                    if (ReferenceEquals(overlay, created)) return;
                    overlay = created;
                    created.ContentRendered += (_, _) =>
                    {
                        if (!created.IsReadyForInitialPresentation)
                        { ignoredHiddenPresentations++; return; }
                        nint shown = new WindowInteropHelper(created).Handle;
                        if (shown != 0 && IsWindowVisible(shown) && WindowBounds(shown) == bounds)
                            presented.TrySetResult();
                    };
                };
                stage = "capture-" + index;
                int[] gcBefore = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
                var watch = Stopwatch.StartNew(); provider.BeginSample(watch);
                Button captureButton = Descendants<Button>(workbench).Single(button => Equals(button.Content, "区域 / 窗口截图"));
                Require(captureButton.IsEnabled, "CAPTURE_ENTRY_DISABLED");
                captureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Task capture = workbench.PendingCommand;
                await Task.WhenAny(capture, presented.Task).WaitAsync(TimeSpan.FromSeconds(3), budget.Token);
                Require(!capture.IsCompleted, provider.Failure ?? "CAPTURE_ENDED_BEFORE_PRESENTATION: " + Field<TextBlock>(workbench, "status").Text);
                await presented.Task.WaitAsync(budget.Token);
                double rendered = watch.Elapsed.TotalMilliseconds;
                var shownOverlay = overlay ?? throw new InvalidOperationException("CAPTURE_OVERLAY_MISSING");
                SurfaceObservation presentation;
                int presentationAttempts = 0;
                var presentationHistory = new List<PresentationAttempt>();
                observations["activePresentationHistory"] = presentationHistory;
                while (true)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Marshal.ThrowExceptionForHR(DwmFlush());
                    double dwmFlushed = watch.Elapsed.TotalMilliseconds;
                    presentationAttempts++;
                    presentation = ObserveVisibleSurface(shownOverlay, bounds, provider.ExpectedSceneColor);
                    presentationHistory.Add(new(presentationAttempts, dwmFlushed, watch.Elapsed.TotalMilliseconds, presentation));
                    if (presentation.Matches) break;
                    observations["lastIncompletePresentation"] = presentation;
                    Require(watch.Elapsed < TimeSpan.FromSeconds(3), "CAPTURE_VISIBLE_PIXELS_NOT_READY: " + presentation.Failure);
                    budget.Token.ThrowIfCancellationRequested();
                    await Dispatcher.Yield(DispatcherPriority.Render);
                }
                // Preserve ADR-0075's ContentRendered -> ApplicationIdle -> first
                // DwmFlush timing contract. This is not a physical scanout clock.
                // Independently report the full pixel verification endpoint and
                // every retry; never present those as a <=200ms measurement.
                double composited = presentationHistory[0].DwmFlushedMs;
                observations.Remove("activePresentationHistory");
                var sample = new PrioritySample(index, index == 0, before.JobId!.Value, process.Id, before.FrameCount,
                    provider.EnterMs, provider.CapturedMs, provider.VerifiedMs, rendered, composited)
                {
                    GcBefore = gcBefore, GcAfter = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)],
                    Preparation = workbench.CapturePreparationDiagnostics, OverlayStartup = overlay?.StartupDiagnostics,
                    Presentation = presentation, PresentationAttempts = presentationAttempts,
                    PresentationHistory = presentationHistory, FirstDwmFlushedMs = presentationHistory[0].DwmFlushedMs,
                    PixelVerificationCompletedMs = watch.Elapsed.TotalMilliseconds,
                    IgnoredHiddenPresentations = ignoredHiddenPresentations
                };
                samples.Add(sample);
                hiddenAtPresentation &= !workbench.IsVisible && !controls.IsVisible;
                correctRecorderState &= provider.AllBarriersSatisfied && controls.CurrentStatus.State == (blocked ? RecordingState.Failed : RecordingState.Paused);
                preservedJobs &= controls.CurrentStatus.JobId == before.JobId;
                Require(hiddenAtPresentation && correctRecorderState && preservedJobs, "CAPTURE_PRIORITY_STATE_MISMATCH");
                nint overlayHandle = new WindowInteropHelper(shownOverlay).Handle;
                shownOverlay.Close(); overlay = null; await capture.WaitAsync(TimeSpan.FromSeconds(3), budget.Token);
                restoredWindows &= workbench.IsVisible && controls.IsVisible;
                releasedOverlays &= !IsWindow(overlayHandle);
                if (held) { gate!.Release(); held = false; }
                stage = "verify-recording-" + index;
                if (blocked)
                {
                    await ClickRecording(controls, "刷新列表", budget.Token);
                    await process.WaitForExitAsync(budget.Token).WaitAsync(TimeSpan.FromSeconds(2), budget.Token);
                    await WaitForLease(jobs, before.JobId.Value, budget.Token);
                    var listed = controls.CurrentStatus.Jobs?.SingleOrDefault(job => job.Id == before.JobId && !job.Active);
                    Require(listed is not null && listed.FrameCount >= before.FrameCount, "CONFIRMED_JOB_NOT_LISTED_FOR_RECOVERY");
                    int verified = VerifyConfirmedFrames(jobs, before.JobId.Value, before.Width, before.Height,
                        before.FrameCount, listed!.FrameCount, budget.Token);
                    completedRecordings &= process.HasExited && client.IsInterrupted && verified >= before.FrameCount;
                    samples[^1] = sample with { ProcessExited = process.HasExited, RecoveredFrames = verified };
                }
                else
                {
                    await ClickRecording(controls, "停止录制", budget.Token);
                    completedRecordings &= controls.CurrentStatus.Success && controls.CurrentStatus.State == RecordingState.Recorded;
                    samples[^1] = sample with { RecoveredFrames = controls.CurrentStatus.FrameCount };
                }
                Require(completedRecordings && restoredWindows && releasedOverlays, "POST_CAPTURE_RECOVERY_MISMATCH");
                // Measurement is finished; retain each completed sample even if a later iteration fails.
                await File.WriteAllTextAsync(Path.Combine(directory, $"sample-{index:D2}.json"),
                    JsonSerializer.Serialize(samples[^1], new JsonSerializerOptions { WriteIndented = true }), budget.Token);
            }
            stage = "thresholds";
            checks["one-cold-and-thirty-warm-samples"] = samples.Count == 31 && samples.Count(sample => !sample.Cold) == 30;
            checks["all-readbacks-match-the-complete-owned-interior"] = provider.VerifiedFrames == 31;
            checks["workbench-and-recorder-hidden-at-readback"] = provider.AllWindowsHidden;
            checks["workbench-and-recorder-hidden-at-presentation"] = hiddenAtPresentation;
            checks["recorder-pauses-or-fails-with-the-same-confirmed-job"] = correctRecorderState && preservedJobs;
            checks["cancel-restores-windows-and-releases-overlays"] = restoredWindows && releasedOverlays;
            checks[blocked ? "every-terminated-worker-releases-confirmed-recoverable-frames" : "every-paused-recording-stops-normally"] = completedRecordings;
            checks["warm-preparation-p95-less-than-160ms"] = P95(samples.Select(sample => sample.CaptureStartMs)) < 160;
            checks["warm-composited-p95-at-most-200ms"] = P95(samples.Select(sample => sample.CompositedMs)) <= 200;
            stage = "completed";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            failure = error.GetType().Name + ": " + error.Message;
            var recorderStatus = controls?.CurrentStatus;
            observations["failedCapture"] = new
            {
                workbench.LastCaptureFailure, Preparation = workbench.CapturePreparationDiagnostics,
                Recorder = recorderStatus is null ? null : new
                {
                    recorderStatus.State, recorderStatus.Success, recorderStatus.ErrorCode,
                    recorderStatus.JobId, recorderStatus.FrameCount
                },
                Provider = new { provider.EnterMs, provider.CapturedMs, provider.VerifiedMs, provider.Failure,
                    provider.AllWindowsHidden, provider.AllBarriersSatisfied }
            };
        }
        finally
        {
            observeLoaded = null; overlay?.Close();
            if (held) { gate!.Release(); held = false; }
            try { await workbench.CloseSessionAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception error) when (error is not OutOfMemoryException) { failure ??= "Cleanup: " + error.GetType().Name + ": " + error.Message; }
            fixture.Close();
        }
        bool passed = failure is null && checks.Count == 11 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.UtcNow, passed, blocked, stage, failure, checks, observations, samples,
            preparationP95Ms = P95(samples.Select(sample => sample.CaptureStartMs)),
            capturedP95Ms = P95(samples.Select(sample => sample.CapturedMs)),
            verifiedP95Ms = P95(samples.Select(sample => sample.VerifiedMs)),
            overlayP95Ms = P95(samples.Select(sample => sample.OverlayMs)),
            compositedP95Ms = P95(samples.Select(sample => sample.CompositedMs)),
            scope = "Real apphost's existing SoftwareOnly mode and theme. Actual capture button and full physical display bounds recorded in observations, without reducing the capture area. Exact BGRA over the entire source interior excluding the WGC 8-pixel indicator border; ContentRendered is accepted only after the real frame is bound and the HWND is visible at its full physical bounds. Following DwmFlush, one real desktop scanline snapshot supplies eight spread samples, excluding toolbar, magnifier and selection borders. All eight expected pixels must match one actual submitted render state (the first screenshot or the latest hover update), using its recorded highlight and fixed alpha-135 mask; mixed states are rejected. FirstDwmFlushedMs preserves the old composition endpoint separately; PresentationHistory records each DwmFlush endpoint, observation completion, snapshot QPC interval, expected state and all eight pixels. CompositedMs retains the original ADR-0075 first DwmFlush endpoint following visible bound ContentRendered and ApplicationIdle; it is not a physical scanout measurement. PixelVerificationCompletedMs separately includes every readback and retry, with no subtraction or sample dropping; no 200ms claim is made for that independent endpoint. One cold/30 warm samples; no changed pause budget, thresholds, renderer, clipboard or physical input. Results apply to the recorded display size and environment, not every display configuration."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 2;
    }

    private static double? P95(IEnumerable<double> values)
    { var warm = values.Skip(1).Order().ToArray(); return warm.Length == 30 ? warm[28] : null; }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static async Task ClickRecording(RecordingWindow window, string label, CancellationToken token)
    {
        var button = Descendants<Button>(window).Single(item => Equals(item.Content, label)); Require(button.IsEnabled, "RECORDING_ENTRY_DISABLED: " + label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingOperation.WaitAsync(token);
    }
    private static async Task<RecordingStatus> UntilFrames(RecordingWorkerClient client, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            var status = await client.SendAsync(new(RecordingOperation.Status), token);
            if (status.FrameCount >= 2) return status;
            Require(status.Success && status.State == RecordingState.Recording, "RECORDING_FAILED: " + status.ErrorCode);
            await Task.Delay(20, token);
        }
        throw new TimeoutException("RECORDING_DID_NOT_CONFIRM_TWO_FRAMES");
    }
    private static async Task WaitForLease(string root, Guid id, CancellationToken token)
    {
        var watch = Stopwatch.StartNew(); string path = Path.Combine(root, id.ToString("N"), ".lease");
        while (watch.Elapsed < TimeSpan.FromSeconds(2))
        {
            try { using var lease = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return; }
            catch (IOException) { await Task.Delay(10, token); }
        }
        throw new IOException("TERMINATED_WORKER_LEASE_STILL_HELD");
    }
    private static int VerifyConfirmedFrames(string root, Guid id, int width, int height, int confirmed, int listed, CancellationToken token)
    {
        // The app deliberately has no Recording assembly dependency. Observe the packaged worker's
        // recovery list, then independently read this probe's own durable manifest and PNG bytes.
        string job = Path.Combine(root, id.ToString("N")), manifestPath = Path.Combine(job, "manifest.json");
        Require(new FileInfo(manifestPath).Length is > 0 and <= 2 * 1024 * 1024, "RECOVERY_MANIFEST_SIZE_INVALID");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath), new JsonDocumentOptions { MaxDepth = 8 });
        var value = manifest.RootElement;
        Require(value.GetProperty("Version").GetInt32() == 1 && value.GetProperty("Id").GetString() == id.ToString("N") &&
            value.GetProperty("Width").GetInt32() == width && value.GetProperty("Height").GetInt32() == height, "RECOVERY_MANIFEST_IDENTITY_CHANGED");
        var frames = value.GetProperty("Frames");
        Require(frames.GetArrayLength() == listed && listed >= confirmed && listed <= 18000, "RECOVERY_MANIFEST_COUNT_MISMATCH");
        int index = 0; long previousTimestamp = -1;
        foreach (var frame in frames.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string file = $"{index:D6}.png"; long timestamp = frame.GetProperty("TimestampTicks").GetInt64();
            Require(frame.GetProperty("Index").GetInt32() == index && frame.GetProperty("File").GetString() == file &&
                (index == 0 ? timestamp == 0 : timestamp > previousTimestamp), "RECOVERY_FRAME_ORDER_MISMATCH");
            string path = Path.Combine(job, "frames", file);
            long length = new FileInfo(path).Length;
            Require(length is > 0 and <= 64 * 1024 * 1024 && length == frame.GetProperty("Length").GetInt64(), "RECOVERY_PNG_LENGTH_MISMATCH");
            byte[] bytes = File.ReadAllBytes(path);
            try
            {
                Require(Convert.ToHexString(SHA256.HashData(bytes)) == frame.GetProperty("Sha256").GetString(), "RECOVERY_PNG_HASH_MISMATCH");
                using var stream = new MemoryStream(bytes, writable: false);
                var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Require(decoded.Frames.Count == 1 && decoded.Frames[0].PixelWidth == width && decoded.Frames[0].PixelHeight == height,
                    "RECOVERY_PNG_DECODE_MISMATCH");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            previousTimestamp = timestamp; index++;
        }
        return index;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        { var child = VisualTreeHelper.GetChild(root, index); if (child is T item) yield return item; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }
    private static PixelRect WindowBounds(nint window)
    {
        Require(GetWindowRect(window, out var rect), "FIXTURE_WINDOW_BOUNDS_UNAVAILABLE");
        return new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }
    private static PixelColor ReadSceneColor(nint fixture, PixelRect bounds)
    {
        var point = new NativePoint { X = bounds.X + bounds.Width / 2, Y = bounds.Y + bounds.Height / 2 };
        Require(WindowFromPoint(point) == fixture, "OWNED_SCENE_IS_COVERED");
        nint dc = GetDC(0); Require(dc != 0, "DESKTOP_REFERENCE_DC_FAILED");
        try { uint value = GetPixel(dc, point.X, point.Y); Require(value != uint.MaxValue, "DESKTOP_REFERENCE_PIXEL_FAILED"); return new((byte)value, (byte)(value >> 8), (byte)(value >> 16), 255); }
        finally { Require(ReleaseDC(0, dc) == 1, "DESKTOP_REFERENCE_RELEASE_FAILED"); }
    }
    private sealed record PrioritySample(int Index, bool Cold, Guid JobId, int ProcessId, int ConfirmedFrames,
        double CaptureStartMs, double CapturedMs, double VerifiedMs, double OverlayMs, double CompositedMs)
    {
        public bool? ProcessExited { get; init; }
        public int? RecoveredFrames { get; init; }
        public int[] GcBefore { get; init; } = [];
        public int[] GcAfter { get; init; } = [];
        public object? Preparation { get; init; }
        public object? OverlayStartup { get; init; }
        public SurfaceObservation? Presentation { get; init; }
        public int PresentationAttempts { get; init; }
        public int IgnoredHiddenPresentations { get; init; }
        public double FirstDwmFlushedMs { get; init; }
        public double PixelVerificationCompletedMs { get; init; }
        public IReadOnlyList<PresentationAttempt> PresentationHistory { get; init; } = [];
    }

    private sealed record SurfacePixel(int X, int Y, bool InsideHighlight, PixelColor Expected, PixelColor Actual);
    private sealed record PresentationAttempt(int Index, double DwmFlushedMs, double ObservationCompletedMs, SurfaceObservation Surface);
    private sealed record SurfaceObservation(bool Matches, string? Failure, bool Bound, bool Ready, bool NativeVisible,
        bool NativeBoundsMatch, PixelRect? Highlight, PixelRect? LogicalHighlight, long RenderQpc,
        PixelRect? SnapshotBounds, long SnapshotStartedQpc, long SnapshotCopiedQpc, long SnapshotCompletedQpc,
        IReadOnlyList<SurfacePixel> Pixels)
    {
        public double? SnapshotReadbackMs => SnapshotStartedQpc > 0 && SnapshotCompletedQpc >= SnapshotStartedQpc
            ? (SnapshotCompletedQpc - SnapshotStartedQpc) * 1000d / Stopwatch.Frequency : null;
    }

    private static SurfaceObservation ObserveVisibleSurface(CaptureOverlayWindow overlay, PixelRect bounds, PixelColor sourceColor)
    {
        nint handle = new WindowInteropHelper(overlay).Handle;
        bool visible = handle != 0 && IsWindowVisible(handle);
        bool nativeBoundsMatch = handle != 0 && WindowBounds(handle) == bounds;
        PixelRect? logicalHighlight = overlay.SelectedBounds ?? (PixelRect?)typeof(CaptureOverlayWindow)
            .GetProperty("HoverBounds", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay);
        // The async window hit-test may submit a second frame before DWM displays
        // it. The actual first submitted frame is already a usable screenshot;
        // requiring the later hover highlight would measure a different feature.
        PixelRect? highlight = overlay.FirstRenderedHighlight;
        long renderQpc = overlay.FirstBoundSurfaceRenderQpc;
        PixelRect? snapshotBounds = null;
        long snapshotStartedQpc = 0, snapshotCopiedQpc = 0, snapshotCompletedQpc = 0;
        var pixels = new List<SurfacePixel>(8);
        SurfaceObservation Result(bool matches, string? failure) => new(matches, failure, overlay.IsFrameBound,
            overlay.IsReadyForInitialPresentation, visible, nativeBoundsMatch, highlight, logicalHighlight, renderQpc,
            snapshotBounds, snapshotStartedQpc, snapshotCopiedQpc, snapshotCompletedQpc, pixels);
        if (!overlay.IsReadyForInitialPresentation || !visible || !nativeBoundsMatch || !overlay.LastSurfaceRenderHadFrame)
            return Result(false, "OVERLAY_NOT_BOUND_VISIBLE_AT_PHYSICAL_BOUNDS");
        // This is an ordinary opaque HWND. A layered/transparent shell must not pass
        // merely because the owned source fixture underneath has the same color.
        if ((GetWindowLongPtrW(handle, -20).ToInt64() & 0x80000) != 0)
            return Result(false, "OVERLAY_UNEXPECTED_LAYERED_WINDOW");
        Border toolbar = Field<Border>(overlay, "toolbar");
        Rect toolbarPixels = toolbar.IsVisible
            ? new Rect(toolbar.PointToScreen(new Point()), toolbar.PointToScreen(new Point(toolbar.ActualWidth, toolbar.ActualHeight)))
            : Rect.Empty;
        Rect magnifier = overlay.LastMagnifierBounds;
        Rect magnifierPixels = magnifier.IsEmpty ? Rect.Empty
            : new Rect(overlay.PointToScreen(magnifier.TopLeft), overlay.PointToScreen(magnifier.BottomRight));
        if (!toolbarPixels.IsEmpty) toolbarPixels.Inflate(8, 8);
        if (!magnifierPixels.IsEmpty) magnifierPixels.Inflate(8, 8);
        PixelPoint[]? samplePoints = null;
        foreach (int row in new[] { 4, 6, 2, 5, 3, 7, 1 })
        {
            int y = bounds.Y + bounds.Height * row / 8;
            var candidates = new List<PixelPoint>(16);
            for (int column = 1; column < 32; column += 2)
            {
                int x = bounds.X + bounds.Width * column / 32;
                var point = new Point(x, y);
                if (toolbarPixels.Contains(point) || magnifierPixels.Contains(point)) continue;
                if (new[] { highlight, overlay.LastRenderedHighlight }.Any(candidate => candidate is { } edge &&
                    ((x >= edge.X - 8 && x <= edge.Right + 8 && (Math.Abs(y - edge.Y) <= 8 || Math.Abs(y - edge.Bottom) <= 8)) ||
                     (y >= edge.Y - 8 && y <= edge.Bottom + 8 && (Math.Abs(x - edge.X) <= 8 || Math.Abs(x - edge.Right) <= 8))))) continue;
                candidates.Add(new(x, y));
            }
            if (candidates.Count < 8) continue;
            samplePoints = Enumerable.Range(0, 8).Select(index => candidates[index * (candidates.Count - 1) / 7]).ToArray();
            snapshotBounds = new(bounds.X, y, bounds.Width, 1);
            break;
        }
        if (samplePoints is null) return Result(false, "INSUFFICIENT_UNCOVERED_VISIBLE_PIXELS");
        bool OwnedPoints() => samplePoints.All(point => GetAncestor(WindowFromPoint(new NativePoint { X = point.X, Y = point.Y }), 2) == handle);
        if (!OwnedPoints()) return Result(false, "VISIBLE_PIXEL_NOT_OWNED_BY_OVERLAY");
        snapshotStartedQpc = Stopwatch.GetTimestamp();
        byte[] rowPixels = SnapshotDesktopRow(snapshotBounds!.Value, out snapshotCopiedQpc);
        snapshotCompletedQpc = Stopwatch.GetTimestamp();
        try
        {
            if (!OwnedPoints()) return Result(false, "VISIBLE_PIXEL_OWNERSHIP_CHANGED");
            foreach (var state in new[] {
                (Highlight: overlay.FirstRenderedHighlight, Qpc: overlay.FirstBoundSurfaceRenderQpc),
                (Highlight: overlay.LastRenderedHighlight, Qpc: overlay.LastSurfaceRenderQpc) })
            {
                if (state.Qpc == 0 || state.Qpc > snapshotStartedQpc) continue;
                highlight = state.Highlight; renderQpc = state.Qpc;
                pixels.Clear();
                bool matches = true;
                foreach (PixelPoint point in samplePoints)
                {
                    bool inside = highlight?.Contains(point) == true;
                    static byte Mask(byte component) => (byte)Math.Round(component * (255 - 135) / 255d);
                    PixelColor expected = inside ? sourceColor : new(Mask(sourceColor.R), Mask(sourceColor.G), Mask(sourceColor.B), 255);
                    int offset = (point.X - bounds.X) * 4;
                    var actual = new PixelColor(rowPixels[offset + 2], rowPixels[offset + 1], rowPixels[offset], 255);
                    pixels.Add(new(point.X, point.Y, inside, expected, actual));
                    matches &= Math.Abs(actual.R - expected.R) <= 1 && Math.Abs(actual.G - expected.G) <= 1 && Math.Abs(actual.B - expected.B) <= 1;
                }
                if (matches) return Result(true, null);
            }
            return Result(false, "VISIBLE_PIXEL_MISMATCH");
        }
        finally { CryptographicOperations.ZeroMemory(rowPixels); }
    }

    private static byte[] SnapshotDesktopRow(PixelRect bounds, out long copiedQpc)
    {
        nint desktop = GetDC(0), memory = 0, bitmap = 0, previous = 0;
        Require(desktop != 0, "VISIBLE_SNAPSHOT_DC_UNAVAILABLE");
        try
        {
            memory = CreateCompatibleDC(desktop); Require(memory != 0, "VISIBLE_SNAPSHOT_MEMORY_DC_UNAVAILABLE");
            var info = new BitmapInfo { Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = bounds.Width, Height = -1,
                Planes = 1, BitCount = 32, SizeImage = checked((uint)bounds.Width * 4) };
            bitmap = CreateDIBSection(desktop, ref info, 0, out nint data, 0, 0);
            Require(bitmap != 0 && data != 0, "VISIBLE_SNAPSHOT_DIB_UNAVAILABLE");
            previous = SelectObject(memory, bitmap);
            Require(previous != 0 && previous != new nint(-1), "VISIBLE_SNAPSHOT_SELECT_FAILED");
            Require(BitBlt(memory, 0, 0, bounds.Width, 1, desktop, bounds.X, bounds.Y, 0x40CC0020), "VISIBLE_SNAPSHOT_READ_FAILED");
            Require(GdiFlush(), "VISIBLE_SNAPSHOT_FLUSH_FAILED");
            copiedQpc = Stopwatch.GetTimestamp();
            byte[] bytes = new byte[checked(bounds.Width * 4)];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            nint restored = previous != 0 && previous != new nint(-1) ? SelectObject(memory, previous) : 1;
            bool bitmapReleased = bitmap == 0 || DeleteObject(bitmap);
            bool memoryReleased = memory == 0 || DeleteDC(memory);
            int desktopReleased = ReleaseDC(0, desktop);
            Require(restored != 0 && restored != new nint(-1) && bitmapReleased && memoryReleased && desktopReleased == 1,
                "VISIBLE_SNAPSHOT_RELEASE_FAILED");
        }
    }
    private sealed class TimedOwnedCapture(PixelRect bounds) : ICaptureProvider
    {
        public Stopwatch? Elapsed { get; set; }
        public Func<bool> Hidden { get; set; } = () => false;
        public Func<bool> BarriersSatisfied { get; set; } = () => false;
        public PixelColor ExpectedSceneColor { get; set; }
        public string? Failure { get; private set; }
        public double EnterMs { get; private set; }
        public double CapturedMs { get; private set; }
        public double VerifiedMs { get; private set; }
        public bool AllWindowsHidden { get; private set; } = true;
        public bool AllBarriersSatisfied { get; private set; } = true;
        public int VerifiedFrames { get; private set; }
        internal void BeginSample(Stopwatch watch)
        {
            Elapsed = watch; Failure = null;
            EnterMs = CapturedMs = VerifiedMs = 0;
        }
        public async Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            AllWindowsHidden &= Hidden();
            if (!AllWindowsHidden) { Failure = "OWNED_WINDOWS_VISIBLE_AT_READBACK"; throw new InvalidOperationException(Failure); }
            AllBarriersSatisfied &= BarriersSatisfied();
            if (!AllBarriersSatisfied) { Failure = "CORE_CAPTURE_BARRIER_INCOMPLETE_AT_READBACK"; throw new InvalidOperationException(Failure); }
            EnterMs = Elapsed!.Elapsed.TotalMilliseconds;
            var frame = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(bounds), cancellationToken);
            CapturedMs = Elapsed.Elapsed.TotalMilliseconds;
            Require(frame.Bounds == bounds, "GDI_CAPTURE_PHYSICAL_BOUNDS_CHANGED");
            int mismatch = ExactScenePixelVerifier.FindFirstMismatch(frame, ExpectedSceneColor);
            if (mismatch >= 0)
            {
                int x = mismatch % frame.Width, y = mismatch / frame.Width, offset = y * frame.Stride + x * 4;
                Failure = $"Owned scene mismatch at {x},{y}: BGRA={frame.Bgra32[offset]},{frame.Bgra32[offset + 1]},{frame.Bgra32[offset + 2]},{frame.Bgra32[offset + 3]}; expected={ExpectedSceneColor.B},{ExpectedSceneColor.G},{ExpectedSceneColor.R},{ExpectedSceneColor.A}.";
                throw new InvalidOperationException(Failure);
            }
            VerifiedMs = Elapsed.Elapsed.TotalMilliseconds; VerifiedFrames++; return frame;
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
    }
    [DllImport("dwmapi.dll", ExactSpelling = true)] private static extern int DwmFlush();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
