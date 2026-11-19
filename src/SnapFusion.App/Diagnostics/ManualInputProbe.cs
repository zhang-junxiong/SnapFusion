using System.Diagnostics;
using System.IO;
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
using SnapFusion.Editor;

namespace SnapFusion.App.Diagnostics;

/// <summary>
/// A manual-input fixture. It observes this process's actual WPF input stream;
/// it never synthesizes keys, text compositions, editor commands or gestures.
/// </summary>
internal static class ManualInputProbe
{
    internal static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("MANUAL_INPUT_EVIDENCE_EXISTS");
        Directory.CreateDirectory(directory);
        var elapsed = Stopwatch.StartNew();
        DateTimeOffset started = DateTimeOffset.UtcNow;
        using var events = new StreamWriter(new FileStream(Path.Combine(directory, "input-events.jsonl"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        byte[] pixels = new byte[960 * 600 * 4]; Array.Fill(pixels, (byte)255);
        var original = BitmapSource.Create(960, 600, 96, 96, PixelFormats.Bgra32, null, pixels, 960 * 4);
        original.Freeze(); SavePng(original, Path.Combine(directory, "source.png"));
        var editor = new EditorView(original);
        Rect workArea = SystemParameters.WorkArea;
        double fixtureWidth = Math.Min(1200, workArea.Width), fixtureHeight = Math.Min(820, workArea.Height);
        var window = new Window
        {
            Title = "SnapFusion · 手工输入验收", Width = fixtureWidth, Height = fixtureHeight,
            MinWidth = Math.Min(760, fixtureWidth), MinHeight = Math.Min(500, fixtureHeight),
            Left = workArea.Left + (workArea.Width - fixtureWidth) / 2,
            Top = workArea.Top + (workArea.Height - fixtureHeight) / 2,
            WindowStartupLocation = WindowStartupLocation.Manual, UseLayoutRounding = true
        };
        var body = new DockPanel();
        var instructions = new TextBlock
        {
            Text = "独立验收画布 · 用文字工具输入中文，完成后点击画布测试 Ctrl+Z / Ctrl+Y。关闭窗口保存证据。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 10, 16, 10)
        };
        DockPanel.SetDock(instructions, Dock.Top); body.Children.Add(instructions); body.Children.Add(editor); window.Content = body;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        string stopReason = "window-closed";
        string? failure = null, observedCommand = null;
        long sequence = 0, commandSequence = 0;
        int compositionStarts = 0, compositionUpdates = 0, compositionCommits = 0;
        int keyDowns = 0, documentChanges = 0, undoChanges = 0, redoChanges = 0;
        int undoKeyDowns = 0, redoKeyDowns = 0;
        int taskbarVisibleDialogs = 0;
        bool finished = false, pendingEditsAtClose = false;
        var changes = new List<object>();

        void Write(string kind, object data)
        {
            if (failure is not null) return;
            try
            {
                if (++sequence > 100_000) { failure = "MANUAL_INPUT_EVENT_LIMIT"; return; }
                events.WriteLine(JsonSerializer.Serialize(new
                { sequence, utc = DateTimeOffset.UtcNow, elapsedMs = elapsed.Elapsed.TotalMilliseconds, kind, data }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { failure = error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        }

        void Finish(string reason)
        {
            if (finished) return;
            finished = true; stopReason = reason; timer.Stop();
            // Owned text dialogs must leave their modal loop before the editor closes.
            foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            window.Close();
        }

        void ObserveInput(object sender, ProcessInputEventArgs args)
        {
            var input = args.StagingItem.Input;
            string routedEvent = input.RoutedEvent?.Name ?? string.Empty;
            if (input is KeyEventArgs key && (routedEvent == "PreviewKeyDown" || routedEvent == "PreviewKeyUp"))
            {
                bool down = routedEvent == "PreviewKeyDown";
                ModifierKeys modifiers = Keyboard.Modifiers;
                if (down)
                {
                    keyDowns++;
                    if ((modifiers & ModifierKeys.Control) != 0 && key.Key == Key.Z) undoKeyDowns++;
                    if ((modifiers & ModifierKeys.Control) != 0 && key.Key == Key.Y) redoKeyDowns++;
                }
                Write("key", new
                {
                    routedEvent, key = key.Key.ToString(), systemKey = key.SystemKey.ToString(),
                    imeProcessedKey = key.ImeProcessedKey.ToString(), modifiers = modifiers.ToString(), key.IsRepeat,
                    source = SourceName(key.OriginalSource), focused = SourceName(Keyboard.FocusedElement),
                    language = InputLanguageManager.Current.CurrentInputLanguage.Name, key.Timestamp
                });
            }
            if (input is not TextCompositionEventArgs text || !routedEvent.StartsWith("PreviewTextInput", StringComparison.Ordinal)) return;
            string phase = routedEvent switch
            {
                "PreviewTextInputStart" => "start", "PreviewTextInputUpdate" => "update", "PreviewTextInput" => "commit", _ => "other"
            };
            if (phase == "start") compositionStarts++;
            else if (phase == "update") compositionUpdates++;
            else if (phase == "commit") compositionCommits++;
            Write("composition", new
            {
                phase, routedEvent, text.Text, text.SystemText, text.ControlText,
                compositionText = text.TextComposition.CompositionText,
                systemCompositionText = text.TextComposition.SystemCompositionText,
                compositionType = text.TextComposition.GetType().FullName,
                source = SourceName(text.OriginalSource), focused = SourceName(Keyboard.FocusedElement),
                language = InputLanguageManager.Current.CurrentInputLanguage.Name, text.Timestamp
            });
        }

        void ObserveCommand(object sender, ExecutedRoutedEventArgs args)
        {
            observedCommand = args.Command is RoutedCommand command ? command.Name : args.Command.GetType().Name;
            long commandId = ++commandSequence;
            Write("command", new { commandId, command = observedCommand, source = SourceName(args.OriginalSource) });
            _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            { if (commandSequence == commandId) observedCommand = null; }));
        }

        void DocumentChanged(object? sender, EventArgs args)
        {
            documentChanges++;
            if (observedCommand == "Undo") undoChanges++;
            if (observedCommand == "Redo") redoChanges++;
            string json = editor.Document.ToJson();
            var change = new
            {
                change = documentChanges, commandId = observedCommand is null ? (long?)null : commandSequence,
                command = observedCommand, elapsedMs = elapsed.Elapsed.TotalMilliseconds,
                hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
                itemCount = editor.Document.Items.Count, editor.Document.CanUndo, editor.Document.CanRedo,
                document = JsonSerializer.Deserialize<JsonElement>(json)
            };
            changes.Add(change); Write("document-change", change);
        }

        window.AddHandler(CommandManager.PreviewExecutedEvent, new ExecutedRoutedEventHandler(ObserveCommand), true);
        editor.Document.Changed += DocumentChanged;
        InputManager.Current.PreProcessInput += ObserveInput;
        window.Closing += (_, _) =>
        {
            pendingEditsAtClose = editor.HasPendingEdits;
            Write("closing", new { stopReason, pendingEditsAtClose, itemCount = editor.Document.Items.Count });
        };
        window.Closed += (_, _) => { finished = true; timer.Stop(); closed.TrySetResult(); };
        timer.Tick += (_, _) =>
        {
            if (failure is not null) Finish("evidence-write-failure");
            else if (File.Exists(Path.Combine(directory, "STOP"))) Finish("stop-file");
            else if (elapsed.Elapsed >= TimeSpan.FromSeconds(1200)) Finish("1200-second-timeout");
            else
            {
                // The computer-use bridge lists taskbar windows. Expose only this
                // fixture's real owned text dialog; do not replace it, inject input,
                // change focus or alter the production dialog's implementation.
                foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray())
                {
                    if (!child.IsVisible || child.ShowInTaskbar || child.Title != "输入标注文字") continue;
                    child.ShowInTaskbar = true; taskbarVisibleDialogs++;
                    Write("owned-dialog-taskbar-bridge", new
                    { child.Title, handle = new WindowInteropHelper(child).Handle.ToInt64(), child.ShowInTaskbar });
                }
            }
        };
        try
        {
            window.Show(); timer.Start();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Write("ready", new { processId = Environment.ProcessId, inputLanguage = InputLanguageManager.Current.CurrentInputLanguage.Name });
            await File.WriteAllTextAsync(Path.Combine(directory, "ready.json"), JsonSerializer.Serialize(new
            {
                processId = Environment.ProcessId, handle = new WindowInteropHelper(window).Handle.ToInt64(), started,
                stopFile = Path.Combine(directory, "STOP"), timeoutSeconds = 1200,
                scope = "Isolated EditorView; actual WPF input observations only; no input injection, user configuration or clipboard access."
            }, new JsonSerializerOptions { WriteIndented = true }));
            await closed.Task;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { failure ??= error.GetType().Name + ":" + error.HResult.ToString("X8"); Finish("fixture-failure"); }
        finally
        {
            timer.Stop(); InputManager.Current.PreProcessInput -= ObserveInput;
            editor.Document.Changed -= DocumentChanged;
            window.RemoveHandler(CommandManager.PreviewExecutedEvent, new ExecutedRoutedEventHandler(ObserveCommand));
        }

        string? exportHash = null;
        int exportWidth = 0, exportHeight = 0;
        try
        {
            // Render only committed state. Export() would commit UI fields and would
            // make the fixture itself alter the result of a manual-input test.
            string documentJson = editor.Document.ToJson();
            await File.WriteAllTextAsync(Path.Combine(directory, "annotations.json"), documentJson);
            var image = new AnnotationRenderer(original).Render(editor.Document);
            exportWidth = image.PixelWidth; exportHeight = image.PixelHeight;
            string output = Path.Combine(directory, "committed-result.png"); SavePng(image, output);
            exportHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(output)));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { failure ??= error.GetType().Name + ":" + error.HResult.ToString("X8"); }
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        {
            started, finished = DateTimeOffset.UtcNow, elapsedSeconds = elapsed.Elapsed.TotalSeconds, stopReason, failure,
            keyDowns, undoKeyDowns, redoKeyDowns, compositionStarts, compositionUpdates, compositionCommits,
            documentChanges, undoChanges, redoChanges, pendingEditsAtClose, taskbarVisibleDialogs,
            finalItems = editor.Document.Items, editor.Document.CanUndo, editor.Document.CanRedo,
            exportWidth, exportHeight, exportHash, changes,
            requiresManualReview = true,
            scope = "Observed real WPF keyboard/composition events and committed editor state. The fixture exposes its owned text dialog in the taskbar for computer-use addressing without changing its input implementation. A committed text event alone does not prove native IME candidate interaction. Review start/update/commit events plus visible candidate selection; undo/redo counts reflect document changes, not injected commands. No user settings, clipboard, global hotkeys or input synthesis."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

    private static string SourceName(object? source) => source switch
    {
        FrameworkElement element => element.GetType().Name + (string.IsNullOrEmpty(element.Name) ? "" : ":" + element.Name),
        null => "none", _ => source.GetType().Name
    };

    private static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); encoder.Save(file);
    }
}
