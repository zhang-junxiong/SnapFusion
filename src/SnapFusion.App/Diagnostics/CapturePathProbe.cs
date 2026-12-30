using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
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

namespace SnapFusion.App.Diagnostics;

/// <summary>Actual Workbench button path; only an owned solid fixture is read back.</summary>
public static class CapturePathProbe
{
    private static Action<CaptureOverlayWindow>? observeLoaded;
    static CapturePathProbe() => EventManager.RegisterClassHandler(typeof(CaptureOverlayWindow), FrameworkElement.LoadedEvent,
        new RoutedEventHandler((sender, _) => observeLoaded?.Invoke((CaptureOverlayWindow)sender)));

    public static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("CAPTURE_PATH_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        string data = Path.Combine(directory, "local-data");
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
        {
            CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false
        });
        var bounds = new DisplayGeometryService().GetDisplays()[0].Bounds;
        var fixture = new Window
        {
            Title = "SnapFusion owned capture-path fixture", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Left = bounds.X, Top = bounds.Y, Width = bounds.Width, Height = bounds.Height, Topmost = true, ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(36, 104, 172))
        };
        var provider = new OwnedCapture(bounds);
        var window = new WorkbenchWindow(false, data, provider) { Topmost = true };
        var checks = new Dictionary<string, bool>(); var samples = new List<Sample>();
        string? failure = null; string stage = "setup"; PinManagementView? management = null;
        object? quickEditorPreparation = null;
        var memory = new List<SessionPerformanceProbe.Memory>();
        CaptureOverlayWindow? activeOverlay = null;
        try
        {
            fixture.Show();
            nint fixtureHandle = new WindowInteropHelper(fixture).Handle;
            if (!SetWindowPos(fixtureHandle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(200);
            if (!GetWindowRect(fixtureHandle, out var rect) ||
                rect.Left != bounds.X || rect.Top != bounds.Y || rect.Right != bounds.Right || rect.Bottom != bounds.Bottom)
                throw new InvalidOperationException("CAPTURE_PATH_PHYSICAL_BOUNDS");
            // Re-raise the owned desktop stand-in above unrelated always-on-top tools before each readback.
            provider.Prepare = () => _ = SetWindowPos(fixtureHandle, new nint(-1), 0, 0, 0, 0, 0x0013);
            stage = "workbench-setup"; window.Show(); await window.PersistenceReady;
            window.SetImage(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 12, 34, 56, 255 }, 4));
            object original = window.Editor!;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            stage = "open-management";
            window.NavigateTo(WorkbenchPage.Pins); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            management = window.PinsPage!;
            window.NavigateTo(WorkbenchPage.Home); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            provider.WindowsHidden = () => !window.IsVisible && !management.IsVisible;
            memory.Add(SessionPerformanceProbe.Read("beforeCaptures"));
            bool hidden = true, restored = true, preserved = true, released = true;
            long clickQpc = 0, contentRenderedQpc = 0, applicationIdleQpc = 0, flushStartedQpc = 0, flushCompletedQpc = 0;

            async Task<CaptureOverlayWindow> BeginAsync(string label = "区域 / 窗口截图")
            {
                clickQpc = contentRenderedQpc = applicationIdleQpc = flushStartedQpc = flushCompletedQpc = 0;
                var rendered = new TaskCompletionSource<CaptureOverlayWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
                observeLoaded = overlay =>
                {
                    activeOverlay = overlay;
                    overlay.ContentRendered += (_, _) =>
                    {
                        if (overlay.IsReadyForInitialPresentation && !rendered.Task.IsCompleted)
                        {
                            contentRenderedQpc = Stopwatch.GetTimestamp();
                            rendered.TrySetResult(overlay);
                        }
                    };
                };
                window.NavigateTo(label.StartsWith("录制") ? WorkbenchPage.Recording : label == "屏幕取色" ? WorkbenchPage.Tools : WorkbenchPage.Home);
                if (label is "长截图…")
                    Descendants<Expander>(window).Single(e => Equals(e.Header, "截图选项")).IsExpanded = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                clickQpc = Stopwatch.GetTimestamp();
                Click(window, label);
                var selected = await rendered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                applicationIdleQpc = Stopwatch.GetTimestamp();
                flushStartedQpc = Stopwatch.GetTimestamp();
                Marshal.ThrowExceptionForHR(DwmFlush());
                flushCompletedQpc = Stopwatch.GetTimestamp();
                return selected;
            }

            for (int i = 0; i < 31; i++)
            {
                stage = "sample-" + i;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Marshal.ThrowExceptionForHR(DwmFlush());
                int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
                long allocated = GC.GetTotalAllocatedBytes(precise: false);
                var elapsed = Stopwatch.StartNew(); provider.Elapsed = elapsed;
                long triggerQpc = Stopwatch.GetTimestamp() - elapsed.ElapsedTicks;
                var overlay = await BeginAsync();
                double presentedMs = elapsed.Elapsed.TotalMilliseconds;
                // Materialize evidence only after the original end-to-end timing endpoint.
                int gen0Delta = GC.CollectionCount(0) - gen0, gen1Delta = GC.CollectionCount(1) - gen1, gen2Delta = GC.CollectionCount(2) - gen2;
                long allocatedDelta = GC.GetTotalAllocatedBytes(precise: false) - allocated;
                double? Milliseconds(long qpc) => qpc == 0 ? null : Stopwatch.GetElapsedTime(triggerQpc, qpc).TotalMilliseconds;
                samples.Add(new(i, i == 0, provider.CapturedMs, presentedMs, new
                {
                    TriggerQpc = triggerQpc, ClickQpc = clickQpc, ContentRenderedQpc = contentRenderedQpc,
                    ApplicationIdleQpc = applicationIdleQpc, FlushStartedQpc = flushStartedQpc, FlushCompletedQpc = flushCompletedQpc,
                    provider.ReadbackStartedQpc, provider.ReadbackReturnedQpc, provider.VerificationCompletedQpc,
                    ClickMs = Milliseconds(clickQpc), PreparationStartedMs = Milliseconds(window.CapturePreparationStartedQpc),
                    WindowsHiddenMs = Milliseconds(window.CaptureWindowsHiddenQpc), DesktopReadyMs = Milliseconds(window.CaptureDesktopReadyQpc),
                    BarriersCompletedMs = Milliseconds(window.CaptureBarriersCompletedQpc),
                    ReadbackStartedMs = Milliseconds(provider.ReadbackStartedQpc), ReadbackReturnedMs = Milliseconds(provider.ReadbackReturnedQpc),
                    VerificationCompletedMs = Milliseconds(provider.VerificationCompletedQpc),
                    FirstBoundSurfaceRenderMs = Milliseconds(overlay.FirstBoundSurfaceRenderQpc), ContentRenderedMs = Milliseconds(contentRenderedQpc),
                    ApplicationIdleMs = Milliseconds(applicationIdleQpc), FlushStartedMs = Milliseconds(flushStartedQpc), FlushCompletedMs = Milliseconds(flushCompletedQpc),
                    QuickEditorPreparationStartedMs = Milliseconds(window.QuickEditorPreparationStartedQpc),
                    QuickEditorPreparationCompletedMs = Milliseconds(window.QuickEditorPreparationCompletedQpc),
                    Preparation = window.CapturePreparationDiagnostics, Overlay = overlay.StartupDiagnostics,
                    overlay.FirstBoundSurfaceRenderQpc, Gen0Collections = gen0Delta, Gen1Collections = gen1Delta, Gen2Collections = gen2Delta,
                    AllocatedBytes = allocatedDelta
                }));
                hidden &= !window.IsVisible && !management.IsVisible;
                nint handle = new WindowInteropHelper(overlay).Handle;
                SendKey(handle, 0x1B);
                await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5));
                restored &= window.IsVisible && window.ActivePageContent.IsVisible && !management.IsVisible;
                preserved &= ReferenceEquals(original, window.Editor);
                released &= !IsWindow(handle); activeOverlay = null;
                if (i is 0 or 10 or 20 or 30) memory.Add(SessionPerformanceProbe.Read(i==0?"afterCold":$"afterWarm{i}"));
                await Task.Delay(30);
            }
            checks["thirty-warm-button-path-samples"] = samples.Count(x => !x.Cold) == 30;
            checks["workbench-and-management-hidden-at-readback"] = provider.AllWindowsHidden;
            checks["workbench-and-management-hidden-at-presentation"] = hidden;
            checks["cancel-restores-workbench-page"] = restored;
            checks["cancel-preserves-original-editor"] = preserved;
            checks["canceled-overlay-handles-released"] = released;

            stage = "confirm-selection";
            var acceptedOverlay = await BeginAsync(); nint acceptedHandle = new WindowInteropHelper(acceptedOverlay).Handle;
            // Outside the 30-sample timing loop, also exercise the delayed prepared
            // handoff and record its actual work rather than only the fallback path.
            await UntilAsync(() => window.QuickEditorPreparationCompletedQpc != 0);
            var preparedEditor = window.OwnedWindows.OfType<QuickEditWindow>().SingleOrDefault();
            checks["delayed-editor-preparation-stays-hidden-with-one-pixel-seed"] = preparedEditor is not null &&
                !preparedEditor.IsVisible && preparedEditor.Session.Source.Bgra32.Length == 4;
            quickEditorPreparation = new
            {
                durationMs = Stopwatch.GetElapsedTime(window.QuickEditorPreparationStartedQpc, window.QuickEditorPreparationCompletedQpc).TotalMilliseconds,
                startup = preparedEditor?.StartupDiagnostics
            };
            SendKey(acceptedHandle, 0x27);
            await UntilAsync(() => acceptedOverlay.SelectedBounds is { IsEmpty: false });
            var selection = acceptedOverlay.SelectedBounds!.Value;
            SendKey(acceptedHandle, 0x0D); activeOverlay = null;
            // Confirming the selection now opens the inline editor on the same frozen pixels.
            var inline = await UntilInlineEditorAsync();
            checks["confirmed-selection-opens-inline-editor"] = inline is not null;
            checks["inline-editor-keeps-the-selected-size"] = inline is not null &&
                inline.Session.Selection.Width == selection.Width && inline.Session.Selection.Height == selection.Height;
            checks["inline-flow-keeps-the-workbench-document"] = ReferenceEquals(original, window.Editor);
            if (inline is not null)
            {
                SendKey(new WindowInteropHelper(inline).Handle, 0x1B);
                await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5));
            }
            checks["inline-cancel-restores-windows-and-releases-overlay"] = window.IsVisible && window.ActivePageContent.IsVisible && !management.IsVisible && !IsWindow(acceptedHandle);

            stage = "failure-and-retry"; object acceptedEditor = window.Editor!; provider.FailNext = true;
            Click(window, "区域 / 窗口截图"); await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5));
            checks["capture-failure-preserves-editor-and-restores-windows"] = ReferenceEquals(acceptedEditor, window.Editor) && window.IsVisible && window.ActivePageContent.IsVisible && !management.IsVisible;
            checks["capture-failure-shows-feedback"] = Field<TextBlock>(window, "status").Text.Contains("原图片保留");
            var retry = await BeginAsync(); nint retryHandle = new WindowInteropHelper(retry).Handle;
            SendKey(retryHandle, 0x1B); await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5)); activeOverlay = null;
            checks["failure-allows-new-capture-and-cancel"] = ReferenceEquals(acceptedEditor, window.Editor) && window.IsVisible && window.ActivePageContent.IsVisible && !management.IsVisible && !IsWindow(retryHandle);
            stage = "other-capture-entry-points";
            foreach (string label in new[] { "屏幕取色", "长截图…", "录制区域…", "录制窗口…" })
            {
                var other = await BeginAsync(label); nint otherHandle = new WindowInteropHelper(other).Handle;
                bool windowsHidden = !window.IsVisible && !management.IsVisible;
                SendKey(otherHandle, 0x1B); await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5)); activeOverlay = null;
                checks[label + "-cancel-restores-windows-and-editor"] = windowsHidden && window.IsVisible && window.ActivePageContent.IsVisible && !management.IsVisible &&
                    ReferenceEquals(acceptedEditor, window.Editor) && !IsWindow(otherHandle);
            }
            checks["workbench-and-management-hidden-at-readback"] = provider.AllWindowsHidden;
            checks["all-readbacks-use-verified-owned-fixture"] = provider.VerifiedFrames == 37;
            stage = "cleanup";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        finally
        {
            observeLoaded = null; activeOverlay?.Close();
            await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5));
            nint workbenchHandle = new WindowInteropHelper(window).Handle;
            nint fixtureHandle = new WindowInteropHelper(fixture).Handle;
            await window.CloseSessionAsync(); fixture.Close();
            checks["workbench-and-tool-handles-released"] = !IsWindow(workbenchHandle) && !IsWindow(fixtureHandle);
        }
        var warm = samples.Where(x => !x.Cold).ToArray();
        double Percentile(Func<Sample, double> value, double percentile) => warm.Length == 0 ? 0 : warm.Select(value).Order().ElementAt((int)Math.Ceiling(warm.Length * percentile) - 1);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow, qpcFrequency = Stopwatch.Frequency, stage, failure, provider.VerifiedFrames, provider.FirstMismatchOffset, provider.AllWindowsHidden, width = bounds.Width, height = bounds.Height, checks,
            warmSamples = warm.Length, triggerToCaptureP95Ms = Percentile(x => x.TriggerToCaptureMs, .95),
            triggerToOverlayP50Ms = Percentile(x => x.TriggerToOverlayMs, .5), triggerToOverlayP95Ms = Percentile(x => x.TriggerToOverlayMs, .95),
            measuredButtonPathWithin200Ms = failure is null && warm.Length == 30 && Percentile(x => x.TriggerToOverlayMs, .95) <= 200,
            samples, quickEditorPreparation, memory, limitations = new[]
            {
                "Real button handler, Workbench/tool hiding, desktop-ready barrier, GDI readback, overlay ContentRendered, ApplicationIdle and DwmFlush; includes full fixture pixel verification overhead.",
                "Probe provider restricts actual GDI capture to the owned monitor fixture; not multi-monitor capture acceptance. Images are not written to disk.",
                "Native keys target only owned overlay HWNDs; no physical input, global hotkey delivery, active recording/scroll suspension or clipboard delivery is measured.",
                "One local Windows session and solid fixture, not a complex desktop, HDR, mixed DPI or current-candidate long soak."
            }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null && checks.Values.All(x => x) ? 0 : 1;
    }

    private sealed class OwnedCapture(PixelRect bounds) : ICaptureProvider
    {
        public Func<bool> WindowsHidden { get; set; } = () => false;
        public Action? Prepare { get; set; }
        public Stopwatch? Elapsed { get; set; }
        public double CapturedMs { get; private set; }
        public long ReadbackStartedQpc { get; private set; }
        public long ReadbackReturnedQpc { get; private set; }
        public long VerificationCompletedQpc { get; private set; }
        public bool AllWindowsHidden { get; private set; } = true;
        public bool FailNext { get; set; }
        public int VerifiedFrames { get; private set; }
        public int? FirstMismatchOffset { get; private set; }
        public async Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            AllWindowsHidden &= WindowsHidden();
            if (FailNext) { FailNext = false; throw new IOException("OWNED_CAPTURE_FAILURE"); }
            Prepare?.Invoke();
            ReadbackStartedQpc = Stopwatch.GetTimestamp();
            var frame = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(bounds), cancellationToken);
            ReadbackReturnedQpc = Stopwatch.GetTimestamp();
            CapturedMs = Elapsed?.Elapsed.TotalMilliseconds ?? 0;
            for (int i = 0; i < frame.Bgra32.Length; i += 4)
                if (frame.Bgra32[i] != 172 || frame.Bgra32[i + 1] != 104 || frame.Bgra32[i + 2] != 36 || frame.Bgra32[i + 3] != 255)
                    { FirstMismatchOffset = i; throw new InvalidOperationException("CAPTURE_PATH_FIXTURE_OCCLUDED"); }
            VerificationCompletedQpc = Stopwatch.GetTimestamp();
            VerifiedFrames++; return frame;
        }
    }
    private sealed record Sample(int Index, bool Cold, double TriggerToCaptureMs, double TriggerToOverlayMs, object Timing);
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static void Click(DependencyObject root, string label) => Descendants<Button>(root).Single(b => Equals(b.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static async Task<QuickEditWindow?> UntilInlineEditorAsync()
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            var editor = Application.Current.Windows.OfType<QuickEditWindow>().FirstOrDefault(window => window.IsVisible);
            if (editor is not null) return editor;
            await Task.Delay(50);
        }
        return null;
    }
    private static async Task UntilAsync(Func<bool> ready)
    {
        var timeout = Stopwatch.StartNew();
        while (!ready()) { if (timeout.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(); await Task.Delay(10); }
    }
    private static void SendKey(nint target, int key)
    {
        if (!PostMessage(target, 0x0100, key, 1) || !PostMessage(target, 0x0101, key, unchecked((nint)0xC0000001)))
            throw new InvalidOperationException("CAPTURE_PATH_NATIVE_KEY");
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out Rect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, int message, nint wParam, nint lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}


