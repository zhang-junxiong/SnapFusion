using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

/// <summary>Opt-in, owned-scene UX evidence. Never writes the clipboard or sends input to another process.</summary>
public static class InlineUxProbe
{
    // These entry points run alone in a diagnostic App process on its one UI dispatcher.
    // Every native target uses the same pointer ownership/restoration guard.
    private static OwnedPointer? activePointer;

    public static async Task<int> RunAsync(string directory, bool measureOnly = false)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("INLINE_UX_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(105));
        var checks = new Dictionary<string, bool>();
        var shots = new List<object>();
        int numberedShots = 0;
        var shotKeys = new HashSet<string>();
        var samples = new List<LatencySample>();
        var nativeDiagnostics = new List<object>();
        string stage = "startup";
        string? failure = null;
        string? failureStack = null;
        using var pointer = new OwnedPointer();
        activePointer = pointer;
        Window? scene = null;
        WorkbenchWindow? workbench = null;
        QuickEditWindow? customQuick = null;
        Task? capture = null;
        var display = new DisplayGeometryService().GetDisplays().Single(item => item.IsPrimary);
        PixelRect sceneBounds = display.Bounds;
        BitmapSource sourceImage = Pattern(sceneBounds.Width, sceneBounds.Height);
        byte[] pixels = new byte[sourceImage.PixelWidth * sourceImage.PixelHeight * 4];
        new FormatConvertedBitmap(sourceImage, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, sourceImage.PixelWidth * 4, 0);
        var source = new CaptureFrame(sceneBounds.Origin, sceneBounds.Width, sceneBounds.Height, sceneBounds.Width * 4, pixels);
        var provider = new OwnedCaptureProvider(source);
        var roi = new PixelRect(sceneBounds.X + 160, sceneBounds.Y + 120,
            Math.Min(1280, sceneBounds.Width - 320), Math.Min(720, sceneBounds.Height - 500));
        void Check(string name, bool passed)
        {
            checks[name] = passed;
            if (!passed) throw new InvalidOperationException(name);
        }
        try
        {
            Check("owned-scene-has-room", roi.Width >= 640 && roi.Height >= 360);
            scene = new Window
            {
                Title = "SnapFusion generated UX scene", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                Content = new Image { Source = sourceImage, Stretch = Stretch.Fill }, Background = Brushes.White
            };
            scene.Show(); Place(scene, sceneBounds); await PresentAsync();
            foreach (string theme in measureOnly ? new[] { "Light" } : new[] { "Light", "Dark" })
            {
                stage = theme + ":workbench";
                string data = Path.Combine(directory, theme, "local-data");
                new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
                {
                    CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false,
                    PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false,
                    HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false, Theme = theme
                });
                workbench = new WorkbenchWindow(false, data, provider) { Topmost = true };
                workbench.Show(); await workbench.PersistenceReady; await PresentAsync();
                if (measureOnly)
                {
                    workbench.Hide(); BringToFront(scene);
                    for (int index = 0; index < 36; index++)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        string phase = index == 0 ? "cold" : index <= 5 ? "warmup" : "measured";
                        stage = $"{theme}:latency:{phase}:{index}";
                        (QuickEditWindow quick, Task pending, LatencySample sample) = await OpenFromDragAsync(workbench,
                            scene, provider, roi, pointer, phase, index, timeout.Token, observe: nativeDiagnostics.Add);
                        capture = pending;
                        samples.Add(sample);
                        quick.CancelSession(); await quick.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                        await capture.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token); capture = null;
                        Check($"sample-{index:D2}-closed", !quick.IsVisible && quick.Session.State == CaptureSessionState.Closed);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    }
                    double[] measured = samples.Where(item => item.Phase == "measured").Select(item => item.ReleaseToToolClickMs).Order().ToArray();
                    Check("thirty-warm-samples", measured.Length == 30);
                    Check("release-to-interactive-warm-p95-at-most-100ms", Percentile(measured, .95) <= 100);
                }
                else
                {
                    await ShotAsync(workbench, "empty-workbench", theme);
                    stage = theme + ":settings";
                    await CaptureSettingsAsync(workbench, theme);
                    stage = theme + ":recording";
                    workbench.NavigateTo(WorkbenchPage.Recording); await PresentAsync();
                    await ShotAsync(workbench, "recording-page", theme);
                    stage = theme + ":updates";
                    workbench.NavigateTo(WorkbenchPage.Updates); await PresentAsync();
                    await ShotAsync(workbench, "updates-page", theme);
                    workbench.NavigateTo(WorkbenchPage.Home); await PresentAsync();
                    stage = theme + ":selection-to-quick";
                    workbench.Hide(); BringToFront(scene);
                    (QuickEditWindow quick, Task pending, _) = await OpenFromDragAsync(workbench, scene,
                        provider, roi, pointer, "visual", 0, timeout.Token,
                        overlay => ShotAsync(overlay, "selection-drag-before-release", theme), nativeDiagnostics.Add,
                        async editor =>
                        {
                            Check(theme + "-move-selected-by-default",
                                AutomationProperties.GetItemStatus(QuickButton(editor, "选择/移动")) == "已选择");
                            await ShotAsync(editor, "selection-ready", theme);
                        });
                    capture = pending;
                    await ClickAsync(quick, QuickButton(quick, "矩形"), timeout.Token);
                    var customColor = QuickButton(quick, "自定义颜色");
                    var color = Descendants<TextBox>(quick).Single(item => AutomationProperties.GetName(item) == "颜色值");
                    Check(theme + "-custom-color-collapsed-by-default", !color.IsVisible);
                    await ClickAsync(quick, customColor, timeout.Token);
                    quick.UpdateLayout();
                    var host = (ScrollViewer)color.Template.FindName("PART_ContentHost", color);
                    Point origin = host.TranslatePoint(new Point(), color);
                    Rect firstDigit = color.GetRectFromCharacterIndex(0, false);
                    Rect lastDigit = color.GetRectFromCharacterIndex(color.Text.Length - 1, true);
                    Check(theme + "-opened-custom-color-shows-complete-hex-value", color.IsVisible && color.Text.Length == 7 &&
                        !firstDigit.IsEmpty && !lastDigit.IsEmpty && firstDigit.Left >= origin.X &&
                        lastDigit.Right <= origin.X + host.ViewportWidth && host.HorizontalOffset == 0);
                    await ClickAsync(quick, customColor, timeout.Token);
                    stage = theme + ":rectangle";
                    await DragImageAsync(quick, new(120, 100), new(500, 300), timeout.Token);
                    await quick.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                    await ClickAsync(quick, QuickButton(quick, "选择/移动"), timeout.Token);
                    await ClickPointAsync(quick, ImagePoint(quick, 120, 150), timeout.Token);
                    Check(theme + "-rectangle-selected", quick.Selected?.Kind == AnnotationKind.Rectangle);
                    await ShotAsync(quick, "rectangle-selected", theme);
                    stage = theme + ":inline-text";
                    await ClickAsync(quick, QuickButton(quick, "文字"), timeout.Token);
                    await ClickPointAsync(quick, ImagePoint(quick, 190, 360), timeout.Token);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    TextBox text = Descendants<TextBox>(quick).Single(item => item.IsKeyboardFocused);
                    foreach (char character in "SnapFusion R T M - 原位文字") SendMessage(Handle(quick), 0x0102, character, 1);
                    Check(theme + "-native-text-input", text.Text.Contains("原位文字", StringComparison.Ordinal));
                    await ShotAsync(quick, "inline-text", theme, "WM_CHAR input; not an IME composition claim.");
                    SendKey(quick, 0x0D); await quick.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                    Check(theme + "-text-committed", quick.Session.Document.Items.Any(item => item.Kind == AnnotationKind.Text));
                    stage = theme + ":mosaic-pending";
                    var slot = (SemaphoreSlim)typeof(AnnotationRenderService).Assembly.GetType("SnapFusion.Editor.AnnotationRenderThread")!
                        .GetField("RasterSlot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                    await slot.WaitAsync(timeout.Token);
                    try
                    {
                        await ClickAsync(quick, QuickButton(quick, "马赛克"), timeout.Token);
                        await DragImageAsync(quick, new(80, 80), new(560, 420), timeout.Token);
                        Check(theme + "-pending-privacy-hides-old-image", quick.IsPreviewPending && Descendants<Image>(quick).Single().Source is null);
                        await ShotAsync(quick, "mosaic-pending", theme, "The shared raster slot is deliberately held only for this screenshot; not a performance sample.");
                    }
                    finally { slot.Release(); }
                    await quick.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                    await ShotAsync(quick, "mosaic-complete", theme);
                    stage = theme + ":advanced-editor";
                    await ClickAsync(quick, QuickButton(quick, "高级编辑"), timeout.Token);
                    await capture.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token); capture = null;
                    Check(theme + "-advanced-keeps-document", ReferenceEquals(workbench.Editor?.Document, quick.Session.Document));
                    BringToFront(workbench); await ShotAsync(workbench, "full-editor", theme);
                    await workbench.SaveCurrentAsync(async (image, token) =>
                    {
                        await ImageTransfer.SaveAsync(image, Path.Combine(directory, theme, "composed-output.png"), token); return true;
                    });
                    workbench.Hide(); BringToFront(scene);

                    // Exercise the real save service and atomic writer against a genuinely locked owned file.
                    // Only the chooser callback is supplied; no native save-dialog interaction is claimed.
                    string lockedPath = Path.Combine(directory, theme, "locked-output.png");
                    stage = theme + ":save-failure";
                    byte[] sentinel = [1, 3, 5, 7]; File.WriteAllBytes(lockedPath, sentinel);
                    var session = new CaptureSession(source, roi);
                    customQuick = new QuickEditWindow(session, workbench.CreateQuickEditServices(session, () => customQuick,
                        chooseFile: _ => lockedPath)) { Owner = workbench };
                    Task<InlineEditOutcome> saving = customQuick.RunAsync(timeout.Token);
                    await ReadyQuickAsync(customQuick, timeout.Token);
                    await ClickAsync(customQuick, QuickButton(customQuick, "矩形"), timeout.Token);
                    await DragImageAsync(customQuick, new(100, 90), new(450, 280), timeout.Token);
                    Check(theme + "-edit-before-save", session.Document.Items.Count == 1 &&
                        session.Document.Items[0].Kind == AnnotationKind.Rectangle);
                    using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        await ClickAsync(customQuick, QuickButton(customQuick, "保存…"), timeout.Token);
                        await UntilAsync(() => !customQuick.IsOutputPending, timeout.Token);
                        Check(theme + "-save-failure-preserves-edit", customQuick.IsVisible && session.Document.Items.Count == 1 &&
                            Descendants<TextBlock>(customQuick).Any(item => item.Text.Contains("操作失败", StringComparison.Ordinal)));
                        await ShotAsync(customQuick, "save-failed", theme, "Real writer failure on an exclusively locked owned file; chooser path supplied by the probe.");
                    }
                    Check(theme + "-failed-save-keeps-old-file", File.ReadAllBytes(lockedPath).SequenceEqual(sentinel));
                    await ClickAsync(customQuick, QuickButton(customQuick, "保存…"), timeout.Token);
                    Check(theme + "-save-retry-succeeds", (await saving.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token)).Kind == InlineEditOutcomeKind.Saved);
                    await customQuick.CleanupTask; customQuick = null;

                    var small = new PixelRect(sceneBounds.X + 5, sceneBounds.Y + 5, 24, 18);
                    stage = theme + ":small-edge-selection";
                    (quick, pending, _) = await OpenFromDragAsync(workbench, scene, provider, small, pointer, "visual-small", 1, timeout.Token, observe: nativeDiagnostics.Add);
                    capture = pending;
                    Check(theme + "-small-roi-is-exact", quick.Session.Selection == small);
                    Check(theme + "-small-toolbar-within-workarea", display.WorkingArea.Contains(quick.ToolbarBounds));
                    await ShotAsync(quick, "small-edge-selection", theme);
                    quick.CancelSession(); await quick.CleanupTask;
                    await capture.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token); capture = null;

                    stage = theme + ":range-expansion-pending";
                    int rangeCaptureCalls = provider.Calls;
                    (quick, pending, _) = await OpenFromDragAsync(workbench, scene, provider, roi, pointer,
                        "visual-range-expansion", 2, timeout.Token, observe: nativeDiagnostics.Add);
                    capture = pending;
                    await ClickAsync(quick, QuickButton(quick, "调整范围"), timeout.Token);
                    Point corner = await NativeTargetAsync(quick, () => ImagePoint(quick, 1, 1), timeout.Token);
                    SendMouse(quick, 0x0200, corner, 0); SendMouse(quick, 0x0201, corner, 1);
                    Check(theme + "-range-drag-owns-native-capture", quick.IsMouseCaptured && GetCapture() == Handle(quick));
                    PixelPoint expandedOrigin = new(roi.X - 64, roi.Y - 48);
                    var expandedBounds = new PixelRect(expandedOrigin.X, expandedOrigin.Y, roi.Width + 64, roi.Height + 48);
                    Check(theme + "-expanded-range-within-frozen-scene", source.Bounds.Contains(expandedBounds));
                    // Deliver the first out-of-selection move only to the HWND which already owns
                    // mouse capture. Never move the physical pointer onto an external window.
                    SendMouse(quick, 0x0200, quick.PointFromScreen(new(expandedOrigin.X, expandedOrigin.Y)), 1);
                    await UntilAsync(() => GetAncestor(WindowFromPoint(new(expandedOrigin.X, expandedOrigin.Y)), 2) == Handle(quick), timeout.Token);
                    await pointer.MoveAsync(expandedOrigin, Handle(quick), timeout.Token);
                    SendMouse(quick, 0x0200, quick.PointFromScreen(new(expandedOrigin.X, expandedOrigin.Y)), 1);
                    var pendingPixels = await ShotAsync(quick, "range-expansion-pending", theme,
                        "During the drag, the added area must show the original frozen pixels, with no placeholder or background bleed.");
                    PixelPoint expansionPixel = new(expandedOrigin.X + 16, expandedOrigin.Y + 16);
                    PixelPoint[] added = [expansionPixel, new(roi.X - 24, roi.Y + 80), new(roi.X + 80, roi.Y - 24)];
                    Check(theme + "-pending-expansion-shows-frozen-pixels", added.All(point =>
                        !roi.Contains(point) && pendingPixels.GetPixel(point) == source.GetPixel(point)));
                    Check(theme + "-pending-expansion-does-not-commit", quick.Session.Selection == roi && quick.Session.OutputBounds == roi && quick.Session.Revision == 0);
                    Check(theme + "-pending-expansion-keeps-capture", quick.IsMouseCaptured && GetCapture() == Handle(quick));
                    stage = theme + ":range-expansion-complete";
                    SendMouse(quick, 0x0202, quick.PointFromScreen(new(expandedOrigin.X, expandedOrigin.Y)), 0);
                    var expandedPixels = await ShotAsync(quick, "range-expansion-complete", theme,
                        "Committed range uses the original generated frozen frame; one range undo entry and no second provider capture.");
                    Check(theme + "-expanded-range-is-exact", quick.Session.OutputBounds == expandedBounds);
                    Check(theme + "-expanded-native-pixel-matches-frozen-source", expandedPixels.GetPixel(expansionPixel) == source.GetPixel(expansionPixel));
                    Check(theme + "-expanded-range-reuses-single-capture", provider.Calls == rangeCaptureCalls + 1);
                    quick.Session.Document.Undo();
                    Check(theme + "-expanded-range-is-one-undo", quick.Session.OutputBounds == roi && !quick.Session.Document.CanUndo);
                    quick.CancelSession(); await quick.CleanupTask;
                    await capture.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token); capture = null;
                    string[] required = ["empty-workbench", "selection-ready", "rectangle-selected", "mosaic-pending",
                        "inline-text", "save-failed", "small-edge-selection", "full-editor", "settings"];
                    Check(theme + "-all-nine-states", required.All(state => shotKeys.Contains(theme + "/" + state)));
                }
                await workbench.CloseSessionAsync(); workbench = null;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { failure = error.GetType().Name + ": " + error.Message; failureStack = error.ToString(); }
        finally
        {
            foreach (var quick in Application.Current.Windows.OfType<QuickEditWindow>().ToArray()) quick.CancelSession();
            foreach (var overlay in Application.Current.Windows.OfType<CaptureOverlayWindow>().ToArray()) overlay.Close();
            if (customQuick is not null) await customQuick.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            if (capture is not null) { try { await capture.WaitAsync(TimeSpan.FromSeconds(5)); } catch { } }
            if (workbench is not null)
            {
                // An owned document may have reached the editor immediately before a failed assertion.
                // Save that generated artifact through the real output path before the ordinary exit gate.
                if (workbench.Editor is not null)
                    await workbench.SaveCurrentAsync(async (image, token) =>
                    { await ImageTransfer.SaveAsync(image, Path.Combine(directory, "cleanup-owned-output.png"), token); return true; });
                await workbench.CloseSessionAsync();
            }
            scene?.Close();
            activePointer = null;
        }
        double[] timings = samples.Where(item => item.Phase == "measured").Select(item => item.ReleaseToToolClickMs).Order().ToArray();
        bool passed = failure is null && checks.Count > 0 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            passed, failure, failureStack, stage, mode = measureOnly ? "release-latency" : "nine-states-two-themes", checks, shots, samples, nativeDiagnostics,
            pointerMoves = pointer.Diagnostics,
            cold = samples.FirstOrDefault(item => item.Phase == "cold"),
            p50Ms = timings.Length == 0 ? (double?)null : Percentile(timings, .5),
            p95Ms = timings.Length == 0 ? (double?)null : Percentile(timings, .95), requiredWarmP95Ms = 100,
            timestampUtc = DateTimeOffset.UtcNow, sceneBounds, selectedPixels = roi,
            environment = new { os = Environment.OSVersion.VersionString, processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
                logicalProcessors = Environment.ProcessorCount, framework = RuntimeInformation.FrameworkDescription },
            source = "Generated owned pixels supplied to the normal Workbench CaptureAsync provider boundary; native overlay drag and real QuickEditWindow output services.",
            pixelOracle = "One native screen BitBlt with CAPTUREBLT/NOMIRRORBITMAP into a top-down 32bpp DIB per attempt, synchronized by GdiFlush. Exact RGB at five physical points (including three frozen-image points inset past the selection handles) and an exposed magenta scene point proves that the frozen overlay retired. The predecessor HWND must already be destroyed. Readback QPC includes setup and cleanup inside the original timed interval.",
            measurement = "Start: QPC immediately before owned overlay WM_LBUTTONUP. End: real enabled tool Button.Click after Quick preview completion, native HWND/WPF hit testing AND exact native screen pixels for the frozen ROI, toolbar background and tool glyph. The owned background is changed to magenta after selection freezes and presented before release, so an undrawn Quick cannot pass by exposing the original scene. Includes selection completion, session creation, show, layout and first-frame presentation. One cold, five warm-up, thirty measured samples; nearest-rank P50/P95. This stronger first-frame oracle is additional to prior retained measurements; endpoints and threshold are unchanged.",
            scope = "Real Application theme resources, owned-HWND messages and physical pointer movement limited to the owned scene. GDI screenshots contain only owned windows/generated pixels. No system clipboard, external app input, actual Chinese IME or mixed-monitor claim. Artificial mosaic hold is excluded from timing. Pointer is restored only if the user has not moved it."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;

        async Task<CaptureFrame> ShotAsync(Window window, string state, string theme, string? note = null)
        {
            // State completion and a queued WPF render do not prove that DWM has replaced
            // the old window/placeholder pixels. Keep this evidence-only wait out of the
            // release-to-interactive measurement, whose boundaries remain unchanged.
            if (window is QuickEditWindow previewWindow && state != "mosaic-pending")
            {
                await previewWindow.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                await UntilAsync(() => !previewWindow.IsPreviewPending, timeout.Token);
                Check(theme + ":" + state + "-preview-complete", Descendants<Image>(previewWindow).Single().Source is not null);
            }
            else if (window is WorkbenchWindow { Editor: { } editor })
            {
                await editor.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                await UntilAsync(() => !editor.IsPreviewPending, timeout.Token);
                Check(theme + ":" + state + "-preview-complete", !editor.HasPreviewError);
            }
            await PresentAsync();
            if (window is QuickEditWindow quick)
            {
                if (!quick.IsToolbarWidthConstrained)
                {
                    var firstButton = QuickButton(quick, "选择/移动"); var lastButton = QuickButton(quick, "关闭");
                    var first = firstButton.TranslatePoint(new Point(0, firstButton.ActualHeight / 2), quick);
                    var last = lastButton.TranslatePoint(new Point(0, lastButton.ActualHeight / 2), quick);
                    Check(theme + ":" + state + "-commands-stay-on-one-row", Math.Abs(first.Y - last.Y) < 1);
                }
            }
            var stability = Stopwatch.StartNew();
            var provider = new GdiCaptureProvider();
            CaptureFrame? previous = null;
            CaptureFrame frame;
            int sampledFrames = 0;
            while (true)
            {
                await PresentAsync();
                // The transparent editor covers the virtual desktop. Only this monitor
                // belongs to the generated scene, including pixels outside the selection.
                PixelRect currentBounds = window is QuickEditWindow ? sceneBounds : ContentBounds(window);
                EnsureOwnedSurface(currentBounds);
                frame = await provider.CaptureAsync(new CaptureRequest(currentBounds), timeout.Token);
                sampledFrames++;
                if (previous is not null && previous.Bounds == frame.Bounds &&
                    previous.Bgra32.AsSpan().SequenceEqual(frame.Bgra32)) break;
                if (stability.Elapsed > TimeSpan.FromSeconds(3))
                    throw new TimeoutException($"SCREENSHOT_SURFACE_NOT_STABLE:{theme}:{state}:{sampledFrames}");
                previous = frame;
                await Task.Delay(80, timeout.Token);
            }
            Check(theme + ":" + state + "-native-pixels-stable", true);
            PixelRect bounds = frame.Bounds;
            // Preserve all original 22 evidence filenames; additional range states have
            // descriptive names and do not shift the numbered nine-state sequence.
            string relative = Path.Combine(theme, state.StartsWith("range-expansion-", StringComparison.Ordinal)
                ? state + ".png" : $"{++numberedShots:D2}-{state}.png");
            string path = Path.Combine(directory, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ImageTransfer.Save(ImageTransfer.ToBitmap(frame), path);
            var dpi = VisualTreeHelper.GetDpi(window);
            shots.Add(new { theme, state, file = relative, bounds, dpiX = dpi.PixelsPerInchX, dpiY = dpi.PixelsPerInchY,
                qpc = Stopwatch.GetTimestamp(), note, windowTitle = window.Title, sampledFrames, stableAfterMs = stability.Elapsed.TotalMilliseconds,
                annotations = window is QuickEditWindow q ? q.Session.Document.Items.Count : (int?)null });
            shotKeys.Add(theme + "/" + state);
            if (window is WorkbenchWindow && state is "empty-workbench" or "full-editor")
            {
                var assigned = Descendants<Button>(window).Where(item => item.IsVisible && UiTheme.GetIcon(item) is not null).ToArray();
                Check(theme + ":" + state + "-assigned-icons-visible", assigned.Length > 0 && assigned.All(item =>
                    Descendants<System.Windows.Shapes.Path>(item).Any(glyph => glyph.IsVisible && glyph.Data is not null &&
                        !glyph.Data.Bounds.IsEmpty && glyph.ActualWidth >= 12 && glyph.ActualHeight >= 12)));
            }
            return frame;
        }

        async Task CaptureSettingsAsync(WorkbenchWindow owner, string theme)
        {
            var settingsButton = Descendants<Button>(owner).Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "偏好设置");
            await ClickAsync(owner, settingsButton, timeout.Token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ShotAsync(owner, "settings", theme);
            var cancel = Descendants<Button>(owner.ActivePageContent).Single(button => Equals(button.Content, "取消"));
            await ClickAsync(owner, cancel, timeout.Token);
        }
    }
    private sealed record LatencySample(string Phase, int Index, long ReleaseQpc, long MouseUpHandledQpc,
        long QuickVisibleQpc, long PreviewReadyQpc, long NativeTargetReadyQpc, long ToolClickedQpc,
        double ReleaseToToolClickMs, PixelRect Selection, double Dpi, int CaptureCalls);

    private static async Task<(QuickEditWindow Quick, Task Capture, LatencySample Sample)> OpenFromDragAsync(
        WorkbenchWindow workbench, Window scene, OwnedCaptureProvider provider, PixelRect roi, OwnedPointer pointer,
        string phase, int index, CancellationToken token, Func<CaptureOverlayWindow, Task>? beforeRelease = null,
        Action<object>? observe = null, Func<QuickEditWindow, Task>? beforeToolClick = null)
    {
        ((Image)scene.Content).Visibility = Visibility.Visible;
        workbench.Hide(); BringToFront(scene); await PresentAsync();
        var start = roi.Origin; var end = new PixelPoint(roi.Right, roi.Bottom);
        EnsureRootAt(start, Handle(scene)); EnsureRootAt(end, Handle(scene));
        int calls = provider.Calls;
        Task capturing = workbench.CaptureAsync(true, provider.Frame.Bounds);
        QuickEditWindow? quick = null;
        try
        {
            await UntilAsync(() =>
            {
                if (Field<CaptureOverlayWindow?>(workbench, "overlay")?.IsVisible == true) return true;
                if (capturing.IsCompleted)
                    throw new InvalidOperationException("CAPTURE_ENDED_BEFORE_SELECTION: " + JsonSerializer.Serialize(workbench.LastCaptureFailure));
                return false;
            }, token);
            var overlay = Field<CaptureOverlayWindow>(workbench, "overlay");
            nint selectingHandle = Handle(overlay);
            await NativeTargetAsync(overlay, () => overlay.PointFromScreen(new Point(start.X, start.Y)), token);
            await pointer.MoveAsync(start, Handle(overlay), token);
            GetCursorPos(out var downCursor);
            SendMouse(overlay, 0x0200, overlay.PointFromScreen(new Point(start.X, start.Y)), 0);
            SendMouse(overlay, 0x0201, overlay.PointFromScreen(new Point(start.X, start.Y)), 1);
            await pointer.MoveAsync(end, Handle(overlay), token);
            GetCursorPos(out var afterEndMove);
            uint messagePositionAfterMove = GetMessagePos();
            SendMouse(overlay, 0x0200, overlay.PointFromScreen(new Point(end.X, end.Y)), 1);
            GetCursorPos(out var upCursor);
            PixelRect? selectedBeforeRelease = overlay.SelectedBounds;
            if (downCursor != new NativePoint(start.X, start.Y) || upCursor != new NativePoint(end.X, end.Y) || selectedBeforeRelease != roi)
                throw new InvalidOperationException($"OWNED_DRAG_NOT_READY:down={downCursor};afterEndMove={afterEndMove};up={upCursor};selected={selectedBeforeRelease};expected={roi};messagePositionAfterMove=0x{messagePositionAfterMove:X8};lastMove={JsonSerializer.Serialize(pointer.Diagnostics.LastOrDefault())}");
            if (beforeRelease is not null) await beforeRelease(overlay);
            // Change only the already-frozen scene behind the overlay. A screen pixel
            // equal to the captured source after release must now come from Quick,
            // rather than an undrawn/transparent window revealing the same scene.
            scene.Background = Brushes.Magenta;
            ((Image)scene.Content).Visibility = Visibility.Collapsed;
            await PresentAsync();
            GetCursorPos(out var cursorBeforeRelease);
            if (provider.Calls != calls + 1 || !overlay.IsVisible || overlay.SelectedBounds != roi ||
                cursorBeforeRelease != new NativePoint(end.X, end.Y))
                throw new InvalidOperationException($"FROZEN_SELECTION_CHANGED_BEFORE_RELEASE:cursor={cursorBeforeRelease};selected={overlay.SelectedBounds};expected={roi}");
            var releaseResources = QuickStartupStamp.Capture();
            long release = Stopwatch.GetTimestamp();
            SendMouse(overlay, 0x0202, overlay.PointFromScreen(new Point(end.X, end.Y)), 0);
            long handled = Stopwatch.GetTimestamp();
            await UntilAsync(() => Field<QuickEditWindow?>(workbench, "activeQuickEdit")?.IsVisible == true, token);
            quick = Field<QuickEditWindow>(workbench, "activeQuickEdit");
            long visible = Stopwatch.GetTimestamp();
            await UntilAsync(() => !overlay.IsVisible && !IsWindow(selectingHandle), token);
            long predecessorClosed = Stopwatch.GetTimestamp();
            await quick.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (quick.IsPreviewPending || Descendants<Image>(quick).Single().Source is null)
                throw new InvalidOperationException("INLINE_PREVIEW_NOT_READY");
            long preview = Stopwatch.GetTimestamp();
            Button button = QuickButton(quick, "椭圆");
            Point point = await NativeTargetAsync(quick, () => Center(button, quick), token);
            PresentedFrame firstFrame = await WaitForInitialPresentedFrameAsync(quick, button, provider.Frame, scene, token);
            // Visual runs inspect the default tool before the interaction check selects Ellipse.
            if (beforeToolClick is not null) await beforeToolClick(quick);
            // Pixel verification can dispatch a final layout; target the current button.
            point = await NativeTargetAsync(quick, () => Center(button, quick), token);
            long native = Stopwatch.GetTimestamp(), clicked = 0;
            QuickStartupStamp clickedResources = default;
            string? routedSource = null;
            MouseButtonEventHandler routed = (_, args) => routedSource = args.OriginalSource?.GetType().Name;
            RoutedEventHandler handler = (_, _) => { clicked = Stopwatch.GetTimestamp(); clickedResources = QuickStartupStamp.Capture(); };
            button.Click += handler;
            quick.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, routed, true);
            bool pressedAfterDown;
            try
            {
                SendMouse(quick, 0x0200, point, 0); SendMouse(quick, 0x0201, point, 1);
                pressedAfterDown = button.IsPressed;
                SendMouse(quick, 0x0202, point, 0);
            }
            finally { button.Click -= handler; quick.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, routed); }
            InlineTool actualTool = Field<InlineTool>(quick, "tool");
            observe?.Invoke(new { phase, index, release, handled, visible, preview, native, clicked, downCursor, upCursor,
                afterEndMove, messagePositionAfterMove, cursorBeforeRelease,
                expectedSelection = roi, selectedBeforeRelease, actualSelection = quick.Session.Selection,
                captureCalls = provider.Calls - calls, actualTool = actualTool.ToString(), routedSource, pressedAfterDown,
                button.IsEnabled, button.IsVisible, quick.IsActive, point, quick.NativePlacementCount, quick.PreparedBeforeSelection,
                quick.LayoutPassCount, quick.LoadedLayoutReused, quick.SizeChangedLayoutPasses,
                quick.DpiChangedLayoutPasses, quick.DpiChangedLayoutSkipped, quick.SourceVisualScale, quick.LoadedLayoutState,
                releaseResources, clickedResources, quick.StartupDiagnostics, firstFrame,
                overlayCompletion = overlay.RegionCompletionDiagnostics, predecessorClosed,
                predecessorHwndDestroyed = !IsWindow(selectingHandle),
                backingSceneAfterFreeze = "#FF00FF" });
            if (clicked == 0 || actualTool != InlineTool.Ellipse || quick.Session.Selection != roi || provider.Calls != calls + 1)
                throw new InvalidOperationException("RELEASE_DID_NOT_REACH_REAL_INTERACTIVE_TOOL");
            return (quick, capturing, new(phase, index, release, handled, visible, preview, native, clicked,
                Stopwatch.GetElapsedTime(release, clicked).TotalMilliseconds, roi, VisualTreeHelper.GetDpi(quick).PixelsPerInchX, provider.Calls - calls));
        }
        catch (Exception error)
        {
            var failedOverlay = Field<CaptureOverlayWindow?>(workbench, "overlay");
            nint foreground = GetForegroundWindow();
            GetWindowThreadProcessId(foreground, out uint foregroundProcess);
            observe?.Invoke(new
            {
                phase, index, failure = error.ToString(), captureCompleted = capturing.IsCompleted,
                captureState = capturing.Status.ToString(), providerCalls = provider.Calls - calls,
                captureFailure = workbench.LastCaptureFailure, preparation = workbench.CapturePreparationDiagnostics,
                overlayVisible = failedOverlay?.IsVisible, overlayBound = failedOverlay?.IsFrameBound,
                overlayStartup = failedOverlay?.StartupDiagnostics,
                foregroundHwnd = foreground.ToInt64(), foregroundProcess,
                status = Field<TextBlock>(workbench, "status").Text
            });
            Field<CaptureOverlayWindow?>(workbench, "overlay")?.Close();
            (quick ?? Field<QuickEditWindow?>(workbench, "activeQuickEdit"))?.CancelSession();
            try { await capturing.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            throw;
        }
    }

    private static async Task ReadyQuickAsync(QuickEditWindow window, CancellationToken token)
    {
        await window.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), token);
        await NativeTargetAsync(window, () => Center(QuickButton(window, "矩形"), window), token);
    }

    private sealed record PresentedPixel(string Role, PixelPoint Point, uint ExpectedColorRef, uint ActualColorRef);
    private sealed record PresentedFrame(long Qpc, int Samples, PresentedPixel[] Pixels, NativePixelReadback[] Readbacks,
        NativeOwnership[] OwnershipWaits);

    private static async Task<PresentedFrame> WaitForInitialPresentedFrameAsync(QuickEditWindow window, Button button,
        CaptureFrame frozen, Window scene, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        int samples = 0;
        PresentedPixel[] observed = [];
        var readbacks = new List<NativePixelReadback>();
        var ownershipWaits = new List<NativeOwnership>();
        NativeOwnership[] lastOwnership = [];
        while (elapsed.Elapsed < TimeSpan.FromSeconds(3))
        {
            token.ThrowIfCancellationRequested();
            window.UpdateLayout();
            var roi = window.Session.Selection;
            var expected = new List<(string Role, PixelPoint Point, uint Color, nint Owner)>();
            // Sample frozen pixels inside the new resize handles, including on scaled displays.
            int inset = Math.Min((int)Math.Ceiling(7 * window.Scale) + 2, Math.Min(roi.Width, roi.Height) / 4);
            foreach (var point in new[] { new PixelPoint(roi.X + inset, roi.Y + inset),
                new PixelPoint(roi.X + roi.Width / 2, roi.Y + roi.Height / 2),
                new PixelPoint(roi.Right - 1 - inset, roi.Bottom - 1 - inset) })
            {
                PixelColor pixel = frozen.GetPixel(point);
                uint color = (uint)(pixel.R | pixel.G << 8 | pixel.B << 16);
                if (color == 0x00FF00FF) throw new InvalidOperationException("FIRST_FRAME_SOURCE_EQUALS_BACKGROUND_MARKER");
                expected.Add(("frozen-roi", point, color, Handle(window)));
            }
            var toolbar = Field<Border>(window, "toolbar");
            if (toolbar.Background is not SolidColorBrush background || background.Color.A != 255 ||
                button.Foreground is not SolidColorBrush foreground || foreground.Color.A != 255)
                throw new InvalidOperationException("FIRST_FRAME_ORACLE_REQUIRES_OPAQUE_THEME_BRUSHES");
            expected.Add(("toolbar-background", new(window.ToolbarBounds.X + window.ToolbarBounds.Width / 2,
                window.ToolbarBounds.Y + Math.Max(3, (int)Math.Round(3 * window.Scale))), ColorRef(background.Color), Handle(window)));
            PixelPoint glyph = OpaqueGlyphPixel(button);
            expected.Add(("ellipse-glyph", glyph, ColorRef(foreground.Color), Handle(window)));
            PixelPoint[] sceneCorners = [new(frozen.Bounds.X + 2, frozen.Bounds.Y + 2),
                new(frozen.Bounds.Right - 3, frozen.Bounds.Y + 2), new(frozen.Bounds.X + 2, frozen.Bounds.Bottom - 3),
                new(frozen.Bounds.Right - 3, frozen.Bounds.Bottom - 3)];
            // A stationary transparent HWND covers the desktop throughout editing.
            // Require the scene itself to own and display the marker through a clear area.
            var exposed = sceneCorners.Where(point => !roi.Contains(point) &&
                !window.ToolbarBounds.Contains(point) && !window.InputBridgeBounds.Contains(point)).ToArray();
            if (exposed.Length == 0) throw new InvalidOperationException("NO_OWNED_BACKGROUND_POINT_FOR_OVERLAY_RETIREMENT");
            // The predecessor must also be absent from the composited image: the
            // marker can only come from the owned scene behind the frozen overlay.
            expected.Add(("retired-overlay-background", exposed[0], 0x00FF00FF, Handle(scene)));
            // One screen readback observes the original five points plus the retirement marker. This
            // reduces oracle synchronization overhead; it is not a product speed change.
            var points = expected.Select(item => item.Point).ToArray();
            if (!AllPointsOwned("first-frame:before-readback"))
            {
                await PresentAsync(); await Task.Delay(1, token);
                continue;
            }
            var readback = NativeScreenPixelReader.Read(frozen.Bounds, points, token);
            if (!AllPointsOwned("first-frame:after-readback"))
            {
                // Never accept pixels if ownership changed while the native copy ran.
                await PresentAsync(); await Task.Delay(1, token);
                continue;
            }
            readbacks.Add(readback);
            bool matched = true;
            observed = new PresentedPixel[expected.Count];
            for (int index = 0; index < expected.Count; index++)
            {
                var item = expected[index];
                uint actual = readback.ColorRefs[index];
                observed[index] = new(item.Role, item.Point, item.Color, actual);
                matched &= actual == item.Color;
            }
            samples++;
            if (matched) return new(Stopwatch.GetTimestamp(), samples, observed, readbacks.ToArray(), ownershipWaits.ToArray());
            await PresentAsync();
            await Task.Delay(1, token);

            bool AllPointsOwned(string caller)
            {
                lastOwnership = expected.Select(item => InspectOwnership(item.Point, item.Owner, caller)).ToArray();
                foreach (var ownership in lastOwnership) ThrowIfExternal(ownership);
                if (lastOwnership.All(item => item.MatchesExpected)) return true;
                // A still-visible owned background is a not-presented first frame,
                // not a successful sample or a reason to reset the original clock.
                ownershipWaits.AddRange(lastOwnership.Where(item => !item.MatchesExpected).Take(Math.Max(0, 20 - ownershipWaits.Count)));
                return false;
            }
        }
        throw new TimeoutException("INLINE_FIRST_FRAME_PIXELS_NOT_PRESENTED: " + JsonSerializer.Serialize(new { observed, readbacks, lastOwnership, ownershipWaits }));
        static uint ColorRef(Color color) => (uint)(color.R | color.G << 8 | color.B << 16);
    }
    private static async Task DragImageAsync(QuickEditWindow window, Point from, Point to, CancellationToken token)
    {
        Point first = await NativeTargetAsync(window, () => ImagePoint(window, from.X, from.Y), token);
        SendMouse(window, 0x0200, first, 0); SendMouse(window, 0x0201, first, 1);
        Point last = ImagePoint(window, to.X, to.Y);
        Point screen = window.PointToScreen(last);
        if (activePointer is { } pointer)
            await pointer.MoveAsync(new((int)Math.Round(screen.X), (int)Math.Round(screen.Y)), Handle(window), token);
        SendMouse(window, 0x0200, last, 1); SendMouse(window, 0x0202, last, 0);
    }
    private static Task ClickPointAsync(Window window, Point point, CancellationToken token) => ClickCurrentPointAsync(window, () => point, token);
    private static async Task ClickCurrentPointAsync(Window window, Func<Point> point, CancellationToken token)
    { ClickAt(window, await NativeTargetAsync(window, point, token)); }
    private static async Task ClickAsync(Window window, ButtonBase button, CancellationToken token)
    {
        Point point = await NativeTargetAsync(window, () => Center(button, window), token);
        int clicks = 0; RoutedEventHandler handler = (_, _) => clicks++;
        button.Click += handler;
        try { ClickAt(window, point); }
        finally { button.Click -= handler; }
        if (clicks != 1) throw new InvalidOperationException("NATIVE_BUTTON_CLICK_NOT_DELIVERED: " + AutomationProperties.GetName(button));
    }
    private static void ClickAt(Window window, Point point)
    { SendMouse(window, 0x0200, point, 0); SendMouse(window, 0x0201, point, 1); SendMouse(window, 0x0202, point, 0); }
    private static async Task<Point> NativeTargetAsync(Window window, Func<Point> point, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        NativeOwnership? ownership = null;
        while (elapsed.Elapsed < TimeSpan.FromSeconds(3))
        {
            token.ThrowIfCancellationRequested(); window.UpdateLayout();
            Point local = point(), screen = window.PointToScreen(local);
            ownership = InspectOwnership(new((int)Math.Round(screen.X), (int)Math.Round(screen.Y)), Handle(window), "native-input-target");
            ThrowIfExternal(ownership);
            if (window.IsVisible && ownership.MatchesExpected
                && window.InputHitTest(local) is not null)
            {
                // WPF's native mouse provider also consults the actual cursor HWND. In particular,
                // the just-released ROI's exclusive bottom-right corner can be a transparent gap
                // in QuickEditWindow. Move into this verified owned target before sending input;
                // for the latency probe this movement remains inside the release-to-Click interval.
                if (activePointer is { } pointer)
                    await pointer.MoveAsync(new((int)Math.Round(screen.X), (int)Math.Round(screen.Y)), Handle(window), token);
                return local;
            }
            await PresentAsync(); await Task.Delay(1, token);
        }
        throw new TimeoutException("OWNED_NATIVE_INPUT_TARGET_NOT_PRESENTED: " + JsonSerializer.Serialize(ownership));
    }
    private static PixelPoint OpaqueGlyphPixel(Button button)
    {
        // Outline symbols have an empty centre. Select a complete physical pixel
        // inside the rendered vector; the screen readback
        // must still match the exact opaque foreground (no tolerance or fallback).
        var path = Descendants<System.Windows.Shapes.Path>(button).First(item => item.IsVisible && item.Data is not null);
        Geometry geometry = path.RenderedGeometry;
        Point origin = path.PointToScreen(new Point());
        DpiScale dpi = VisualTreeHelper.GetDpi(path);
        Rect bounds = geometry.Bounds;
        for (int y = (int)Math.Ceiling(origin.Y + bounds.Top * dpi.DpiScaleY); y < origin.Y + bounds.Bottom * dpi.DpiScaleY; y++)
            for (int x = (int)Math.Ceiling(origin.X + bounds.Left * dpi.DpiScaleX); x < origin.X + bounds.Right * dpi.DpiScaleX; x++)
            {
                // A 1.5-pixel margin excludes valid opaque 1px cells in thin icons
                // after toolbar repositioning. Still require the entire physical
                // pixel inside the vector AND an exact opaque screen-pixel match.
                var cell = new RectangleGeometry(new Rect((x - origin.X) / dpi.DpiScaleX,
                    (y - origin.Y) / dpi.DpiScaleY, 1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY));
                if (geometry.FillContainsWithDetail(cell) == IntersectionDetail.FullyContains) return new(x, y);
            }
        throw new InvalidOperationException("FIRST_FRAME_GLYPH_HAS_NO_OPAQUE_PIXEL");
    }

    private static Point Center(ButtonBase button, Window window)
    {
        if (!button.IsVisible || !button.IsEnabled || button.ActualWidth <= 0 || button.ActualHeight <= 0)
            throw new InvalidOperationException("TOOL_NOT_VISIBLE_OR_ENABLED");
        Point point = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
        DependencyObject? hit = window.InputHitTest(point) as DependencyObject;
        while (hit is not null && hit != button) hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        if (hit != button) throw new InvalidOperationException("TOOL_CENTER_IS_NOT_HITTABLE");
        return point;
    }
    private static Point ImagePoint(QuickEditWindow window, double x, double y) => new(
        (window.Session.Selection.X - window.WindowBounds.X + x) / window.Scale,
        (window.Session.Selection.Y - window.WindowBounds.Y + y) / window.Scale);
    private static Button QuickButton(QuickEditWindow window, string name) => Descendants<Button>(window)
        .Single(button => AutomationProperties.GetName(button) == name);
    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(value)!;
    private static nint Handle(Window window) => new WindowInteropHelper(window).Handle;
    private static async Task UntilAsync(Func<bool> condition, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Owned UI state did not arrive.");
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!condition()) await Task.Delay(1, token);
        }
    }
    private static async Task PresentAsync()
    { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Marshal.ThrowExceptionForHR(DwmFlush()); }
    private static void BringToFront(Window window)
    {
        window.Show();
        if (!SetWindowPos(Handle(window), new nint(-1), 0, 0, 0, 0, 0x0003)) throw new System.ComponentModel.Win32Exception();
        window.Activate();
    }
    private static void Place(Window window, PixelRect bounds)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            var dpi = VisualTreeHelper.GetDpi(window); window.Width = bounds.Width / dpi.DpiScaleX; window.Height = bounds.Height / dpi.DpiScaleY;
            window.UpdateLayout();
            if (!SetWindowPos(Handle(window), new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010)) throw new System.ComponentModel.Win32Exception();
        }
    }
    private static PixelRect ContentBounds(Window window)
    {
        var content = (FrameworkElement)window.Content; Point origin = content.PointToScreen(new()); var dpi = VisualTreeHelper.GetDpi(content);
        return new((int)Math.Round(origin.X), (int)Math.Round(origin.Y), (int)Math.Round(content.ActualWidth * dpi.DpiScaleX), (int)Math.Round(content.ActualHeight * dpi.DpiScaleY));
    }
    private static void EnsureOwnedSurface(PixelRect bounds)
    {
        for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++)
        {
            nint hit = WindowFromPoint(new(bounds.X + (bounds.Width - 1) * x / 4, bounds.Y + (bounds.Height - 1) * y / 4));
            GetWindowThreadProcessId(hit, out uint process);
            if (process != Environment.ProcessId) throw new InvalidOperationException("SCREENSHOT_REGION_IS_NOT_OWNED");
        }
    }
    private sealed record NativeOwnership(string Caller, int Line, long Qpc, PixelPoint Point,
        long ExpectedHwnd, uint ExpectedProcessId, long HitHwnd, long ActualRootHwnd, uint ActualProcessId,
        long ForegroundHwnd, uint ForegroundProcessId, string? ActualOwnedVisualType, string? ActualOwnedWindowTitle)
    {
        public bool MatchesExpected => ExpectedHwnd == ActualRootHwnd;
        // Background launches may leave another process in the foreground even
        // while our topmost HWND owns the exact target. Foreground stays diagnostic:
        // this probe sends messages to its own HWND, not physical foreground keys.
        // An actual external hit still aborts; pointer and pixel checks are unchanged.
        public bool IsExternal => ActualProcessId != 0 && ActualProcessId != Environment.ProcessId;
    }
    private static NativeOwnership InspectOwnership(PixelPoint point, nint expected, string caller, [CallerLineNumber] int line = 0)
    {
        nint hit = WindowFromPoint(new(point.X, point.Y)), actual = GetAncestor(hit, 2), foreground = GetForegroundWindow();
        GetWindowThreadProcessId(expected, out uint expectedProcess);
        GetWindowThreadProcessId(actual, out uint actualProcess);
        GetWindowThreadProcessId(foreground, out uint foregroundProcess);
        // Snapshot only this probe's own visual metadata while the HWND exists;
        // delayed report serialization must not inspect a destroyed/reused HWND.
        var ownedRoot = actual != 0 && actual != expected && actualProcess == Environment.ProcessId
            ? HwndSource.FromHwnd(actual)?.RootVisual : null;
        return new(caller, line, Stopwatch.GetTimestamp(), point, expected.ToInt64(), expectedProcess,
            hit.ToInt64(), actual.ToInt64(), actualProcess, foreground.ToInt64(), foregroundProcess,
            ownedRoot?.GetType().FullName, (ownedRoot as Window)?.Title);
    }
    private static void ThrowIfExternal(NativeOwnership ownership)
    {
        if (ownership.IsExternal)
            throw new InvalidOperationException("EXTERNAL_WINDOW_INTERRUPTED_OWNED_PROBE: " + JsonSerializer.Serialize(ownership));
    }
    private static void EnsureRootAt(PixelPoint point, nint expected, [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
    {
        var ownership = InspectOwnership(point, expected, caller, line);
        ThrowIfExternal(ownership);
        if (!ownership.MatchesExpected)
            throw new InvalidOperationException("POINTER_TARGET_IS_NOT_THE_OWNED_SCENE: " + JsonSerializer.Serialize(ownership));
    }
    private static void SendMouse(Window window, uint message, Point point, int buttons)
    {
        Point physical = ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.TransformToDevice.Transform(point);
        int packed = ((int)Math.Round(physical.X) & 0xffff) | ((int)Math.Round(physical.Y) << 16);
        byte[] saved = new byte[256]; if (!GetKeyboardState(saved)) throw new System.ComponentModel.Win32Exception();
        byte[] keys = (byte[])saved.Clone(); keys[1] = (byte)((keys[1] & 0x7f) | ((buttons & 1) == 1 ? 0x80 : 0));
        try
        {
            if (!SetKeyboardState(keys)) throw new System.ComponentModel.Win32Exception();
            SendMessage(Handle(window), message, buttons, packed);
        }
        finally { SetKeyboardState(saved); }
    }
    private static void SendKey(Window window, int key)
    { SendMessage(Handle(window), 0x0100, key, 1); SendMessage(Handle(window), 0x0101, key, unchecked((nint)(long)0xC0000001)); }
    private static double Percentile(double[] sorted, double percentile) => sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * percentile) - 1, 0, sorted.Length - 1)];
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index); if (child is T typed) yield return typed;
            foreach (T next in Descendants<T>(child)) yield return next;
        }
    }
    private static BitmapSource Pattern(int width, int height)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(234, 241, 244)), null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(20, 69, 83)), null, new Rect(0, 0, width, 110));
            for (int y = 140; y < height; y += 180) for (int x = 40; x < width; x += 340)
            {
                drawing.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.LightSteelBlue, 2), new Rect(x, y, 300, 140), 12, 12);
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(50 + x % 170), (byte)(80 + y % 160), 150)), null, new Rect(x + 18, y + 20, 70, 92));
                drawing.DrawText(new FormattedText("OWNED SAMPLE\nABCD 012345\n测试内容", CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 20, Brushes.DarkSlateGray, 1), new Point(x + 100, y + 22));
            }
            drawing.DrawText(new FormattedText("SnapFusion  ·  自有截图验收场景", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 34, Brushes.White, 1), new Point(48, 30));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); bitmap.Freeze(); return bitmap;
    }
    private sealed class OwnedCaptureProvider(CaptureFrame frame) : ICaptureProvider
    {
        public CaptureFrame Frame { get; } = frame;
        public int Calls { get; private set; }
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            if (request.Bounds != Frame.Bounds) throw new InvalidOperationException("PROBE_CAPTURE_BOUNDS_CHANGED");
            return Task.FromResult(Frame);
        }
    }
    private sealed class OwnedPointer : IDisposable
    {
        private readonly NativePoint original;
        private NativePoint last;
        public List<object> Diagnostics { get; } = [];
        public OwnedPointer() { if (!GetCursorPos(out original)) throw new System.ComponentModel.Win32Exception(); last = original; }
        public async Task MoveAsync(PixelPoint target, nint window, CancellationToken token)
        {
            if (!GetCursorPos(out var current) || current != last) throw new InvalidOperationException("USER_POINTER_MOVED_PROBE_STOPPED");
            // The layered quick editor's native hit region can be committed between
            // the caller's hit test and this one. Wait for our own target before
            // moving; never inject into the temporarily exposed backing scene.
            var readiness = Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var ownership = InspectOwnership(target, window, "pointer-before-move");
                ThrowIfExternal(ownership);
                if (ownership.MatchesExpected) break;
                if (readiness.Elapsed > TimeSpan.FromMilliseconds(500))
                    throw new TimeoutException("OWNED_POINTER_TARGET_NOT_READY: " + JsonSerializer.Serialize(ownership));
                await Task.Delay(1, token);
                if (!GetCursorPos(out current) || current != last)
                    throw new InvalidOperationException("USER_POINTER_MOVED_PROBE_STOPPED");
            }
            NativePoint expected = new(target.X, target.Y);
            NativePoint previous = last;
            bool requested = current != expected;
            if (!requested) return; // No pending owned move when the last settled position already matches.
            long requestQpc = Stopwatch.GetTimestamp(), firstObservedQpc = 0;
            int revertedToPrevious = 0;
            var ownershipWaits = new List<NativeOwnership>();
            if (requested && !SetCursorPos(target.X, target.Y)) throw new System.ComponentModel.Win32Exception();
            var elapsed = Stopwatch.StartNew();
            // SetCursorPos and its first synchronous GetCursorPos observation can
            // precede native queued mouse processing. Require the same target on
            // both sides of that dispatch boundary before supplying button input.
            // Issue at most one owned move; never fight a user's movement or retry
            // a sample. A third position always aborts instead of being corrected.
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!GetCursorPos(out current)) throw new System.ComponentModel.Win32Exception();
                if (current == expected)
                {
                    if (firstObservedQpc == 0) firstObservedQpc = Stopwatch.GetTimestamp();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    token.ThrowIfCancellationRequested();
                    if (!GetCursorPos(out current)) throw new System.ComponentModel.Win32Exception();
                    if (current == expected)
                    {
                        last = expected;
                        var ownership = InspectOwnership(target, window, "settled-pointer-target");
                        ThrowIfExternal(ownership);
                        if (!ownership.MatchesExpected)
                        {
                            // Pointer coordinates can settle before our own HWND's
                            // layout/region does. Wait inside the original interval;
                            // never move again, send input elsewhere or restart a sample.
                            ownershipWaits.Add(ownership);
                            if (elapsed.Elapsed > TimeSpan.FromMilliseconds(500))
                                throw new TimeoutException("OWNED_POINTER_TARGET_NOT_PRESENTED: " + JsonSerializer.Serialize(ownership));
                            await Task.Delay(1, token);
                            continue;
                        }
                        Diagnostics.Add(new { previous, expected, requested, requestQpc, firstObservedQpc,
                            settledQpc = Stopwatch.GetTimestamp(), revertedToPrevious, messagePosition = GetMessagePos(), ownershipWaits });
                        return;
                    }
                    if (current == previous) revertedToPrevious++;
                }
                if (current != previous) throw new InvalidOperationException("USER_POINTER_MOVED_PROBE_STOPPED");
                if (elapsed.Elapsed > TimeSpan.FromMilliseconds(500))
                    throw new TimeoutException($"OWNED_POINTER_MOVE_NOT_OBSERVED:previous={previous};expected={expected};actual={current};firstObservedQpc={firstObservedQpc};reverted={revertedToPrevious};messagePosition=0x{GetMessagePos():X8}");
                await Dispatcher.Yield(DispatcherPriority.Input);
                await Task.Delay(1, token);
            }
        }
        public void Dispose()
        { if (GetCursorPos(out var current) && current == last) SetCursorPos(original.X, original.Y); }
    }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern uint GetMessagePos();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern nint GetCapture();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
