using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

/// <summary>Production workbench with isolated storage and observation-only manual acceptance logging.</summary>
internal static class ManualFeatureProbe
{
    internal static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("MANUAL_FEATURE_EVIDENCE_EXISTS");
        Directory.CreateDirectory(directory);
        string data = Path.Combine(directory, "local-data"), fixturePath = Path.Combine(directory, "fixture.png");
        string exports = Path.Combine(directory, "exports"); Directory.CreateDirectory(exports);
        var config = new AppSettings
        {
            CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = 0x77,
            PinRecoverHotkeyEnabled = true, PinRecoverModifiers = 7, PinRecoverKey = 0x78,
            PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
            HistoryEnabled = true, SourceAppEnabled = false, RestorePins = false, StartupEnabled = false
        };
        new AppSettingsStore(Path.Combine(data, "config.json")).Save(config);
        SaveFixture(fixturePath);
        var elapsed = Stopwatch.StartNew(); DateTimeOffset started = DateTimeOffset.UtcNow;
        using var events = new StreamWriter(new FileStream(Path.Combine(directory, "events.jsonl"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        var window = new WorkbenchWindow(false, data);
        // Read the production registrations and subscribe to their real notifications;
        // never register a probe-owned replacement or invoke the feature handlers.
        var captureHotkey = ReadField<HotkeyService>(window, "hotkeys");
        var recoverHotkey = ReadField<HotkeyService>(window, "recoverHotkeys");
        var status = ReadField<TextBlock>(window, "status");
        bool hotkeysReady = captureHotkey.Current == new Hotkey(7, 0x77) && recoverHotkey.Current == new Hotkey(7, 0x78);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long sequence = 0; int capturePresses = 0, recoverPresses = 0, inputEvents = 0, stateChanges = 0, historyChanges = 0;
        string? failure = null, lastState = null, lastHistory = null;
        string reason = "window-closed"; bool isClosed = false, ending = false, observing = false, forcedShutdown = false;
        double lastHistoryAt = -1, endingAt = 0;
        object? finalState = null; object[] finalHistory = [];
        BitmapSource? observedOriginal = null; string? originalHash = null;
        var taskbarBridge = new List<object>();
        var bridgedWindows = new HashSet<Window>();

        void Write(string kind, object value)
        {
            if (failure is not null) return;
            try
            {
                if (++sequence > 100_000) { failure = "MANUAL_FEATURE_EVENT_LIMIT"; return; }
                events.WriteLine(JsonSerializer.Serialize(new { sequence, utc = DateTimeOffset.UtcNow,
                    elapsedMs = elapsed.Elapsed.TotalMilliseconds, kind, value }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        }

        void ObserveInput(object sender, ProcessInputEventArgs args)
        {
            var input = args.StagingItem.Input; string route = input.RoutedEvent?.Name ?? "";
            if (input is KeyEventArgs key && route is "PreviewKeyDown" or "PreviewKeyUp")
            {
                inputEvents++; Write("key", new { route, key = key.Key.ToString(), ime = key.ImeProcessedKey.ToString(),
                    modifiers = Keyboard.Modifiers.ToString(), key.IsRepeat, key.Timestamp, source = SourceName(key.OriginalSource) });
            }
            else if (input is MouseWheelEventArgs wheel && route == "PreviewMouseWheel")
            {
                inputEvents++; Write("wheel", new { route, wheel.Delta, modifiers = Keyboard.Modifiers.ToString(),
                    wheel.Timestamp, source = SourceName(wheel.OriginalSource) });
            }
            else if (input is MouseButtonEventArgs mouse && route is "PreviewMouseDown" or "PreviewMouseUp")
            {
                inputEvents++; Write("mouse-button", new { route, button = mouse.ChangedButton.ToString(), mouse.ClickCount,
                    modifiers = Keyboard.Modifiers.ToString(), mouse.Timestamp, source = SourceName(mouse.OriginalSource) });
            }
        }
        void CapturePressed(object? sender, EventArgs args) { capturePresses++; Write("global-hotkey", new { action = "capture", capturePresses }); }
        void RecoverPressed(object? sender, EventArgs args) { recoverPresses++; Write("global-hotkey", new { action = "recover-pins", recoverPresses }); }

        void ObserveState()
        {
            if (isClosed) return;
            if (!ending)
            {
                foreach (Window candidate in Application.Current.Windows.Cast<Window>().ToArray())
                {
                    if (ReferenceEquals(candidate, window) || !candidate.IsVisible || candidate.ShowInTaskbar ||
                        bridgedWindows.Contains(candidate)) continue;
                    var pin = candidate as SnapFusion.Pin.Windows.PinWindow;
                    // A pin menu has a separate keyboard host. Do not hide/show its
                    // host or bridge a pin while a menu or wheel update is pending.
                    if (pin is not null && (pin.ContextMenu?.IsOpen == true || pin.IsWheelZoomPending)) continue;
                    bool owned = false;
                    for (Window? owner = candidate.Owner; owner is not null; owner = owner.Owner)
                        if (ReferenceEquals(owner, window)) { owned = true; break; }
                    if (!owned && pin is null && candidate is not (CaptureOverlayWindow or QuickEditWindow or CaptureCountdownWindow)) continue;
                    // Diagnostic addressing bridge only: expose an already visible
                    // owned surface to the computer-use window list. Never Show(),
                    // activate, focus, simulate input or invoke the feature itself.
                    long previousHandle = new WindowInteropHelper(candidate).Handle.ToInt64();
                    var previousPin = pin?.GetSnapshot();
                    long previousStyles = GetWindowLongPtr((nint)previousHandle, -20).ToInt64();
                    candidate.ShowInTaskbar = true; bridgedWindows.Add(candidate);
                    long handle = new WindowInteropHelper(candidate).Handle.ToInt64();
                    var currentPin = pin?.GetSnapshot();
                    long currentStyles = GetWindowLongPtr((nint)handle, -20).ToInt64();
                    // WPF 10 keeps the existing HWND and toggles APPWINDOW/hidden
                    // owner. A native-style or pin-state change invalidates this run;
                    // never silently repair it and report a production acceptance.
                    bool pinPreserved = pin is null || (previousHandle == handle && pin.WindowHandle == (nint)handle &&
                        (previousStyles & ~0x00040000L) == (currentStyles & ~0x00040000L) &&
                        JsonSerializer.Serialize(previousPin) == JsonSerializer.Serialize(currentPin));
                    var exposure = new
                    {
                        type = candidate.GetType().Name, candidate.Title, previousHandle,
                        handle, candidate.IsVisible, candidate.ShowInTaskbar,
                        previousStyles, currentStyles, previousPin, currentPin, pinPreserved
                    };
                    taskbarBridge.Add(exposure); Write("visible-window-taskbar-bridge", exposure);
                    if (!pinPreserved) { failure = "MANUAL_FEATURE_PIN_BRIDGE_CHANGED_STATE"; break; }
                }
            }
            var editor = window.Editor;
            if (editor is not null && !ReferenceEquals(observedOriginal, editor.Original))
            {
                observedOriginal = editor.Original;
                originalHash = Convert.ToHexString(SHA256.HashData(ImageTransfer.EncodePng(observedOriginal)));
            }
            string? document = editor?.Document.ToJson();
            var state = new
            {
                page = window.CurrentPage.ToString(), window.IsVisible, status = status.Text,
                image = editor is null ? null : new
                {
                    editor.Document.ImageWidth, editor.Document.ImageHeight, editor.Document.OutputWidth, editor.Document.OutputHeight,
                    items = editor.Document.Items.Count, editor.Document.HasEdits, editor.HasPendingEdits,
                    documentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document!))), originalHash,
                    document = JsonSerializer.Deserialize<JsonElement>(document!)
                },
                pins = window.Pins.Windows.Select(pin => new { state = pin.GetSnapshot(),
                    menuOpen = pin.ContextMenu?.IsOpen == true, handle = new WindowInteropHelper(pin).Handle.ToInt64() }).ToArray(),
                windows = Application.Current.Windows.Cast<Window>().Select(item => new
                { type = item.GetType().Name, item.Title, item.IsVisible, item.IsActive, handle = new WindowInteropHelper(item).Handle.ToInt64() }).ToArray(),
                captureBinding = captureHotkey.Current, recoverBinding = recoverHotkey.Current
            };
            finalState = state; string json = JsonSerializer.Serialize(state);
            if (json != lastState) { lastState = json; stateChanges++; Write("state", state); }
        }

        async Task ObserveHistoryAsync()
        {
            if (isClosed || window.PersistenceReady.IsCompletedSuccessfully != true) return;
            try
            {
                var entries = await window.History.ReadAsync(repository => repository.List(200, includeRemoved: true).ToArray());
                finalHistory = entries.Select(entry => (object)new
                { entry.Id, entry.Width, entry.Height, entry.HasEditableData, entry.Sha256, entry.RemovedAtUtc, entry.Favorite, entry.SourceKind }).ToArray();
                string json = JsonSerializer.Serialize(finalHistory);
                if (json != lastHistory) { lastHistory = json; historyChanges++; Write("history", finalHistory); }
            }
            catch (ObjectDisposedException) when (ending || isClosed) { }
        }

        void WriteReport()
        {
            File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
            {
                started, finished = DateTimeOffset.UtcNow, elapsedSeconds = elapsed.Elapsed.TotalSeconds, reason, failure,
                hotkeysReady, capturePresses, recoverPresses, inputEvents, stateChanges, historyChanges, finalState, finalHistory, taskbarBridge,
                cleanup = new { closed = isClosed, forcedShutdown, sessionMarkerRemoved = !File.Exists(Path.Combine(data, "session.running")) },
                requiresManualReview = true,
                scope = "Production workbench with fresh isolated configuration/history/pins. Generated fixture is opened and exported only by the operator. Observes actual WPF input, production hotkey notifications, page/pin/editor state and history metadata. Already visible capture/owned dialogs and idle pins are exposed in the taskbar solely for computer-use addressing. Pin HWND, native styles other than APPWINDOW and complete PinSnapshot must remain unchanged. Hidden windows and pin menu keyboard hosts are not exposed or activated. No synthetic clicks, key injection, clipboard access, feature invocations or user-profile reads. STOP/timeout requests cleanup; forced shutdown is recorded as incomplete cleanup, never a passing acceptance."
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        async Task FinishAsync(string requestedReason)
        {
            if (ending || isClosed) return;
            ending = true; reason = requestedReason; endingAt = elapsed.Elapsed.TotalSeconds;
            timer.Stop(); watchdog.Start(); ObserveState(); await ObserveHistoryAsync();
            Write("cleanup-request", new { reason });
            // This is lifecycle cleanup only. Production unsaved-change prompts remain
            // real; no dialog button or capture/pin/history operation is synthesized.
            await window.CloseSessionAsync();
        }
        watchdog.Tick += (_, _) =>
        {
            if (isClosed || elapsed.Elapsed.TotalSeconds - endingAt < 10) return;
            forcedShutdown = true; failure ??= "MANUAL_FEATURE_CLEANUP_NOT_COMPLETED";
            WriteReport(); watchdog.Stop(); Application.Current.Shutdown(2);
        };
        timer.Tick += async (_, _) =>
        {
            if (observing || ending || isClosed) return;
            observing = true;
            try
            {
                ObserveState();
                if (failure is not null) await FinishAsync("evidence-error");
                else if (File.Exists(Path.Combine(directory, "STOP"))) await FinishAsync("stop-file");
                else if (elapsed.Elapsed >= TimeSpan.FromSeconds(1200)) await FinishAsync("1200-second-timeout");
                else if (elapsed.Elapsed.TotalSeconds - lastHistoryAt >= 1)
                { lastHistoryAt = elapsed.Elapsed.TotalSeconds; await ObserveHistoryAsync(); }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { failure ??= error.GetType().Name + ":" + error.HResult.ToString("X8"); await FinishAsync("observer-error"); }
            finally { observing = false; }
        };
        window.Closing += (_, _) => { ObserveState(); Write("window-closing", new { status = status.Text }); };
        window.Closed += (_, _) => { isClosed = true; timer.Stop(); watchdog.Stop(); closed.TrySetResult(); };
        captureHotkey.Pressed += CapturePressed; recoverHotkey.Pressed += RecoverPressed;
        InputManager.Current.PreProcessInput += ObserveInput;
        try
        {
            window.Show(); await window.PersistenceReady; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ObserveState(); await ObserveHistoryAsync(); timer.Start();
            await File.WriteAllTextAsync(Path.Combine(directory, "ready.json"), JsonSerializer.Serialize(new
            {
                processId = Environment.ProcessId, handle = new WindowInteropHelper(window).Handle.ToInt64(), fixturePath,
                fixtureSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(fixturePath))),
                exports, data, hotkeysReady, captureHotkey = "Ctrl+Alt+Shift+F8", recoverHotkey = "Ctrl+Alt+Shift+F9",
                stopFile = Path.Combine(directory, "STOP"), timeoutSeconds = 1200,
                instructions = "Use only generated fixture.png and exports directory. Capture hotkey test: cancel with Esc. Open/import/pin/save/history operations must be performed manually. Do not enable Windows startup or use clipboard commands. If hotkeysReady is false, this attempt does not validate hotkeys; no fallback was registered."
            }, new JsonSerializerOptions { WriteIndented = true }));
            await closed.Task;
        }
        finally
        {
            timer.Stop(); watchdog.Stop(); InputManager.Current.PreProcessInput -= ObserveInput;
            captureHotkey.Pressed -= CapturePressed; recoverHotkey.Pressed -= RecoverPressed;
        }
        if (!forcedShutdown) WriteReport();
        return failure is null ? 0 : 1;
    }

    private static T ReadField<T>(WorkbenchWindow window, string name) =>
        (T)(typeof(WorkbenchWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window)
            ?? throw new InvalidOperationException("MANUAL_FEATURE_FIELD_" + name));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    private static string SourceName(object? source) => source switch
    {
        FrameworkElement element => element.GetType().Name + ":" + System.Windows.Automation.AutomationProperties.GetName(element),
        null => "none", _ => source.GetType().Name
    };

    private static void SaveFixture(string path)
    {
        const int width = 640, height = 360; byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int p = (y * width + x) * 4;
            pixels[p] = (byte)(40 + x * 160 / width); pixels[p + 1] = (byte)(50 + y * 150 / height);
            pixels[p + 2] = (byte)(((x / 40 + y / 40) % 2 == 0) ? 210 : 100); pixels[p + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze(); File.WriteAllBytes(path, ImageTransfer.EncodePng(image));
    }
}
