using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App;

internal sealed partial class RecordingWindow : Window
{
    private readonly string root;
    private readonly RecordingTarget? target;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 10), MinHeight = 52 };
    private readonly TextBlock metrics = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 10) };
    private readonly ComboBox fps = new() { ItemsSource = new[] { 5, 10, 15, 30 }, SelectedItem = 10, MinWidth = 70 };
    private readonly ComboBox size = new() { ItemsSource = new[] { 1280, 1920, 4096 }, SelectedItem = 1280, MinWidth = 80 };
    private readonly CheckBox cursor = new() { Content = "录入鼠标指针", IsChecked = true,
        ToolTip = "部分系统可能漏录首帧指针。需要包含指针时，请检查录制输出；也可以关闭此选项。",
        VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
    private readonly ProgressBar progress = new() { Height = 12, Minimum = 0, Maximum = 100, Margin = new(0, 4, 0, 14) };
    private readonly Image preview = new() { Height = 100, Stretch = Stretch.Uniform, Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly ListBox jobs = new() { MinHeight = 100, MaxHeight = 170, Margin = new(0, 4, 0, 10) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Button start, pause, stop, gif, mp4, cancelEncoding, save, refresh, discard;
    private RecordingWorkerClient? client;
    private bool busy, suspended, closing, canClose, hiddenForRecording;
    private RecordingStatus current = new(true, RecordingState.Ready);
    internal Task PendingOperation { get; private set; } = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    internal RecordingStatus CurrentStatus => current;
    private bool polling;
    private (Button Button, object Label, Func<Task> Action)? requestedDuringPoll;
    internal bool BlocksUpdate => (busy && !polling) || current.State is
        RecordingState.Recording or RecordingState.Paused or RecordingState.Encoding or RecordingState.EncodingPaused;
    internal long CorePauseRequestedQpc { get; private set; }
    internal long CoreControlsHiddenQpc { get; private set; }
    internal long CorePauseCompletedQpc { get; private set; }
    private object? clientPauseDiagnostics;
    internal object CoreCaptureDiagnostics => new { CorePauseRequestedQpc, CoreControlsHiddenQpc, CorePauseCompletedQpc, Client = clientPauseDiagnostics };
    internal WindowWorkArea WorkAreaSizing { get; }

    public RecordingWindow(string root, RecordingTarget? target = null)
    {
        this.root = Path.GetFullPath(root); this.target = target;
        Title = "SnapFusion · 屏幕录制"; Width = 580; Height = 680; MinWidth = 520; MinHeight = 560;
        ShowActivated = false; UseLayoutRounding = true;
        var body = new StackPanel { Margin = new(22) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(UiLayout.PageTitle("屏幕录制"));
        body.Children.Add(new TextBlock { Text = target is null ? "恢复先前的录制，或从工作台选择新的区域 / 窗口。" :
            $"{(target.Kind == RecordingTargetKind.Window ? "窗口" : "区域")} · {target.Width} × {target.Height} 像素", TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 14) });
        var setupSection = UiLayout.Section(body, "录制设置");
        var settings = new WrapPanel(); setupSection.Children.Add(settings);
        AddField(settings, "帧率", fps); AddField(settings, "最长边", size); settings.Children.Add(cursor);
        var warning = UiLayout.Caption("建议先试录，检查首帧指针和背景颜色。出现异常可关闭“录入鼠标指针”。");
        cursor.Checked += (_, _) => warning.Visibility = Visibility.Visible;
        cursor.Unchecked += (_, _) => warning.Visibility = Visibility.Collapsed;
        if (target is not null) setupSection.Children.Add(warning);
        var recordingHelp = new TextBlock { Text = "最长 10 分钟 · 本机暂存合计上限 2 GiB · 每个导出文件上限 512 MiB\n无音频；GIF 为 256 色。", TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
        recordingHelp.FontSize=12; recordingHelp.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); setupSection.Children.Add(recordingHelp);
        var activeSection = UiLayout.Section(body, "录制与导出");
        activeSection.Children.Add(status); activeSection.Children.Add(metrics); activeSection.Children.Add(preview); activeSection.Children.Add(progress);
        AutomationProperties.SetName(preview, "实际录制画面预览");
        AutomationProperties.SetName(status, "录制状态"); AutomationProperties.SetName(progress, "编码进度");
        var controls = new WrapPanel(); activeSection.Children.Add(controls);
        start = AddButton(controls, "开始录制", () => StartAsync(false));
        trialButton = AddButton(controls, "试录 3 秒", () => StartAsync(true));
        trialButton.ToolTip = "仅在内存中预览首帧和短片，不写入录制暂存。";
        trialButton.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        AddTrialControls(activeSection);
        pause = AddButton(controls, "暂停", () => current.State == RecordingState.Paused
            ? BeginRecordingAsync(new(RecordingOperation.Resume))
            : CommandAsync(new(current.State == RecordingState.EncodingPaused ? RecordingOperation.Resume : RecordingOperation.Pause)));
        stop = AddButton(controls, "停止录制", () => CommandAsync(new(RecordingOperation.Stop)));
        start.Style = UiTheme.Style("PrimaryButton");
        UiTheme.SetButtonIcon(start, "video");
        var exports = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; activeSection.Children.Add(exports);
        gif = AddButton(exports, "导出 GIF", () => EncodeAsync(RecordingFormat.Gif));
        mp4 = AddButton(exports, "导出 MP4", () => EncodeAsync(RecordingFormat.Mp4));
        cancelEncoding = AddButton(exports, "取消编码", () => CommandAsync(new(RecordingOperation.CancelEncoding)));
        save = AddButton(exports, "另存为…", SaveAsync);
        var recoverySection = UiLayout.Section(body, "本机暂存与恢复");
        jobs.DisplayMemberPath = nameof(JobChoice.Label); recoverySection.Children.Add(jobs);
        jobs.SelectionChanged += (_, _) => UpdateControls();
        var recovery = new WrapPanel(); recoverySection.Children.Add(recovery);
        refresh = AddButton(recovery, "刷新列表", RefreshAsync);
        discard = AddButton(recovery, "删除所选暂存", DiscardAsync);
        discard.SetResourceReference(ForegroundProperty, "DangerBrush");
        var recoveryHelp = new TextBlock { Text = "关闭窗口停止录制并保留暂存，可稍后恢复。取消编码不删除原始帧；删除请用“删除所选暂存”。", TextWrapping = TextWrapping.Wrap };
        recoveryHelp.FontSize=12; recoveryHelp.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); recoverySection.Children.Add(recoveryHelp);
        SourceInitialized += (_, _) => { int disabled = 1; _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 3, ref disabled, sizeof(int)); PlaceOutsideTarget(); };
        Loaded += (_, _) => Run(RefreshAsync);
        timer.Tick += (_, _) =>
        {
            if (busy || closing || suspended || client is null || trialFrames.Count > 0) return;
            if (current.State is not (RecordingState.Recording or RecordingState.Encoding) &&
                !(current.IsTrial && current.State == RecordingState.Recorded && current.SampleCount > 0)) return;
            polling = true;
            _ = Run(PollAsync);
        };
        StateChanged += async (_, _) =>
        {
            if (hiddenForRecording && WindowState != WindowState.Minimized)
            {
                hiddenForRecording = false;
                // A restore during the status poll must still pause the exposed controls.
                while (busy && !closing) await PendingOperation;
                if (!closing && !suspended && current.State == RecordingState.Recording)
                    await Run(() => CommandAsync(new(RecordingOperation.Pause)));
            }
        };
        Closing += OnClosing;
        status.Text = "准备就绪。录制不会自动开始。"; UpdateControls(); timer.Start();
        WorkAreaSizing = new WindowWorkArea(this, _ => status.Text = "显示器工作区暂不可用，请手动调整窗口；录制暂存已保留。");
    }

    private static void AddField(Panel panel, string name, Control control)
    {
        UiLayout.Field(panel, name, control); AutomationProperties.SetName(control, name);
    }
    private Button AddButton(Panel parent, string label, Func<Task> action)
    {
        var button = new Button { Content = label, MinHeight = 38, Margin = new(0, 0, 8, 8), Padding = new(12, 6, 12, 6) };
        button.Click += (_, _) =>
        {
            if (polling && busy)
            {
                requestedDuringPoll ??= (button, button.Content, action);
                UpdateControls();
            }
            else _ = Run(action);
        };
        parent.Children.Add(button); return button;
    }
    private Task Run(Func<Task> action)
    {
        if (busy || closing) return Task.CompletedTask;
        return RegisteredUiOperation.Start(task => PendingOperation = task, () => RunAsync(action));
    }
    private async Task RunAsync(Func<Task> action)
    {
        busy = true; UpdateControls();
        try { await action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (client?.IsInterrupted == true) { current = client.Status; Render(); }
            else status.Text = ex is IOException ? "录制组件或本地存储不可用。已提交的帧保留，可刷新恢复列表后重试。" : "此操作未完成，暂存仍保留。请检查目标窗口或本地存储后重试。";
            if (client is not null && (client.IsInterrupted || client.ActiveProcessId is null))
            { await client.DisposeAsync(); client = null; }
        }
        finally { busy = polling = false; requestedDuringPoll = null; UpdateControls(); }
    }
    private async Task EnsureClientAsync()
    {
        if (client is not null && (client.IsInterrupted || client.ActiveProcessId is null))
        { await client.DisposeAsync(); client = null; }
        if (client is null) client = await RecordingWorkerClient.ConnectAsync(root);
    }
    private async Task CommandAsync(RecordingRequest request)
    {
        if (request.Operation is RecordingOperation.Encode or RecordingOperation.Discard) ResetTrial();
        await EnsureClientAsync();
        await client!.SendAsync(request); current = client.Status;
        if (current.IsTrial && current.State == RecordingState.Recorded && current.SampleCount > 0 &&
            !suspended && !closing && trialFrames.Count == 0)
            await ReceiveTrialAsync();
        if (current.IsTrial && current.State != RecordingState.Recording && hiddenForRecording && !suspended && !closing)
        {
            hiddenForRecording = false;
            WindowState = WindowState.Normal;
        }
        Render();
    }
    private async Task StartAsync(bool trial)
    {
        if (suspended || target is null) return;
        await EnsureClientAsync(); if (suspended || closing) return;
        ResetTrial();
        jobs.SelectedItem = null;
        await BeginRecordingAsync(new(trial ? RecordingOperation.StartTrial : RecordingOperation.Start, target, new((int)fps.SelectedItem, (int)size.SelectedItem, cursor.IsChecked == true)));
    }
    private async Task BeginRecordingAsync(RecordingRequest request)
    {
        bool minimizedForCapture = false;
        if (target?.Kind == RecordingTargetKind.Region)
        {
            if (!PlaceOutsideTarget())
            {
                hiddenForRecording = true; minimizedForCapture = true; WindowState = WindowState.Minimized;
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (suspended || closing || (minimizedForCapture && WindowState != WindowState.Minimized)) return;
            Marshal.ThrowExceptionForHR(DwmFlush());
        }
        if (suspended || closing) return;
        await CommandAsync(request);
        if (suspended && client is not null)
        { await client.PauseForCoreCaptureAsync(); current = client.Status; Render(); }
        else if (minimizedForCapture && WindowState != WindowState.Minimized && current.State == RecordingState.Recording)
            await CommandAsync(new(RecordingOperation.Pause));
    }
    private async Task PollAsync()
    {
        if (client is null || trialFrames.Count > 0) return;
        try { await CommandAsync(new(RecordingOperation.Status)); }
        finally { polling = false; }
        // Keep pause/stop responsive during a pipe round trip, but never turn a
        // queued command into its opposite if the underlying state has changed.
        if (requestedDuringPoll is not { } request || closing || suspended) return;
        requestedDuringPoll = null;
        busy = false; UpdateControls();
        bool valid = request.Button.IsEnabled && Equals(request.Button.Content, request.Label);
        busy = true; UpdateControls();
        if (valid) await request.Action();
    }
    private async Task RefreshAsync()
    {
        ResetTrial();
        await CommandAsync(new(RecordingOperation.List));
        Guid? selected = (jobs.SelectedItem as JobChoice)?.Job.Id;
        jobs.ItemsSource = current.Jobs?.Select(x => new JobChoice(x)).ToArray();
        if (selected is Guid value) jobs.SelectedItem = jobs.Items.Cast<JobChoice>().FirstOrDefault(x => x.Job.Id == value);
    }
    private Guid? SelectedId => (jobs.SelectedItem as JobChoice)?.Job.Id ?? current.JobId;
    private Task EncodeAsync(RecordingFormat format) => CommandAsync(new(RecordingOperation.Encode, JobId: SelectedId, Format: format));
    private Task DiscardAsync() => DiscardConfirmedAsync(() => MessageBox.Show(this,
        "删除这次录制的本机暂存与导出副本？已经另存到其他位置的文件会保留。", "删除暂存",
        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
    internal Task DiscardSelectedAsync(Func<bool> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        return Run(() => DiscardConfirmedAsync(confirm));
    }
    private async Task DiscardConfirmedAsync(Func<bool> confirm)
    {
        Guid? id = SelectedId; if (id is null) return;
        // Confirmation runs a nested message loop; an application exit may have started meanwhile.
        if (!confirm() || closing) return;
        await CommandAsync(new(RecordingOperation.Discard, JobId: id)); await RefreshAsync();
    }
    private Task SaveAsync() => SaveChosenExportAsync(extension =>
    {
        var dialog = new SaveFileDialog { FileName = "SnapFusion-recording" + extension, DefaultExt = extension, Filter = extension == ".gif" ? "GIF 动画|*.gif" : "MP4 视频|*.mp4", AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    });
    internal Task SaveExportToAsync(Func<string?> chooseFile)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        return Run(() => SaveChosenExportAsync(_ => chooseFile()));
    }
    private async Task SaveChosenExportAsync(Func<string, string?> chooseFile)
    {
        if (current.JobId is not Guid id || current.OutputFile is not ("recording.gif" or "recording.mp4")) return;
        string extension = Path.GetExtension(current.OutputFile);
        string? chosen = chooseFile(extension);
        if (chosen is null || closing) return;
        string source = Path.Combine(root, id.ToString("N"), current.OutputFile);
        string destination = Path.GetFullPath(chosen);
        if (destination.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请保存到录制暂存目录以外的位置。");
        status.Text = "正在保存导出文件…";
        await Task.Run(() => SaveExport(source, destination));
        status.Text = "录制文件已保存。本机暂存仍保留，可选中后删除。";
    }
    internal static void SaveExport(string source, string destination)
    {
        for (string? path = source; path is not null; path = Path.GetDirectoryName(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("RECORDING_REPARSE");
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > 512L * 1024 * 1024) throw new IOException("RECORDING_EXPORT_SIZE");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { input.CopyTo(output); output.Flush(true); }
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private void Render()
    {
        string stateText = current.State switch {
            RecordingState.Recording => "正在录制", RecordingState.Paused => "已暂停，暂停时间不会计入视频",
            RecordingState.Recorded => "录制已停止，可选择 GIF 或 MP4 导出", RecordingState.Encoding => current.TotalFrames == 0 ? "正在校验可恢复帧…" : "正在编码…",
            RecordingState.EncodingPaused => "编码已暂停，已完成的进度保留；点击“继续编码”恢复",
            RecordingState.Completed => "编码完成，点击“另存为…”保存文件", RecordingState.Failed => "录制或编码已中断，可从暂存恢复", RecordingState.Canceled => "暂存已删除", _ => "准备就绪" };
        if (current.IsTrial) stateText = current.State switch
        {
            RecordingState.Recording => "正在试录，3 秒后自动停止",
            RecordingState.Recorded when trialFrames.Count > 0 => "试录完成，当前显示首帧。可回放检查指针和背景，本次不保存",
            RecordingState.Recorded => "试录已停止，未采集到画面，请重试",
            _ => "试录已中断，请检查录制目标"
        };
        status.Text = stateText + (current.ErrorCode is null ? "。" : "。" + ErrorText(current.ErrorCode));
        metrics.Text = $"{TimeSpan.FromTicks(current.DurationTicks):mm\\:ss} · {current.Width} × {current.Height} · 已录 {current.FrameCount} 帧 · 跳过 {current.DroppedFrames} 帧 · 暂存 {current.StoredBytes / 1048576d:F1} MiB";
        if (current.RemainingStorageBytes is { } remaining)
            metrics.Text += $"\n剩余时长 {TimeSpan.FromTicks(Math.Max(0, 600 * TimeSpan.TicksPerSecond - current.DurationTicks)):mm\\:ss} · 暂存剩余额度 {remaining / 1048576d:F1} MiB";
        progress.IsIndeterminate = current.State == RecordingState.Encoding && current.TotalFrames == 0;
        progress.Value = current.TotalFrames > 0 ? 100d * current.EncodedFrames / current.TotalFrames : 0;
        if (trialFrames.Count > 0) ShowTrialFrame(0);
        else if (current.PreviewBgra32 is not null)
        {
            byte[] bytes = Convert.FromBase64String(current.PreviewBgra32);
            try
            {
                var image = BitmapSource.Create(current.PreviewWidth, current.PreviewHeight, 96, 96, PixelFormats.Bgra32, null, bytes, current.PreviewWidth * 4);
                image.Freeze(); preview.Source = image; preview.Visibility = Visibility.Visible;
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
        }
        else { preview.Source = null; preview.Visibility = Visibility.Collapsed; }
        if (!current.Success) status.Text = ErrorText(current.ErrorCode);
        UpdateControls();
    }
    private static string ErrorText(string? code) => code switch {
        "WORKER_INTERRUPTED" => "录制组件已中断，已提交帧保留。点击“刷新列表”可恢复导出，也可重新开始录制。",
        "TARGET_CHANGED" => "目标尺寸或屏幕布局已改变，请停止并重新选择。",
        "TARGET_UNAVAILABLE" => "目标窗口已关闭、隐藏或最小化。已提交帧保留。",
        "CAPTURE_NO_FRAME" => "5 秒内未收到可用画面，本次尚未录入有效帧。请检查桌面会话并重新选择目标；若不需要录入鼠标，区域录制也可关闭“录入鼠标指针”后重试。",
        "CURSOR_CAPTURE_UNAVAILABLE" => "当前环境无法可靠采集鼠标指针。可关闭“录入鼠标指针”后重试。",
        "CURSOR_CAPTURE_LOST" => "鼠标指针采集已中断，已录帧保留。请重新选择录制目标，或关闭“录入鼠标指针”后重试。",
        string value when value.StartsWith("MP4_ENCODER_FAILED", StringComparison.Ordinal) => "系统 MP4 编码不可用或失败，可改用 GIF；原始帧保留。错误代码：" + value,
        "STORAGE_BUSY" => "录制文件正被占用。请等待其他操作结束，再刷新列表并重试导出；已提交帧保留。",
        "STORAGE_IO" or "STORAGE_ACCESS" or "OUTPUT_LIMIT" => "存储空间、写入权限或容量上限阻止了操作；已提交帧保留。",
        "RECOVERY_JOB_LIMIT" => "暂存已达到 50 次，请删除不再需要的录制。",
        "RECORDING_BUSY" => "请先停止当前录制或取消当前编码。",
        "INTERRUPTED_LAST_DURATION_ESTIMATED" => "已恢复确认帧；中断前最后一帧时长按录制帧率估计。",
        "INCOMPLETE_CONFIRMED_PREFIX" => "已恢复损坏位置之前的连续有效帧。",
        _ => "操作未完成，已提交的暂存仍可在恢复列表中检查。" };
    private void UpdateControls()
    {
        bool enabled = (!busy || (polling && requestedDuringPoll is null)) && !closing && !suspended;
        bool active = current.State is RecordingState.Recording or RecordingState.Paused;
        bool encoding = current.State is RecordingState.Encoding or RecordingState.EncodingPaused;
        start.IsEnabled = enabled && target is not null && !active && !encoding;
        trialButton.IsEnabled = start.IsEnabled;
        stop.IsEnabled = enabled && active; pause.IsEnabled = enabled && (active && !current.IsTrial || encoding);
        pause.Content = current.State switch { RecordingState.Paused => "继续录制", RecordingState.EncodingPaused => "继续编码", RecordingState.Encoding => "暂停编码", _ => "暂停" };
        bool recoverable = jobs.SelectedItem is JobChoice choice ? choice.Job.FrameCount > 0 && !choice.Job.Active : current.FrameCount > 0;
        gif.IsEnabled = mp4.IsEnabled = enabled && !active && !encoding && SelectedId is not null && recoverable;
        cancelEncoding.IsEnabled = enabled && encoding;
        save.IsEnabled = enabled && current.State == RecordingState.Completed && current.OutputFile is not null;
        refresh.IsEnabled = enabled; discard.IsEnabled = enabled && !active && !encoding && SelectedId is not null;
        fps.IsEnabled = size.IsEnabled = cursor.IsEnabled = enabled && !active && !encoding;
    }
    private bool PlaceOutsideTarget()
    {
        if (target is null || target.Kind == RecordingTargetKind.Window) return true;
        var bounds = new PixelRect(target.Left, target.Top, target.Width, target.Height);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var actual)) return false;
        bool IsClear(PanelRect rect) => rect.Right + 32 <= bounds.X || rect.Bottom + 32 <= bounds.Y ||
            rect.Left >= bounds.Right + 32 || rect.Top >= bounds.Bottom + 32;
        int w = actual.Right - actual.Left, h = actual.Bottom - actual.Top;
        if (w <= 0 || h <= 0) return false;
        if (IsClear(actual)) return true;
        if (WindowState != WindowState.Normal) return false;
        foreach (var display in new DisplayGeometryService().GetDisplays())
        {
            PixelRect area = display.WorkingArea;
            foreach (var p in new[] { new PixelPoint(area.X, area.Y), new PixelPoint(area.Right - w, area.Y), new PixelPoint(area.X, area.Bottom - h), new PixelPoint(area.Right - w, area.Bottom - h) })
            {
                if (w > area.Width || h > area.Height) continue;
                bool separated = p.X + w + 32 <= bounds.X || p.Y + h + 32 <= bounds.Y || p.X >= bounds.Right + 32 || p.Y >= bounds.Bottom + 32;
                if (!separated) continue;
                if (SetWindowPos(hwnd, 0, p.X, p.Y, 0, 0, 0x0015) &&
                    GetWindowRect(hwnd, out actual) && IsClear(actual)) return true;
            }
        }
        return false;
    }
    public async Task SuspendForCoreCaptureAsync(TimeSpan? pauseTimeout = null)
    {
        playback.Stop();
        suspended = true;
        var pausingClient = client;
        clientPauseDiagnostics = null;
        CoreControlsHiddenQpc = CorePauseCompletedQpc = 0;
        CorePauseRequestedQpc = Stopwatch.GetTimestamp();
        Task pendingPause = pausingClient?.PauseForCoreCaptureAsync(pauseTimeout) ?? Task.CompletedTask;
        try
        {
            Hide(); UpdateControls();
            CoreControlsHiddenQpc = Stopwatch.GetTimestamp();
        }
        finally
        {
            // Even a failed Hide must observe the already-started bounded request.
            await pendingPause;
            if (pausingClient is not null && trialFrames.Count == 0) current = pausingClient.Status;
            CorePauseCompletedQpc = Stopwatch.GetTimestamp();
            clientPauseDiagnostics = pausingClient?.CorePauseDiagnostics;
        }
    }
    public void ResumeAfterCoreCapture()
    {
        if (closing) return;
        suspended = false;
        if (current.IsTrial && current.State != RecordingState.Recording && hiddenForRecording)
        {
            hiddenForRecording = false;
            WindowState = WindowState.Normal;
        }
        Show(); Render();
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true; if (closing) return;
        closing = true; timer.Stop(); ResetTrial(); UpdateControls(); CleanupTask = CloseAsync();
    }
    private async Task CloseAsync()
    {
        // Closing must return before the final Close, including an idle/unshown window.
        await Dispatcher.Yield();
        try
        {
            await PendingOperation;
            if (client is not null)
            {
                try { await client.SendAsync(new(RecordingOperation.Shutdown)); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { }
                await client.DisposeAsync(); client = null;
            }
        }
        finally { canClose = true; Close(); }
    }
    private sealed record JobChoice(RecordingJobSummary Job)
    { public string Label => Job.Warning is "INVALID_MANIFEST" or "DISCARD_INCOMPLETE" ?
        $"{(Job.Warning == "INVALID_MANIFEST" ? "清单损坏" : "上次删除未完成")} · 可选择后删除" :
        $"{Job.CreatedAtUtc.LocalDateTime:MM-dd HH:mm:ss} · {Job.Width}×{Job.Height} · {Job.FrameCount} 帧{(Job.Active ? " · 使用中" : Job.Warning is null ? "" : " · 可恢复")}"; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)] private struct PanelRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out PanelRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
