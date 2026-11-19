using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Real apphost, owned native windows and generated pixels; no clipboard or global input.</summary>
public static class M5Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>();
        var timings = new Dictionary<string, double>();
        var observed = new Dictionary<string, object?>();
        var captureSamples = new List<TimedSample>();
        var appendSamples = new List<TimedSample>();
        var memorySamples = new List<ResourceSample>();
        string stage = "startup"; string? failure = null;
        var fixture = new ScrollFixtureWindow(preservePhysicalPixels: true);
        var driver = new ScrollCaptureDriver();
        using var pins = new PinManager();
        using var qrWorker = new WorkerClient();
        ScrollCaptureWindow? controls = null;
        WorkbenchWindow? workbench = null;
        async Task<CaptureFrame> CaptureTimed(string label, ScrollTarget target)
        {
            var timer = Stopwatch.StartNew();
            CaptureFrame frame = await driver.CaptureAsync(target);
            captureSamples.Add(new(label, timer.Elapsed.TotalMilliseconds)); return frame;
        }
        async Task<ScrollProgress> AppendTimed(string label, ScrollWorkerSession session, CaptureFrame frame)
        {
            var timer = Stopwatch.StartNew();
            ScrollProgress progress = await session.AppendAsync(frame);
            appendSamples.Add(new(label, timer.Elapsed.TotalMilliseconds)); return progress;
        }
        try
        {
            fixture.Show(); await Settle();
            var dpi = VisualTreeHelper.GetDpi(fixture);
            var bounds = fixture.CaptureBounds;
            Point origin = fixture.ContentPointToScreen(new Point(0, 0));
            Point bodyTop = fixture.ContentPointToScreen(new Point(0, ScrollFixtureWindow.HeaderHeight));
            Point bodyBottom = fixture.ContentPointToScreen(new Point(0, fixture.ContentHeight - ScrollFixtureWindow.FooterHeight));
            int header = (int)Math.Round(bodyTop.Y) - bounds.Y;
            int footer = bounds.Bottom - (int)Math.Round(bodyBottom.Y);
            int body = bounds.Height - header - footer;
            int sourceX = bounds.X - (int)Math.Round(origin.X);
            observed["dpiX"] = dpi.PixelsPerInchX; observed["dpiY"] = dpi.PixelsPerInchY;
            observed["physicalBounds"] = bounds; observed["headerRows"] = header; observed["footerRows"] = footer;
            observed["bodyRows"] = body; observed["sourcePatternX"] = sourceX;
            checks["physicalGeometryPreservesTheGoldenPixelGrid"] = dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0 &&
                bounds.Width == 416 && bounds.Height == 376 && header == 34 && footer == 22 && body == 320 && sourceX == 2;
            if (!checks["physicalGeometryPreservesTheGoldenPixelGrid"])
                throw new InvalidOperationException("PROBE_PHYSICAL_PIXEL_GRID_MISMATCH");

            var target = ScrollTarget.Create(bounds, allowOwnProcess: true);
            CaptureFrame first = await CaptureTimed("initial", target);
            var firstGolden = Golden(fixture, bounds.Width, header, footer, body, sourceX, 0);
            checks["firstGdiFrameMatchesGeneratedPixels"] = first.Bgra32.AsSpan().SequenceEqual(firstGolden);
            SaveFrame(first, Path.Combine(directory, "fixture-first.png"));

            stage = "manual-three-frame-golden";
            var timer = Stopwatch.StartNew();
            BitmapSource manualOutput;
            await using (var session = await ScrollWorkerSession.StartAsync(first, false, header, footer))
            {
                timings["startSessionMs"] = timer.Elapsed.TotalMilliseconds;
                fixture.ScrollTo(120); await Settle();
                var second = await CaptureTimed("manual-second", target);
                timer.Restart(); var secondProgress = await AppendTimed("manual-second", session, second);
                timings["appendSecondFrameMs"] = timer.Elapsed.TotalMilliseconds;
                checks["manualSecondFrameAppendedExactly120Rows"] = fixture.CurrentOffset == 120 &&
                    secondProgress.Accepted && secondProgress.AddedRows == 120 && secondProgress.FrameCount == 2;
                fixture.ScrollTo(240); await Settle();
                var thirdProgress = await AppendTimed("manual-third", session, await CaptureTimed("manual-third", target));
                checks["manualThirdFramePreservesSingleFixedHeaderFooter"] = fixture.CurrentOffset == 240 &&
                    thirdProgress.Accepted && thirdProgress.AddedRows == 120 && thirdProgress.HeaderRows == header &&
                    thirdProgress.FooterRows == footer && thirdProgress.Height == bounds.Height + 240 && thirdProgress.FrameCount == 3;
                memorySamples.Add(Resources("manual-before-finish", session));
                manualOutput = await session.FinishAsync();
            }
            checks["manualFinalPixelsMatchCompleteGolden"] = SamePixels(manualOutput,
                bounds.Width, bounds.Height + 240, Golden(fixture, bounds.Width, header, footer, body, sourceX, 240));
            ImageTransfer.Save(manualOutput, Path.Combine(directory, "manual-long-image.png"));

            stage = "colored-fixed-bands-with-exact-unique-body";
            fixture.ScrollTo(0); await Settle(); first = await CaptureTimed("detect-first", target);
            await using (var detected = await ScrollWorkerSession.StartAsync(first))
            {
                fixture.ScrollTo(96); await Settle();
                var progress = await AppendTimed("detect-second", detected, await CaptureTimed("detect-second", target));
                checks["coloredFixedBandsRequireExactUniqueBodyAlignment"] = progress.Accepted &&
                    progress.AddedRows == 96 && progress.HeaderRows == header && progress.FooterRows == footer &&
                    progress.FrameCount == 2 && progress.Height == bounds.Height + 96;
                observed["solidColorBandDetectionFeedback"] = progress.Message;
                observed["solidColorBandDetectionRule"] = "An opaque chromatic fixed band must differ from both body edges in both frames, with a unique body alignment and exact overlap pixels. White, gray, transparent and same-background margins remain rejected.";
                memorySamples.Add(Resources("detection-before-finish", detected));
                var output = await detected.FinishAsync();
                checks["coloredFixedBandFinalPixelsMatchIndependentGolden"] = SamePixels(output, bounds.Width,
                    bounds.Height + 96, Golden(fixture, bounds.Width, header, footer, body, sourceX, 96));
                ImageTransfer.Save(output, Path.Combine(directory, "colored-fixed-bands-long-image.png"));
            }

            stage = "conservative-blank-and-background-margin-rejection";
            foreach (var variant in new[]
            {
                (Name: "white", Color: Colors.White, SameBackground: false),
                (Name: "gray", Color: Color.FromRgb(80, 80, 80), SameBackground: false),
                (Name: "transparent", Color: Color.FromArgb(0, 18, 52, 86), SameBackground: false),
                (Name: "sameBackground", Color: Color.FromRgb(18, 52, 86), SameBackground: true)
            })
            {
                // Generated variants of the independent body golden exercise the packaged worker,
                // including alpha values that a physical GDI desktop capture cannot produce.
                CaptureFrame marginFirst = MarginFrame(0), marginNext = MarginFrame(96);
                await using var conservative = await ScrollWorkerSession.StartAsync(marginFirst);
                var rejected = await AppendTimed("margin-" + variant.Name, conservative, marginNext);
                checks[variant.Name + "MarginsRemainRejected"] = !rejected.Accepted && rejected.CanContinue &&
                    rejected.AddedRows == 0 && rejected.FrameCount == 1 && rejected.Height == bounds.Height;
                checks[variant.Name + "MarginRejectionPreservesExactFirstFrame"] = SamePixels(await conservative.FinishAsync(),
                    bounds.Width, bounds.Height, marginFirst.Bgra32);

                CaptureFrame MarginFrame(int offset)
                {
                    byte[] pixels = GoldenViewport(fixture, bounds.Width, header, footer, body, sourceX, offset);
                    int stride = bounds.Width * 4;
                    for (int y = 0; y < bounds.Height; y++)
                        for (int x = 0; x < bounds.Width; x++)
                            if (y < header || y >= header + body || variant.SameBackground && (x == 0 || x == bounds.Width - 1))
                            {
                                int index = y * stride + x * 4;
                                pixels[index] = variant.Color.B; pixels[index + 1] = variant.Color.G;
                                pixels[index + 2] = variant.Color.R; pixels[index + 3] = variant.Color.A;
                            }
                    return new(first.Origin, bounds.Width, bounds.Height, stride, pixels);
                }
            }

            stage = "textured-fixed-band-detection";
            fixture.Hide();
            var texturedFixture = new ScrollFixtureWindow(texturedFixedBands: true, preservePhysicalPixels: true);
            try
            {
                texturedFixture.Show(); await Settle();
                var texturedTarget = ScrollTarget.Create(texturedFixture.CaptureBounds, allowOwnProcess: true);
                var texturedFirst = await CaptureTimed("textured-first", texturedTarget);
                await using var textured = await ScrollWorkerSession.StartAsync(texturedFirst);
                texturedFixture.ScrollTo(96); await Settle();
                var progress = await AppendTimed("textured-second", textured, await CaptureTimed("textured-second", texturedTarget));
                checks["texturedNavigationBandsAreDetectedFromActualPixels"] = progress.Accepted &&
                    progress.HeaderRows == header && progress.FooterRows == footer && progress.AddedRows == 96;
                memorySamples.Add(Resources("textured-detection-before-finish", textured));
                var output = await textured.FinishAsync();
                checks["texturedBandFinalPixelsMatchIndependentGolden"] = SamePixels(output,
                    bounds.Width, bounds.Height + 96, Golden(texturedFixture, bounds.Width, header, footer, body, sourceX, 96));
                ImageTransfer.Save(output, Path.Combine(directory, "textured-fixed-bands-long-image.png"));
            }
            finally { texturedFixture.Close(); fixture.Show(); await Settle(); }

            stage = "directed-wheel-outcome";
            fixture.ScrollTo(0); await Settle(); first = await CaptureTimed("automatic-first", target);
            await using (var automatic = await ScrollWorkerSession.StartAsync(first, false, header, footer))
            {
                double before = fixture.CurrentOffset;
                var step = await driver.AutoStepAsync(target, -360); await Settle();
                double after = fixture.CurrentOffset;
                observed["automaticMessageProcessed"] = step.Success;
                observed["automaticErrorCode"] = step.ErrorCode?.ToString();
                observed["automaticOffsetBefore"] = before; observed["automaticOffsetAfter"] = after;
                var progress = await AppendTimed("automatic-second", automatic, await CaptureTimed("automatic-second", target));
                observed["automaticFrameAccepted"] = progress.Accepted;
                observed["automaticFeedback"] = progress.Message;
                int acceptedOffset = progress.Accepted ? IntegerOffset(after) : 0;
                bool unmoved = after == before;
                checks["directedWheelOutcomeValidatedInsteadOfAssumingMovement"] = unmoved
                    ? !progress.Accepted && progress.AddedRows == 0 && progress.FrameCount == 1 && progress.Message.Contains("没有移动", StringComparison.Ordinal)
                    : !progress.Accepted || progress.AddedRows == acceptedOffset;
                observed["automaticOutcome"] = unmoved ? "NoMovement: manual fallback required" :
                    progress.Accepted ? "ActualMovement: exact overlap accepted" : "MovementRejected: valid first frame retained";
                memorySamples.Add(Resources("automatic-before-finish", automatic));
                var output = await automatic.FinishAsync();
                checks["automaticOrFallbackOutputContainsOnlyAcceptedPixels"] = SamePixels(output,
                    bounds.Width, bounds.Height + acceptedOffset, Golden(fixture, bounds.Width, header, footer, body, sourceX, acceptedOffset));
            }

            stage = "real-control-window";
            fixture.ScrollTo(0); await Settle(); first = await CaptureTimed("controls-first", target);
            BitmapSource? fromControls = null;
            var uiCaptures = new List<UiCapture>();
            var actualOperations = ScrollWindowOperations.ForTarget(target);
            var diagnosticOperations = actualOperations with
            {
                Capture = async token =>
                {
                    // No PNG encoding or extra delay between the two production captures.
                    CaptureFrame captured = await actualOperations.Capture(token);
                    uiCaptures.Add(new(captured, DateTimeOffset.UtcNow, fixture.CurrentOffset, controls?.IsVisible == true));
                    return captured;
                }
            };
            controls = new ScrollCaptureWindow(first, image => fromControls = image, diagnosticOperations);
            controls.Show(); await Settle();
            observed["controlWindowTransitionsDisabled"] = controls.CaptureTransitionsDisabled;
            Descendants<CheckBox>(controls).Single(item => Equals(item.Content, "保守检测固定顶部和底部")).IsChecked = false;
            Named<TextBox>(controls, "固定顶部像素行数").Text = header.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Named<TextBox>(controls, "固定底部像素行数").Text = footer.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await Click(controls, "应用设置并开始");
            fixture.ScrollTo(120); await Settle();
            await Click(controls, "手动添加当前画面");
            checks["realControlButtonsAppendActualFixture"] = Named<TextBlock>(controls, "拼接尺寸与进度").Text.Contains("已接受 2 帧", StringComparison.Ordinal);
            for (int index = 0; index < uiCaptures.Count; index++)
                SaveFrame(uiCaptures[index].Frame, Path.Combine(directory, $"ui-capture-{index + 1}.png"));
            var uiCaptureDiagnostics = new
            {
                status = Named<TextBlock>(controls, "长截图状态").Text,
                count = uiCaptures.Count,
                captures = uiCaptures.Select(capture => new
                {
                    capture.TimestampUtc, capture.Offset, capture.ControlsVisible, capture.Frame.Bounds, capture.Frame.Stride,
                    matchesOffsetZeroGolden = capture.Frame.Bgra32.AsSpan().SequenceEqual(firstGolden),
                    matchesOffset120Golden = capture.Frame.Bgra32.AsSpan().SequenceEqual(GoldenViewport(fixture, bounds.Width, header, footer, body, sourceX, 120))
                }).ToArray(),
                difference = uiCaptures.Count == 2 ? Difference(uiCaptures[0].Frame, uiCaptures[1].Frame) : null
            };
            observed["uiCaptureDiagnostics"] = uiCaptureDiagnostics;
            await File.WriteAllTextAsync(Path.Combine(directory, "ui-capture-diff.json"),
                JsonSerializer.Serialize(uiCaptureDiagnostics, new JsonSerializerOptions { WriteIndented = true }));
            await Settle();
            SaveWindow(controls, Path.Combine(directory, "scroll-controls.png"));
            await Click(controls, "完成回编辑器"); await controls.CleanupTask;
            checks["realControlCompletionReturnsExactLongImage"] = fromControls is not null && SamePixels(fromControls,
                bounds.Width, bounds.Height + 120, Golden(fixture, bounds.Width, header, footer, body, sourceX, 120));
            controls = null;

            stage = "kill-stitching-worker";
            fixture.ScrollTo(0); await Settle(); first = await CaptureTimed("failure-first", target);
            await using (var failed = await ScrollWorkerSession.StartAsync(first, false, header, footer))
            {
                int id = failed.ActiveProcessId ?? throw new InvalidOperationException("SCROLL_WORKER_NOT_RUNNING");
                using (var process = Process.GetProcessById(id))
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                bool rejected = false;
                try { await failed.AppendAsync(first); }
                catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException) { rejected = true; }
                checks["killedStitchingWorkerFailureIsContained"] = rejected && failed.ActiveProcessId is null;
            }
            var capturedAfterFailure = await CaptureTimed("after-worker-failure", target);
            checks["coreGdiCaptureStillWorksAfterStitchingFailure"] = capturedAfterFailure.Bgra32.AsSpan().SequenceEqual(firstGolden);
            var pin = pins.Create(manualOutput, new PixelPoint(600, 40));
            pin.Rotate90(); pin.SetZoom(.5); pin.SetOpacity(.7); pin.SetPassThrough(true); pins.ExitAllPassThrough();
            checks["pinOperationsStillWorkAfterStitchingFailure"] = pins.Count == 1 && pin.IsVisible;
            pin.Close();
            var recovered = await qrWorker.RunAsync(new(WorkerOperation.GenerateQr, Text: "M5 recovered worker gate"), ReadOnlyMemory<byte>.Empty);
            checks["sharedWorkerGateReusableByQrAfterFailure"] = recovered.Message.Success && recovered.Pixels.Length > 0;

            stage = "cancel-session";
            await using (var cancelled = await ScrollWorkerSession.StartAsync(first, false, header, footer))
            {
                using var stop = new CancellationTokenSource(); stop.Cancel();
                bool stopped = false;
                try { await cancelled.AppendAsync(first, stop.Token); }
                catch (OperationCanceledException) { stopped = true; }
                checks["cancellationTerminatesTheSessionWorker"] = stopped && cancelled.ActiveProcessId is null;
            }
            var afterCancel = await qrWorker.RunAsync(new(WorkerOperation.GenerateQr, Text: "M5 cancelled gate reusable"), ReadOnlyMemory<byte>.Empty);
            checks["sharedWorkerGateReusableAfterCancellation"] = afterCancel.Message.Success;

            stage = "close-control-session";
            first = await CaptureTimed("close-controls-first", target);
            int discardedOutputs = 0;
            controls = new ScrollCaptureWindow(target, first, _ => discardedOutputs++);
            controls.Show(); await Settle(); await Click(controls, "应用设置并开始");
            controls.Close(); await controls.CleanupTask; controls = null;
            var afterClose = await qrWorker.RunAsync(new(WorkerOperation.GenerateQr, Text: "M5 closed control gate reusable"), ReadOnlyMemory<byte>.Empty);
            checks["closingControlDiscardsOutputAndReleasesWorkerGate"] = discardedOutputs == 0 && afterClose.Message.Success;

            stage = "editor-preview";
            fixture.Hide();
            workbench = new WorkbenchWindow(false) { ShowActivated = false };
            workbench.SetImage(fromControls ?? manualOutput); workbench.Show(); await Settle();
            SaveWindow(workbench, Path.Combine(directory, "workbench-long-image.png"));
            checks["realControlAndEditorUiRendered"] = File.Exists(Path.Combine(directory, "scroll-controls.png")) &&
                File.Exists(Path.Combine(directory, "workbench-long-image.png"));
        }
        catch (Exception error) { failure = error.GetType().Name; }
        finally
        {
            if (controls is not null) { controls.Close(); await controls.CleanupTask; }
            pins.CloseAll(); fixture.Close();
            if (workbench is not null) await workbench.CloseSessionAsync();
        }
        bool passed = failure is null && checks.Count == 29 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "m5-probe.json"), JsonSerializer.Serialize(new
        {
            passed, stage, failure, timestampUtc = DateTimeOffset.UtcNow, os = Environment.OSVersion.VersionString,
            scope = "Own fixed physical-pixel WPF fixture at the observed desktop DPI, actual GDI and directed messages; no global input, clipboard or user content.",
            checks, timings, observed,
            measurements = new
            {
                note = "Direct-driver successful captures and Append calls only; small fixture samples, not product P95 or idle memory. Child sampled while alive, before Finish.",
                captureSampleCount = captureSamples.Count, appendSampleCount = appendSamples.Count,
                captureSamples, appendSamples, memorySampleCount = memorySamples.Count, memorySamples
            }
        }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }

    private sealed record TimedSample(string Stage, double ElapsedMs);
    private sealed record UiCapture(CaptureFrame Frame, DateTimeOffset TimestampUtc, double Offset, bool ControlsVisible);
    private sealed record ProcessMemory(long WorkingSetBytes, long PeakWorkingSetBytes, long PrivateBytes);
    private sealed record ResourceSample(string Stage, int ChildProcessId, ProcessMemory Child, ProcessMemory Parent);
    private static ResourceSample Resources(string stage, ScrollWorkerSession session)
    {
        int child = session.ActiveProcessId ?? throw new InvalidOperationException("SCROLL_WORKER_NOT_RUNNING");
        return new(stage, child, Memory(child), Memory(Environment.ProcessId));
    }
    private static ProcessMemory Memory(int id)
    {
        using var process = Process.GetProcessById(id); process.Refresh();
        return new(process.WorkingSet64, process.PeakWorkingSet64, process.PrivateMemorySize64);
    }

    private static object Difference(CaptureFrame first, CaptureFrame second)
    {
        if (first.Bounds != second.Bounds || first.Stride != second.Stride)
            return new { geometryMatches = false, firstBounds = first.Bounds, secondBounds = second.Bounds };
        int differingPixels = 0, minX = first.Width, minY = first.Height, maxX = -1, maxY = -1;
        int[] differingChannels = new int[4];
        var rows = new List<object>();
        var examples = new List<object>();
        for (int y = 0; y < first.Height; y++)
        {
            int rowDifferences = 0;
            for (int x = 0; x < first.Width; x++)
            {
                int index = y * first.Stride + x * 4; bool changed = false;
                for (int channel = 0; channel < 4; channel++)
                    if (first.Bgra32[index + channel] != second.Bgra32[index + channel])
                    { differingChannels[channel]++; changed = true; }
                if (!changed) continue;
                differingPixels++; rowDifferences++;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                if (examples.Count < 16) examples.Add(new
                {
                    x, y, firstBgra = first.Bgra32.AsSpan(index, 4).ToArray(), secondBgra = second.Bgra32.AsSpan(index, 4).ToArray()
                });
            }
            if (rowDifferences > 0) rows.Add(new { y, differingPixels = rowDifferences });
        }
        return new
        {
            geometryMatches = true, differingPixels, differingChannelsBgra = differingChannels,
            bounds = differingPixels == 0 ? (PixelRect?)null : new PixelRect(minX, minY, maxX - minX + 1, maxY - minY + 1),
            rows, examples
        };
    }

    private static int IntegerOffset(double value)
    {
        if (value < 0 || value != Math.Truncate(value) || value > 8000) throw new InvalidOperationException("NONINTEGER_FIXTURE_OFFSET");
        return (int)value;
    }

    private static byte[] Golden(ScrollFixtureWindow fixture, int width, int header, int footer, int body, int sourceX, int offset)
    {
        int stride = checked(width * 4), height = checked(header + body + offset + footer);
        byte[] output = new byte[checked(stride * height)];
        FillRows(output, stride, 0, header, ScrollFixtureWindow.HeaderColor, fixture.TexturedFixedBands, sourceX);
        byte[] content = new byte[checked(stride * (body + offset))];
        fixture.Pattern.CopyPixels(new Int32Rect(sourceX, 0, width, body + offset), content, stride, 0);
        Buffer.BlockCopy(content, 0, output, header * stride, content.Length);
        FillRows(output, stride, header + body + offset, footer, ScrollFixtureWindow.FooterColor, fixture.TexturedFixedBands, sourceX);
        return output;
    }

    private static byte[] GoldenViewport(ScrollFixtureWindow fixture, int width, int header, int footer, int body, int sourceX, int offset)
    {
        int stride = checked(width * 4), height = checked(header + body + footer);
        byte[] output = new byte[checked(stride * height)];
        FillRows(output, stride, 0, header, ScrollFixtureWindow.HeaderColor, fixture.TexturedFixedBands, sourceX);
        byte[] content = new byte[checked(stride * body)];
        fixture.Pattern.CopyPixels(new Int32Rect(sourceX, offset, width, body), content, stride, 0);
        Buffer.BlockCopy(content, 0, output, header * stride, content.Length);
        FillRows(output, stride, header + body, footer, ScrollFixtureWindow.FooterColor, fixture.TexturedFixedBands, sourceX);
        return output;
    }

    private static void FillRows(byte[] pixels, int stride, int firstRow, int rows, Color color, bool textured, int sourceX)
    {
        for (int index = firstRow * stride; index < (firstRow + rows) * stride; index += 4)
        {
            // Independent expected pixel formula at the cropped source X; no captured pixels feed the golden bands.
            bool inverted = textured && (((index % stride) / 4 + sourceX) / 9) % 2 == 1;
            pixels[index] = inverted ? (byte)(255 - color.B) : color.B;
            pixels[index + 1] = inverted ? (byte)(255 - color.G) : color.G;
            pixels[index + 2] = inverted ? (byte)(255 - color.R) : color.R;
            pixels[index + 3] = 255;
        }
    }

    private static bool SamePixels(BitmapSource image, int width, int height, byte[] expected)
    {
        if (image.PixelWidth != width || image.PixelHeight != height || image.Format != PixelFormats.Bgra32) return false;
        byte[] actual = new byte[checked(width * height * 4)]; image.CopyPixels(actual, width * 4, 0);
        return actual.AsSpan().SequenceEqual(expected);
    }

    private static void SaveFrame(CaptureFrame frame, string path)
    {
        var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra32, frame.Stride);
        image.Freeze(); ImageTransfer.Save(image, path);
    }

    private static void SaveWindow(Window window, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(window); ImageTransfer.Save(image, path);
    }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task Click(ScrollCaptureWindow window, string label)
    {
        var button = Descendants<Button>(window).Single(item => Equals(item.Content, label));
        if (!button.IsEnabled) throw new InvalidOperationException("SCROLL_BUTTON_DISABLED");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.PendingOperation.WaitAsync(TimeSpan.FromSeconds(35));
    }

    private static T Named<T>(Window window, string name) where T : DependencyObject => Descendants<T>(window).Single(item => AutomationProperties.GetName(item) == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
