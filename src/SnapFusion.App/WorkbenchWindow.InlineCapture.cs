using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow
{
    private string? lastQuickAnnotationColor;
    private double? lastQuickAnnotationWidth;
    private string? lastQuickPinnedTools;
    private DispatcherOperation? nextEditorPreparation;
    private QuickEditWindow? idleEditor;
    private readonly DispatcherTimer idleEditorExpiry = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };

    internal async Task<InlineEditOutcome> RunInlineEdit(CaptureFrame source, PixelRect region,
        CancellationToken cancellationToken = default, string? sourceApp = null, Func<bool>? confirm = null,
        CaptureOverlayWindow? selectionHandoff = null, QuickEditWindow? preparedWindow = null,
        Action? restoreFocusAfterCopy = null, CaptureDisplayLayout? captureLayout = null)
    {
        CaptureSession session;
        try { session = new CaptureSession(source, region); }
        catch { preparedWindow?.CancelSession(); throw; }
        QuickEditWindow? quick = preparedWindow;
        var services = CreateQuickEditServices(session, () => quick, sourceApp, confirm, restoreFocusAfterCopy: restoreFocusAfterCopy, captureLayout: captureLayout);
        try
        {
            if (quick is null) quick = new QuickEditWindow(session, services);
            else quick.BindPreparedSession(session, services);
            quick.Owner = this;
        }
        catch { quick?.CancelSession(); session.Close(); throw; }
        activeQuickEdit = quick;
        void Invalidate(object? sender, EventArgs args) => history.InvalidatePending(session.Id);
        session.Document.Changed += Invalidate;
        // Register before Show: native activation can reenter cancellation or application exit.
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        quickEditCleanup = cleanup.Task;
        try
        {
            // RunAsync performs Show synchronously. Retire the old overlay only
            // after the new HWND exists, before waiting for any editing/output.
            Task<InlineEditOutcome> editing = selectionHandoff is null
                ? quick.RunAsync(cancellationToken)
                : selectionHandoff.HandoffRegion(() => quick.RunAsync(cancellationToken), presentFirst: preparedWindow is not null);
            selectionHandoff = null; // Do not retain the retired full-desktop bitmap while editing.
            return await editing;
        }
        finally
        {
            try { quick.CancelSession(); await quick.CleanupTask; }
            finally
            {
                session.Document.Changed -= Invalidate;
                if (ReferenceEquals(activeQuickEdit, quick)) activeQuickEdit = null;
                cleanup.TrySetResult();
            }
        }
    }

    private async Task SaveQuickAnnotationStyleAsync()
    {
        if (settingsStore.IsReadOnly || (lastQuickAnnotationColor is null && lastQuickAnnotationWidth is null && lastQuickPinnedTools is null)) return;
        var updated = settings with
        {
            QuickAnnotationColor = lastQuickAnnotationColor ?? settings.QuickAnnotationColor,
            QuickAnnotationWidth = lastQuickAnnotationWidth ?? settings.QuickAnnotationWidth,
            QuickToolbarPinnedTools = lastQuickPinnedTools ?? settings.QuickToolbarPinnedTools
        };
        if (updated == settings) return;

        try { await Task.Run(() => settingsStore.Save(updated)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            diagnostics.Write(DiagnosticEventCode.ConfigurationFailed, error);
        }
    }

    // A rapid second selection can finish before the ordinary delayed prewarm.
    // Queue one disposable shell after editing, without retaining the previous image.
    private void ScheduleNextEditor(PixelPoint origin, IReadOnlyList<CaptureWarning> warnings)
    {
        if (exiting || Dispatcher.HasShutdownStarted || idleEditor is not null || nextEditorPreparation is not null) return;
        var seed = new CaptureFrame(origin, 1, 1, 4, [0, 0, 0, 255], warnings);
        nextEditorPreparation = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            nextEditorPreparation = null;
            if (capturing || exiting || Dispatcher.HasShutdownStarted) return;
            try
            {
                var shell = CreateEditorShell(seed, owned: false);
                if (exiting || capturing) { shell.CancelSession(); return; }
                idleEditor = shell;
                shell.Closed += IdleEditorClosed;
                idleEditorExpiry.Tick += ExpireIdleEditor;
                idleEditorExpiry.Start();
            }
            catch (Exception error) when (error is not OutOfMemoryException) { ReleaseIdleEditor(); }
        }));
    }

    private void ExpireIdleEditor(object? sender, EventArgs e) => ReleaseIdleEditor();
    private void IdleEditorClosed(object? sender, EventArgs e) => DetachIdleEditor();

    private QuickEditWindow? DetachIdleEditor()
    {
        nextEditorPreparation?.Abort();
        nextEditorPreparation = null;
        idleEditorExpiry.Stop();
        idleEditorExpiry.Tick -= ExpireIdleEditor;
        var editor = idleEditor;
        idleEditor = null;
        if (editor is not null) editor.Closed -= IdleEditorClosed;
        return editor;
    }

    private void ReleaseIdleEditor() => DetachIdleEditor()?.CancelSession();

    private QuickEditWindow? TakeIdleEditor(CaptureFrame frame)
    {
        var editor = DetachIdleEditor();
        if (editor is null) return null;
        if (editor.CanBindPlaceholder(frame, lastQuickAnnotationColor ?? settings.QuickAnnotationColor,
            lastQuickAnnotationWidth ?? settings.QuickAnnotationWidth, lastQuickPinnedTools ?? settings.QuickToolbarPinnedTools))
            return editor;
        editor.CancelSession();
        return null;
    }

    private QuickEditWindow PrepareInlineEditor(CaptureFrame frame)
    {
        if (TakeIdleEditor(frame) is { } cached)
        {
            try { cached.Owner = this; return cached; }
            catch { cached.CancelSession(); throw; }
        }
        // The hidden shell needs control/layout preparation, not a full desktop
        // background tiled around a one-pixel selection. BindPreparedSession replaces
        // this private seed with the actual frozen frame before the editor is shown.
        var seedFrame = frame.Crop(new PixelRect(frame.Bounds.X, frame.Bounds.Y, 1, 1));
        return CreateEditorShell(seedFrame, owned: true);
    }

    private QuickEditWindow CreateEditorShell(CaptureFrame seedFrame, bool owned)
    {
        var seed = new CaptureSession(seedFrame, seedFrame.Bounds);
        QuickEditWindow? prepared = null;
        try
        {
            prepared = new QuickEditWindow(seed, CreateQuickEditServices(seed, () => prepared));
            if (owned) prepared.Owner = this;
            prepared.PrepareNativeSurface();
            return prepared;
        }
        catch { prepared?.CancelSession(); seed.Close(); throw; }
    }

    internal QuickEditServices CreateQuickEditServices(CaptureSession session, Func<Window?> owner,
        string? sourceApp = null, Func<bool>? confirm = null,
        Func<BitmapSource, CancellationToken, Task>? copy = null,
        Func<BitmapSource, PixelPoint, CancellationToken, Task>? pin = null,
        Func<Window?, string?>? chooseFile = null,
        Func<BitmapSource, string, CancellationToken, Task>? save = null,
        Action? restoreFocusAfterCopy = null, CaptureDisplayLayout? captureLayout = null)
    {
        return new QuickEditServices
        {
            AiWorkspace = GetScreenshotAi,
            RestoreFocusAfterCopy = restoreFocusAfterCopy,
            CopyAsync = (bitmap, token) => OutputAsync(bitmap, token, async operation =>
            {
                if (copy is not null) await copy(bitmap,operation);
                else await CopyWithFeedbackAsync(bitmap, operation, deferred:true);
                return true;
            }),
            InitialAnnotationColor = lastQuickAnnotationColor ?? settings.QuickAnnotationColor,
            InitialAnnotationWidth = lastQuickAnnotationWidth ?? settings.QuickAnnotationWidth,
            RememberAnnotationColor = color => lastQuickAnnotationColor = color,
            RememberAnnotationWidth = width => lastQuickAnnotationWidth = width,
            InitialPinnedTools = lastQuickPinnedTools ?? settings.QuickToolbarPinnedTools,
            RememberPinnedTools = names => lastQuickPinnedTools = names,
            PinAsync = (bitmap, origin, token) => OutputAsync(bitmap, token, async operation =>
            {
                operation.ThrowIfCancellationRequested();
                if (pin is not null) await pin(bitmap, origin, operation);
                else pins.Create(bitmap, origin);
                return true;
            }),
            SaveAsync = async (bitmap, token) =>
            {
                bool saved = false;
                await OutputAsync(bitmap, token, async operation =>
                {
                    string? path;
                    if (chooseFile is not null) path = chooseFile(owner());
                    else
                    {
                        var dialog = new Microsoft.Win32.SaveFileDialog
                        {
                            Filter = "PNG 图片|*.png|JPEG 图片|*.jpg", FileName = ComposeDefaultSaveFileName(),
                            OverwritePrompt = true, AddExtension = true
                        };
                        path = dialog.ShowDialog(owner() ?? this) == true ? dialog.FileName : null;
                    }
                    operation.ThrowIfCancellationRequested();
                    if (path is null) return false;
                    await (save ?? ImageTransfer.SaveAsync)(bitmap, path, operation);
                    saved = true;
                    return true;
                });
                return saved ? null : "已取消保存，当前编辑保留。";
            },
            ConfirmAdvancedAsync = token =>
            {
                token.ThrowIfCancellationRequested();
                bool accepted = ConfirmReplace(confirm ?? (() => MessageBox.Show(owner() ?? this,
                    "工作台有尚未输出的编辑。继续将替换工作台图片；取消可返回当前快捷编辑。",
                    "进入高级编辑？", MessageBoxButton.OKCancel, MessageBoxImage.Question,
                    MessageBoxResult.Cancel) == MessageBoxResult.OK));
                if (accepted)
                {
                    token.ThrowIfCancellationRequested();
                    // Acceptance and replacement share one dispatcher turn. Do not leave a gap
                    // between validating the old editor and installing the already-reviewed session.
                    SetImage(ImageTransfer.ToBitmap(session.Region), session.Selection.Origin,
                        sessionId: session.Id, sourceApp: sourceApp, document: session.Document, captureLayout: captureLayout);
                    if (session.Document.HasEdits) editRevision = 1;
                }
                return Task.FromResult(accepted);
            }
        };

        async Task OutputAsync(BitmapSource bitmap, CancellationToken token, Func<CancellationToken, Task<bool>> output)
        {
            token.ThrowIfCancellationRequested();
            if (exiting) throw new OperationCanceledException("应用正在退出。", token);
            int revision = session.Revision;
            PixelRect outputBounds = session.OutputBounds;
            long policy = editablePolicyVersion;
            bool keepEditable = retainEditable.IsChecked == true && retainEditable.IsEnabled;
            retainEditable.IsChecked = false;
            BitmapSource? original = keepEditable ? ImageTransfer.ToBitmap(session.Region) : null;
            string? annotations = keepEditable ? session.Document.ToJson() : null;
            await TrackOutputAsync(async operation =>
            {
                operation.Token.ThrowIfCancellationRequested();
                if (!await output(operation.Token)) return;
                RememberSuccessfulCapture(outputBounds, captureLayout);
                // A successful side effect stays successful even if cancellation arrives afterwards.
                // Only its matching, still-current document version may be retained in history.
                if (!exiting && session.Revision == revision)
                    QueueHistoryOutput(bitmap, session.Id, "capture", sourceApp,
                        policy == editablePolicyVersion ? original : null,
                        policy == editablePolicyVersion ? annotations : null);
            }, token);
        }
    }
}
