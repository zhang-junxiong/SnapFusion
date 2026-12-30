using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Diagnostics;

/// <summary>Own generated pixels/windows only; no clipboard, user data or external URL is used.</summary>
public static class M4Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>();
        var timings = new Dictionary<string, double>();
        var details = new Dictionary<string, object>();
        string stage = "startup";
        string? failure = null;
        using var worker = new WorkerClient();
        using var pins = new PinManager();
        var window = new WorkbenchWindow(false);
        try
        {
            var fixture = Fixture();
            window.SetImage(fixture); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            details["workbenchActiveBeforeChecks"] = window.IsActive;
            details["keyboardFocusWithinBeforeChecks"] = window.IsKeyboardFocusWithin;
            VerifyEditorRecovery(window, checks);
            await VerifyEscapeRoutingAsync(window, checks, details);
            VerifyPrivacyComposition(window, checks, timings);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await VerifyOutputVersionAsync(window, directory, checks);
            VerifyKeyboardGeometry(window, checks);
            await VerifyReplacementFlowAsync(window, directory, checks);
            await VerifyConfirmationVersionAsync(window, checks);
            await VerifyEditorIsolationAsync(window, directory, checks);
            stage = "history-preview";
            await VerifyHistoryPreviewAsync(directory, checks);
            stage = "copy-cancellation";
            await VerifyCopyCancellationAsync(fixture, checks);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            SaveWindow(window, Path.Combine(directory, "workbench-m4.png"));
            stage = "qr-generate";
            const string text = "SnapFusion 离线二维码 javascript:仅作为文本";
            var qr = await worker.RunAsync(new(WorkerOperation.GenerateQr, Text: text), ReadOnlyMemory<byte>.Empty);
            checks["qrGeneratedInWorker"] = qr.Message.Success && qr.Pixels.Length == qr.Message.Width * qr.Message.Height * 4;
            stage = "qr-decode";
            var decoded = await worker.RunAsync(new(WorkerOperation.DecodeQr, qr.Message.Width, qr.Message.Height), qr.Pixels);
            checks["qrRoundTripTextOnly"] = decoded.Message.Success && decoded.Message.QrTexts?.Single() == text;
            stage = "ocr";
            byte[] pixels = Pixels(fixture);
            var timer = Stopwatch.StartNew();
            var ocr = await worker.RunAsync(new(WorkerOperation.Ocr, fixture.PixelWidth, fixture.PixelHeight), pixels);
            timings["coldOcrWithProcessStartMs"] = timer.Elapsed.TotalMilliseconds;
            checks["offlineMixedOcr"] = ocr.Message.Success && ocr.Message.Lines is { Count: 3 } &&
                string.Concat(ocr.Message.Lines.Select(line => line.Text)).Replace(" ", "", StringComparison.Ordinal) ==
                "SnapFusionOCR2026屏幕截图本地识别中文测试离线优先OfflineFirst12345";
            checks["confidenceUnavailableIsExplicit"] = ocr.Message.Lines is { Count: > 0 } && ocr.Message.Lines.All(line => line.Confidence is null);
            checks["ocrBoundsInsideInput"] = ocr.Message.Lines?.All(line => line.X >= 0 && line.Y >= 0 && line.Width > 0 && line.Height > 0 && line.X + line.Width <= fixture.PixelWidth && line.Y + line.Height <= fixture.PixelHeight) == true;
            var unsupported = await worker.RunAsync(new(WorkerOperation.Ocr, fixture.PixelWidth, fixture.PixelHeight, "missing-language"), pixels);
            checks["missingLanguageFailsExplicitly"] = !unsupported.Message.Success && unsupported.Message.ErrorCode == "UnsupportedLanguage";
            checks["appDoesNotLoadOcrOrQrEngines"] = !AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
                assembly.GetName().Name is "SnapFusion.Ocr" or "zxing" || assembly.GetName().Name?.StartsWith("Sdcb.", StringComparison.Ordinal) == true);

            stage = "worker-kill";
            var pin = pins.Create(fixture, new PixelPoint(60, 60));
            var running = worker.RunAsync(new(WorkerOperation.Ocr, 4096, 4096), new byte[4096 * 4096 * 4]);
            int? childId = worker.ActiveProcessId;
            if (childId is not int id) throw new InvalidOperationException("WORKER_NOT_RUNNING");
            using (var child = Process.GetProcessById(id)) child.Kill(entireProcessTree: true);
            bool interrupted = false;
            try { await running; } catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException) { interrupted = true; }
            checks["forcedWorkerFailureContained"] = interrupted && worker.ActiveProcessId is null && window.IsVisible && pins.Count == 1;
            pin.Rotate90(); pin.SetZoom(.5); pin.SetZoom(1);
            checks["pinOperatesAfterWorkerFailure"] = pins.Count == 1 && pin.IsVisible;
            pin.Close();

            stage = "capture-after-failure";
            var own = new Window { Width = 180, Height = 140, Left = 40, Top = 40, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, Background = Brushes.Lime, Topmost = true, ShowActivated = false, ShowInTaskbar = false };
            own.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(own)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            try
            {
                own.Show(); await Task.Delay(100);
                Point point = own.PointToScreen(new Point(30, 30));
                var capture = new GdiCaptureProvider();
                var frame = await capture.CaptureAsync(new CaptureRequest(new PixelRect((int)point.X, (int)point.Y, 16, 16)));
                var color = frame.GetPixel(frame.Origin);
                checks["coreCaptureAfterWorkerFailure"] = color.R == 0 && color.G == 255 && color.B == 0;
            }
            finally { own.Close(); }
            stage = "cancel";
            using (var cancel = new CancellationTokenSource())
            {
                var operation = worker.RunAsync(new(WorkerOperation.Ocr, 4096, 4096), new byte[4096 * 4096 * 4], cancel.Token);
                cancel.Cancel();
                try { await operation; checks["cancelTerminatesWorker"] = false; }
                catch (OperationCanceledException) { checks["cancelTerminatesWorker"] = worker.ActiveProcessId is null; }
            }
            stage = "timeout";
            using (var shortWorker = new WorkerClient(timeout: TimeSpan.FromMilliseconds(1)))
            {
                try { await shortWorker.RunAsync(new(WorkerOperation.Ocr, fixture.PixelWidth, fixture.PixelHeight), pixels); checks["timeoutTerminatesWorker"] = false; }
                catch (TimeoutException) { checks["timeoutTerminatesWorker"] = shortWorker.ActiveProcessId is null; }
            }
            var recovered = await worker.RunAsync(new(WorkerOperation.GenerateQr, Text: "recovered"), ReadOnlyMemory<byte>.Empty);
            checks["workerRestartsAfterFailureAndCancel"] = recovered.Message.Success;
            stage = "advanced-ui";
            var tools = new AdvancedToolsWindow(fixture, bitmap => { pins.Create(bitmap); return true; }, bitmap => { window.SetImage(bitmap); return true; }) { Owner = window };
            tools.Show(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            SaveWindow(tools, Path.Combine(directory, "advanced-tools-m4.png")); tools.Close();
            checks["advancedUiRendered"] = File.Exists(Path.Combine(directory, "advanced-tools-m4.png"));
            await VerifyToolDeliveryAsync(fixture, directory, checks);
            stage = "history-delivery";
            await VerifyHistoryDeliveryAsync(fixture, directory, checks);
        }
        catch (Exception error) { failure = error.GetType().Name; }
        finally { pins.CloseAll(); window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        bool passed = failure is null && checks.Count == 69 && checks.Values.All(value => value);
        await File.WriteAllTextAsync(Path.Combine(directory, "m4-probe.json"), JsonSerializer.Serialize(new
        { passed, stage, failure, timestampUtc = DateTimeOffset.UtcNow, os = Environment.OSVersion.VersionString, checks, timings, details }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }

    private static async Task VerifyToolDeliveryAsync(BitmapSource fixture, string directory, Dictionary<string, bool> checks)
    {
        bool accept = false; BitmapSource? received = null;
        bool Deliver(BitmapSource bitmap) { if (!accept) return false; received = bitmap; return true; }
        var tools = new AdvancedToolsWindow(fixture, Deliver, Deliver) { ShowActivated = false };
        try
        {
            tools.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<TabControl>(tools).Single().SelectedIndex = 2;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<TextBox>(tools).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "用于生成二维码的文本").Text = "owned tool delivery fixture";
            async Task Click(string label)
            {
                Descendants<Button>(tools).Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await tools.PendingOperation; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            await Click("生成二维码");
            var preview = Descendants<Image>(tools).Single(image => System.Windows.Automation.AutomationProperties.GetName(image) == "生成的二维码预览");
            var generated = preview.Source;
            var feedback = Descendants<TextBlock>(tools).Single(block => System.Windows.Automation.AutomationProperties.GetName(block) == "离线处理状态");
            foreach (bool edit in new[] { false, true })
            {
                string action = edit ? "二维码回到编辑器" : "贴出二维码", key = edit ? "edit" : "pin";
                accept = false; received = null; await Click(action);
                checks["qr-" + key + "-rejection-retains-result"] = received is null && generated is not null && ReferenceEquals(generated, preview.Source) && feedback.Text.Contains("仍保留", StringComparison.Ordinal);
                SaveWindow(tools, Path.Combine(directory, "qr-" + key + "-rejected.png"));
                accept = true; await Click(action);
                checks["qr-" + key + "-retry-acknowledged"] = ReferenceEquals(generated, received) && feedback.Text == (edit ? "二维码已打开到编辑器。" : "二维码已贴出。");
            }
            string data = Path.Combine(directory, "qr-export", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(data);
            string path = Path.Combine(data, "existing.png"); byte[] original = ImageTransfer.EncodePng(fixture);
            await File.WriteAllBytesAsync(path, original);
            await tools.SaveGeneratedToAsync(() => null);
            checks["qr-save-picker-cancel"] = feedback.Text.Contains("已取消保存", StringComparison.Ordinal) && ReferenceEquals(generated, preview.Source);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await tools.SaveGeneratedToAsync(() => path);
                checks["qr-save-locked-file-preserved"] = File.ReadAllBytes(path).SequenceEqual(original) && feedback.Text.Contains("可重新保存", StringComparison.Ordinal) && ReferenceEquals(generated, preview.Source) && Directory.GetFiles(data, "*.tmp").Length == 0;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); tools.UpdateLayout();
                SaveWindow(tools, Path.Combine(directory, "qr-save-locked.png"));
            }
            await tools.SaveGeneratedToAsync(() => path);
            checks["qr-save-retry-succeeds"] = feedback.Text == "二维码图片已保存。" && ImageTransfer.LoadFile(path).PixelWidth == ((BitmapSource)generated!).PixelWidth;
            byte[] saved = File.ReadAllBytes(path);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            Task pending = tools.SaveGeneratedToAsync(() => path, async (image, file, token) =>
            { observed = token; await release.Task; await ImageTransfer.SaveAsync(image, file, token); });
            try
            {
                tools.Close(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool waiting = !tools.CleanupTask.IsCompleted && observed.IsCancellationRequested;
                release.SetResult(); await pending; await tools.CleanupTask;
                checks["qr-save-close-cancels-and-drains"] = waiting && File.ReadAllBytes(path).SequenceEqual(saved) && Directory.GetFiles(data, "*.tmp").Length == 0;
            }
            finally { release.TrySetResult(); await pending; }
        }
        finally { tools.Close(); await tools.CleanupTask; }
        var nested = new AdvancedToolsWindow(null, _ => false, _ => false) { ShowActivated = false };
        try
        {
            nested.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<TabControl>(nested).Single().SelectedIndex = 2; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<TextBox>(nested).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "用于生成二维码的文本").Text = "owned nested loop fixture";
            Descendants<Button>(nested).Single(button => Equals(button.Content, "生成二维码")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await nested.PendingOperation;
            bool? premature = null; int writes = 0;
            await nested.SaveGeneratedToAsync(() =>
            {
                nested.Close(); var frame = new DispatcherFrame();
                nested.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
                premature = nested.CleanupTask.IsCompleted; return "unused.png";
            }, (_, _, _) => { writes++; return Task.CompletedTask; });
            await nested.CleanupTask;
            checks["qr-nested-picker-does-not-complete-cleanup-early"] = premature == false && writes == 0;
        }
        finally { nested.Close(); await nested.CleanupTask; }
    }

    private static async Task VerifyHistoryDeliveryAsync(BitmapSource fixture, string directory, Dictionary<string, bool> checks)
    {
        string data = Path.Combine(directory, "history-delivery", Guid.NewGuid().ToString("N"));
        var log = new SnapFusion.Infrastructure.SafeDiagnosticsLog(Path.Combine(data, "logs"));
        await using var service = new HistoryService(Path.Combine(data, "history"), log, _ => { });
        byte[] png = ImageTransfer.EncodePng(fixture);
        var entry = await service.ReadAsync(repository => repository.Save(png));
        using var pins = new PinManager(maxCount: 1); var existing = pins.Create(fixture); existing.Topmost = false;
        var history = new HistoryWindow(service, (_, _) => { }, bitmap => pins.Create(bitmap), log) { ShowActivated = false };
        try
        {
            history.Show(); await Until(() => Descendants<ListBox>(history).Single().Items.Count == 1);
            var list = Descendants<ListBox>(history).Single(); list.SelectedIndex = 0;
            var pin = Descendants<Button>(history).Single(button => Equals(button.Content, "贴图"));
            await Until(() => pin.IsEnabled && list.IsEnabled);
            var status = (TextBlock)typeof(HistoryView).GetField("status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(history.View)!;
            pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Until(() => list.IsEnabled);
            checks["history-pin-capacity-guidance"] = status.Text.Contains("请先关闭部分贴图", StringComparison.Ordinal) && !status.Text.Contains("重建索引", StringComparison.Ordinal) && pins.Count == 1;
            byte[] retained = await service.ReadAsync(repository => repository.ReadPng(entry.Id));
            checks["history-delivery-keeps-record"] = png.SequenceEqual(retained) && list.SelectedIndex == 0;
            SaveWindow(history, Path.Combine(directory, "history-pin-capacity.png"));
            existing.Close(); pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Until(() => list.IsEnabled);
            checks["history-pin-retries-after-capacity-release"] = pins.Count == 1 && !status.Text.Contains("上限", StringComparison.Ordinal);
            string diagnostics = await File.ReadAllTextAsync(Path.Combine(data, "logs", "diagnostics.jsonl"));
            checks["history-delivery-diagnostic-separated"] = diagnostics.Contains("HistoryDeliveryFailed", StringComparison.Ordinal) && !diagnostics.Contains("HistoryReadFailed", StringComparison.Ordinal) && !diagnostics.Contains("请先关闭", StringComparison.Ordinal);
            string output = Path.Combine(data, "export.png"); byte[] previous = [1, 2, 3];
            await File.WriteAllBytesAsync(output, previous);
            await history.ExportSelectedAsync(() => null);
            checks["history-export-picker-cancel"] = status.Text.Contains("已取消导出", StringComparison.Ordinal) && previous.SequenceEqual(File.ReadAllBytes(output));
            using (var locked = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await history.ExportSelectedAsync(() => output);
                checks["history-export-locked-file-preserved"] = previous.SequenceEqual(File.ReadAllBytes(output)) && status.Text.Contains("文件是否被占用", StringComparison.Ordinal) && !status.Text.Contains("重建索引", StringComparison.Ordinal) && !Directory.EnumerateFiles(data, "*.tmp").Any();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); history.UpdateLayout();
                SaveWindow(history, Path.Combine(directory, "history-export-locked.png"));
            }
            await history.ExportSelectedAsync(() => output);
            checks["history-export-retry-succeeds"] = ImageTransfer.LoadFile(output).PixelWidth == fixture.PixelWidth && status.Text.Contains("已导出", StringComparison.Ordinal);
            byte[] committed = await File.ReadAllBytesAsync(output);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken saveToken = default;
            Task export = history.ExportSelectedAsync(() => output, async (image, path, token) =>
            { saveToken = token; entered.SetResult(); await release.Task; await ImageTransfer.SaveAsync(image, path, token); });
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); history.Close();
                bool waiting = !history.CleanupTask.IsCompleted && saveToken.IsCancellationRequested;
                release.SetResult(); await export; await history.CleanupTask;
                checks["history-export-close-cancels-and-drains"] = waiting && committed.SequenceEqual(File.ReadAllBytes(output)) && !Directory.EnumerateFiles(data, "*.tmp").Any();
            }
            finally { release.TrySetResult(); await export; }
        }
        finally { history.Close(); await history.CleanupTask; }
        static async Task Until(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException();
                await Task.Delay(10); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
        }
    }

    private static async Task VerifyCopyCancellationAsync(BitmapSource fixture, Dictionary<string, bool> checks)
    {
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel(); int writes = 0;
            try { await ImageTransfer.CopyAsync(fixture, (_, _) => writes++, cancel.Token); checks["cancelledImageCopyDoesNotWrite"] = false; }
            catch (OperationCanceledException) { checks["cancelledImageCopyDoesNotWrite"] = writes == 0; }
        }
        using (var cancel = new CancellationTokenSource())
        {
            int attempts = 0;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var copy = ImageTransfer.CopyAsync(fixture, (_, _) =>
            {
                if (++attempts == 1) { reached.SetResult(); throw new System.Runtime.InteropServices.COMException("Owned busy fixture"); }
            }, cancel.Token);
            await reached.Task; cancel.Cancel();
            try { await copy; checks["cancelledBusyImageCopyDoesNotRetry"] = false; }
            catch (OperationCanceledException) { checks["cancelledBusyImageCopyDoesNotRetry"] = attempts == 1; }
        }
    }

    private static async Task VerifyHistoryPreviewAsync(string directory, Dictionary<string, bool> checks)
    {
        string historyPath = Path.Combine(directory, "owned-history-preview", Guid.NewGuid().ToString("N"));
        var log = new SnapFusion.Infrastructure.SafeDiagnosticsLog(Path.Combine(directory, "owned-history-logs"));
        await using var service = new HistoryService(historyPath, log, _ => { });
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), opened = Guid.Empty;
        var fixture = Fixture(); var portrait = new TransformedBitmap(fixture, new RotateTransform(90)); portrait.Freeze();
        await service.ReadAsync(repository =>
        {
            repository.Save(ImageTransfer.EncodePng(fixture), new SnapFusion.History.HistoryMetadata(Id: first));
            repository.Save(ImageTransfer.EncodePng(portrait), new SnapFusion.History.HistoryMetadata(Id: second)); return true;
        });
        var historyWindow = new HistoryWindow(service, (entry, _) => opened = entry.Id, _ => { }, log)
            { Width = 900, Height = 640, ShowActivated = false };
        using var release = new ManualResetEventSlim(); Task<bool>? held = null;
        try
        {
            historyWindow.Show();
            var list = Field<System.Windows.Controls.ListBox>("list"); var preview = Field<System.Windows.Controls.Image>("preview");
            await Until(() => list.Items.Count == 2 && list.IsEnabled);
            System.Windows.Controls.ListBoxItem Row(Guid id) => list.Items.Cast<System.Windows.Controls.ListBoxItem>().Single(row => Equals(row.Tag, id));
            System.Windows.Controls.Button Button(string name) => Descendants<System.Windows.Controls.Button>(historyWindow).Single(button => Equals(button.Content, name));
            bool ImageActions(bool enabled) => new[] { "打开编辑", "贴图", "导出…" }.All(name => Button(name).IsEnabled == enabled);
            list.SelectedItem = Row(first); await Until(() => preview.Source is BitmapSource image && image.PixelWidth == 720 && ImageActions(true));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            held = service.ReadAsync(_ => { entered.SetResult(); return release.Wait(TimeSpan.FromSeconds(10)); });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            list.SelectedItem = Row(second); historyWindow.UpdateLayout();
            checks["historyLoadingClearsPreviousImageAndGatesOutput"] = preview.Source is null && ImageActions(false) && Button("保存标签").IsEnabled && Field<System.Windows.Controls.TextBlock>("previewFeedback").IsVisible;
            SaveWindow(historyWindow, Path.Combine(directory, "history-loading.png"));
            release.Set(); await held;
            await Until(() => preview.Source is BitmapSource image && image.PixelHeight == 1000 && ImageActions(true));
            checks["historyReadyMatchesSelectedPortrait"] = list.SelectedItem == Row(second) && preview.Source is BitmapSource ready && ready.PixelWidth == 360;
            historyWindow.UpdateLayout(); SaveWindow(historyWindow, Path.Combine(directory, "history-ready.png"));
            list.SelectedItem = Row(first); await Until(() => preview.Source is BitmapSource image && image.PixelWidth == 720 && ImageActions(true));
            File.WriteAllBytes(Path.Combine(historyPath, "images", second.ToString("N") + ".png"), [1, 2, 3]);
            list.SelectedItem = Row(second); await Until(() => Field<System.Windows.Controls.TextBlock>("previewFeedback").Text.Contains("无法读取"));
            checks["historyFailureKeepsMetadataRecoveryAvailable"] = preview.Source is null && ImageActions(false) && Button("永久删除内部副本").IsEnabled && Button("保存标签").IsEnabled;
            historyWindow.UpdateLayout(); SaveWindow(historyWindow, Path.Combine(directory, "history-failed.png"));
            list.SelectedItem = Row(first); await Until(() => preview.Source is BitmapSource image && image.PixelWidth == 720 && ImageActions(true));
            Button("打开编辑").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Until(() => opened != Guid.Empty);
            checks["historyHealthySelectionRecoversAndOpensCorrectId"] = opened == first && !Field<System.Windows.Controls.TextBlock>("status").Text.Contains("此条图片缺失");
        }
        finally { release.Set(); if (held is not null) await held; historyWindow.Close(); }
        T Field<T>(string name) => (T)typeof(HistoryView).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(historyWindow.View)!;
        static async Task Until(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition()) { if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("OWNED_HISTORY_PREVIEW"); await Task.Delay(20); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
        }
    }

    private static async Task VerifyEditorIsolationAsync(WorkbenchWindow window, string directory, Dictionary<string, bool> checks)
    {
        window.SetImage(Fixture()); var retired = window.Editor!;
        retired.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(10, 10, 40, 30) });
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(retired)!;
        surface.GetType().GetMethod("Select")!.Invoke(surface, [retired.Document.Items.Single().Id]);
        var thickness = (System.Windows.Controls.ComboBox)typeof(SnapFusion.Editor.EditorView).GetField("thicknessBox", flags)!.GetValue(retired)!;
        thickness.SelectedItem = "8";
        window.SetImage(Fixture()); var current = window.Editor!;
        current.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(10, 10, 40, 30) });
        await window.SaveCurrentAsync(bitmap => { ImageTransfer.Save(bitmap, Path.Combine(directory, "owned-editor-isolation.png")); return true; });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        checks["retiredStyleCallbackDoesNotDirtySavedEditor"] = retired.Document.Items.Single().StrokeWidth == 8 && ReferenceEquals(current, window.Editor) && window.ConfirmReplace(() => false);
        current.Document.RotateClockwise();
        checks["activeEditorStillRequiresDiscardConfirmation"] = !window.ConfirmReplace(() => false);
        window.SetImage(Fixture());
    }

    private static async Task VerifyReplacementFlowAsync(WorkbenchWindow window, string directory, Dictionary<string, bool> checks)
    {
        window.SetImage(Fixture());
        var item = new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(30, 30, 50, 40) };
        window.Editor!.Document.Add(item); var before = window.Editor; int asks = 0;
        await window.OpenImageAsync(false, () => null, () => { asks++; return true; });
        checks["cancelledImportDoesNotAskToDiscard"] = asks == 0 && ReferenceEquals(before, window.Editor);
        string bad = Path.Combine(directory, "owned-invalid-image.png"); File.WriteAllBytes(bad, [1, 2, 3]); bool rejected = false;
        try { await window.OpenImageAsync(false, () => bad, () => { asks++; return true; }); }
        catch (Exception error) when (error is not OutOfMemoryException) { rejected = true; }
        checks["invalidImportPreservesEditorWithoutDiscardPrompt"] = rejected && asks == 0 && ReferenceEquals(before, window.Editor);
        string good = Path.Combine(directory, "owned-import.png"); ImageTransfer.Save(Fixture(), good);
        SnapFusion.Editor.EditorView? changed = null;
        window.SetImage(Fixture());
        await window.OpenImageAsync(false, () => { window.SetImage(Fixture()); window.Editor!.Document.Add(item); changed = window.Editor; return good; }, () => { asks++; return false; });
        checks["fileImportConfirmsLatestEditor"] = asks == 1 && ReferenceEquals(changed, window.Editor);
        var fill = new System.Windows.Controls.Border { Background = Brushes.Lime };
        var target = new Window { Content = fill, Width = 160, Height = 140, Left = 100, Top = 100, Topmost = true, ShowActivated = false, WindowStyle = WindowStyle.None };
        try
        {
            target.Show(); target.UpdateLayout(); await Task.Delay(100);
            var point = fill.PointToScreen(new Point(30, 30));
            await window.CaptureAsync(false, new((int)point.X, (int)point.Y, 16, 12), confirm: () => { fill.Background = Brushes.Red; target.UpdateLayout(); return true; });
            var bitmap = window.Editor!.Export();
            checks["ownedPixelsFreezeBeforeDiscardConfirmation"] = bitmap.PixelWidth == 16 && bitmap.PixelHeight == 12 && Pixels(bitmap).Take(4).SequenceEqual(new byte[] { 0, 255, 0, 255 });
        }
        finally { target.Close(); window.SetImage(Fixture()); }
    }

    private static async Task VerifyConfirmationVersionAsync(WorkbenchWindow window, Dictionary<string, bool> checks)
    {
        void Dirty() => window.Editor!.Document.Add(new()
        { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(20, 20, 30, 30) });
        foreach (bool replace in new[] { false, true })
        {
            window.SetImage(Fixture()); Dirty(); SnapFusion.Editor.EditorView? latest = null;
            string? document = null;
            await window.OpenImageAsync(false, () => "generated-confirmation-fixture", () =>
            {
                var frame = new DispatcherFrame();
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (replace) window.SetImage(Fixture());
                        Dirty(); latest = window.Editor; document = latest!.Document.ToJson();
                    }
                    finally { frame.Continue = false; }
                }));
                Dispatcher.PushFrame(frame); return true;
            }, (_, _) => Task.FromResult(Fixture()));
            checks[replace ? "confirmationKeepsNewSession" : "confirmationKeepsNewRevision"] =
                ReferenceEquals(latest, window.Editor) && document == window.Editor!.Document.ToJson();
        }
        bool nested = true; int calls = 0;
        bool outer = window.ConfirmReplace(() =>
        { nested = window.ConfirmReplace(() => { calls++; return true; }); return true; });
        checks["confirmationRejectsNestedReplacement"] = outer && !nested && calls == 0;
        checks["confirmationAllowsExplicitRetry"] = window.ConfirmReplace(() => true);
        window.SetImage(Fixture());
    }

    private static void VerifyKeyboardGeometry(WorkbenchWindow window, Dictionary<string, bool> checks)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        for (int turns = 0; turns < 4; turns++)
        {
            window.SetImage(Fixture()); var view = window.Editor!;
            view.Document.SetPresentation(new() { Crop = new(10, 8, 800, 300), QuarterTurns = turns, Padding = 7, BorderWidth = 2 });
            view.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(30, 30, 50, 40), StrokeWidth = 1 });
            var item = view.Document.Items.Single();
            var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
            surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
            var matrix = view.Document.Presentation.SourceToOutput(1000, 360);
            Point corner = matrix.Transform(new Point(item.Bounds.Right, item.Bounds.Bottom));
            byte[] original = Pixels(view.Export());
            bool handled = (bool)surface.GetType().GetMethod("NudgeSelection", flags)!.Invoke(surface, [System.Windows.Input.Key.Right, true])!;
            var changed = view.Document.Items.Single().Bounds;
            bool followsDirection = matrix.Transform(new Point(changed.Right, changed.Bottom)) == corner + new Vector(1, 0);
            view.Document.Undo(); bool restored = Pixels(view.Export()).SequenceEqual(original);
            view.Document.Redo(); bool redone = view.Document.Items.Single().Bounds == changed;
            checks[$"keyboardResizeVisibleDirection{turns * 90}"] = handled && followsDirection && restored && redone;
        }
        window.SetImage(Fixture());
    }

    private static async Task VerifyOutputVersionAsync(WorkbenchWindow window, string directory, Dictionary<string, bool> checks)
    {
        var view = window.Editor!;
        var item = new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(8, 8, 30, 20) };
        view.Document.Add(item);
        string path = Path.Combine(directory, "owned-output-version.png");
        bool Save(BitmapSource bitmap) { ImageTransfer.Save(bitmap, path); return true; }
        await window.SaveCurrentAsync(Save);
        checks["unchangedSaveAcknowledgesVersion"] = window.ConfirmReplace(() => false) && File.Exists(path);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
        surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
        var color = (System.Windows.Controls.TextBox)typeof(SnapFusion.Editor.EditorView).GetField("colorBox", flags)!.GetValue(view)!;
        color.Text = "#112233";
        checks["selectedStyleNeedsDiscardConfirmation"] = view.HasPendingEdits && !window.ConfirmReplace(() => false);
        Descendants<System.Windows.Controls.Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        checks["cancelStyleRestoresExportedVersion"] = !view.HasPendingEdits && window.ConfirmReplace(() => false);
        await window.SaveCurrentAsync(bitmap => { view.Document.Add(item with { Id = Guid.NewGuid(), Kind = SnapFusion.Editor.AnnotationKind.Mosaic }); return Save(bitmap); });
        checks["saveOldSnapshotKeepsNewEditsUnsaved"] = !window.ConfirmReplace(() => false);
        await window.SaveCurrentAsync(bitmap => { window.SetImage(Fixture()); window.Editor!.Document.Add(item); return Save(bitmap); });
        checks["saveOldSnapshotCannotAcknowledgeNewSession"] = !window.ConfirmReplace(() => false);
        window.SetImage(Fixture());
    }

    private static void VerifyPrivacyComposition(WorkbenchWindow window, Dictionary<string, bool> checks, Dictionary<string, double> timings)
    {
        BitmapSource Solid(byte red, byte green)
        {
            byte[] pixels = new byte[64 * 48 * 4];
            for (int index = 0; index < pixels.Length; index += 4) { pixels[index + 1] = green; pixels[index + 2] = red; pixels[index + 3] = 255; }
            var image = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 256); image.Freeze(); return image;
        }
        foreach (var kind in new[] { SnapFusion.Editor.AnnotationKind.Mosaic, SnapFusion.Editor.AnnotationKind.Blur })
        {
            var cover = new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Smudge, Bounds = new(0, 23, 64, 1), Color = "#123456", StrokeWidth = 64, Points = [new(0, .5), new(1, .5)] };
            var mask = new SnapFusion.Editor.AnnotationObject { Kind = kind, Bounds = new(16.25, 12.25, 31.5, 23.5) };
            void Prepare(BitmapSource image) { window.SetImage(image); window.Editor!.Document.Add(cover); window.Editor.Document.Add(mask); }
            Prepare(Solid(255, 0)); byte[] first = Pixels(window.Editor!.Export());
            window.Editor.Document.Replace(cover with { Color = "#ABCDEF" }); byte[] changed = Pixels(window.Editor.Export());
            window.Editor.Document.Undo(); byte[] undone = Pixels(window.Editor.Export());
            int center = (24 * 64 + 32) * 4;
            checks[$"{kind}CacheTracksUnderlyingEditsAndUndo"] = changed.AsSpan(center, 4).SequenceEqual(new byte[] { 0xEF, 0xCD, 0xAB, 255 }) && undone.SequenceEqual(first);
            Prepare(Solid(0, 255)); byte[] second = Pixels(window.Editor!.Export());
            checks[$"{kind}DoesNotResampleHiddenSource"] = first.SequenceEqual(second) && first.AsSpan(center, 4).SequenceEqual(new byte[] { 0x56, 0x34, 0x12, 255 });
        }
        window.SetImage(Fixture());
        var measure = window.Editor!;
        measure.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(40, 40, 800, 250) });
        measure.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Blur, Bounds = new(40, 40, 800, 250) });
        var timer = Stopwatch.StartNew(); _ = measure.Export(); timings["privacyCompositeColdMs"] = timer.Elapsed.TotalMilliseconds;
        timer.Restart(); _ = measure.Export(); timings["privacyCompositeCachedMs"] = timer.Elapsed.TotalMilliseconds;
        window.SetImage(Fixture());
    }

    private static void VerifyEditorRecovery(WorkbenchWindow window, Dictionary<string, bool> checks)
    {
        var view = window.Editor!;
        byte[] baseline = Pixels(view.Export());
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var color = (System.Windows.Controls.TextBox)typeof(SnapFusion.Editor.EditorView).GetField("colorBox", flags)!.GetValue(view)!;
        color.Text = "#ZZZZZZ";
        bool blocked = false;
        try { view.Export(); } catch (InvalidOperationException) { blocked = true; }
        checks["invalidEditorStyleBlocksExport"] = blocked;
        var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        color.RaiseEvent(key);
        checks["editorEscapeRestoresValidStyleAndPixels"] = key.Handled && Pixels(view.Export()).SequenceEqual(baseline);
        var cropMode = typeof(SnapFusion.Editor.EditorView).GetProperty("CropMode", flags)!;
        cropMode.SetValue(view, true);
        var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
        surface.GetType().GetField("cropPreview", flags)!.SetValue(surface, new SnapFusion.Editor.AnnotationRect(8, 8, 16, 16));
        int confirmations = 0;
        checks["pendingCropRequiresDiscardConfirmation"] = !window.ConfirmReplace(() => { confirmations++; return false; }) && confirmations == 1 && view.HasPendingEdits;
        // Own-source gesture arrangement avoids moving the system cursor or generating global input.
        var cancel = Descendants<System.Windows.Controls.Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc"));
        cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        checks["editorCancelExitsCropAndClearsPendingOnly"] = !(bool)cropMode.GetValue(view)! && !view.HasPendingEdits && Pixels(view.Export()).SequenceEqual(baseline);
        checks["cancelledEditorDoesNotPromptAgain"] = window.ConfirmReplace(() => false);
    }

    private static async Task VerifyEscapeRoutingAsync(WorkbenchWindow window, Dictionary<string, bool> checks, Dictionary<string, object> details)
    {
        var view = window.Editor!;
        // 探针在真实 App 进程里运行；完整集成期间其他测试窗口可能持有前台，
        // 使 WPF 输入绑定的判定环境不确定。这里只激活自有工作台窗口（不注入输入、不移动指针），
        // 把“空闲 Esc 到达宿主”的检验条件固定下来；激活结果单独记录，不据此跳过任何断言。
        window.Activate(); window.Focus();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        details["escapeRouting.workbenchIsActive"] = window.IsActive;
        details["escapeRouting.keyboardFocusWithin"] = window.IsKeyboardFocusWithin;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var surface = (UIElement)typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
        Guid? SelectedId() => (Guid?)surface.GetType().GetProperty("SelectedId")!.GetValue(surface);
        KeyEventArgs Escape(UIElement target)
        {
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(key); key.RoutedEvent = Keyboard.KeyDownEvent; target.RaiseEvent(key); return key;
        }
        int commands = 0;
        var command = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Escape).Command;
        ExecutedRoutedEventHandler observe = (_, e) => { if (e.Command == command) { commands++; e.Handled = true; } };
        window.AddHandler(CommandManager.PreviewExecutedEvent, observe);
        try
        {
            Descendants<Button>(view).Single(b => Equals(b.Content, "箭头")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Escape(surface);
            checks["escapeLeavesDrawingToolBeforeHost"] = typeof(SnapFusion.Editor.EditorView).GetProperty("Tool", flags)!.GetValue(view) is null && commands == 0 && !view.Document.CanUndo;
            var item = new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 32, 24) };
            view.Document.Add(item); surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]); string before = view.Document.ToJson();
            var combo = (ComboBox)typeof(SnapFusion.Editor.EditorView).GetField("thicknessBox", flags)!.GetValue(view)!;
            combo.IsDropDownOpen = true; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Escape(combo);
            checks["escapeClosesDropdownWithoutClearingSelection"] = !combo.IsDropDownOpen && SelectedId() == item.Id && commands == 0 && before == view.Document.ToJson();
            Escape(surface);
            checks["escapeClearsSelectionWithoutDiscardingDocument"] = SelectedId() is null && commands == 0 && before == view.Document.ToJson();
            Escape(surface);
            checks["idleEscapeReachesHostAndRetainsDirtyConfirmation"] = commands == 1 && before == view.Document.ToJson() && !window.ConfirmReplace(() => false);
            details["escapeRouting.idleCommands"] = commands;
            details["escapeRouting.idleDocumentUnchanged"] = before == view.Document.ToJson();
            details["escapeRouting.idleConfirmReplaceReturnedFalse"] = !window.ConfirmReplace(() => false);
        }
        finally { window.RemoveHandler(CommandManager.PreviewExecutedEvent, observe); window.SetImage(Fixture()); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    internal static BitmapSource Fixture()
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 360));
            string[] lines = ["SnapFusion OCR 2026", "屏幕截图 本地识别 中文测试", "离线优先 Offline First 12345"];
            for (int index = 0; index < lines.Length; index++)
                drawing.DrawText(new FormattedText(lines[index], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), 42, Brushes.Black, 1), new Point(30, 30 + index * 95));
        }
        var rendered = new RenderTargetBitmap(1000, 360, 96, 96, PixelFormats.Pbgra32); rendered.Render(visual);
        var bitmap = new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0); bitmap.Freeze(); return bitmap;
    }
    internal static byte[] Pixels(BitmapSource bitmap)
    { byte[] pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0); return pixels; }
    private static void SaveWindow(Window window, string path)
    {
        var rendered = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rendered.Render(window); ImageTransfer.Save(rendered, path);
    }
}
