using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;

namespace SnapFusion.App;

/// <summary>One bounded scroll session. Pausing drains work; cancelling discards it.</summary>
internal sealed class ScrollCaptureWindow : Window
{
    private const int StabilitySampleLimit = 8;
    private static readonly TimeSpan StabilityTimeout = TimeSpan.FromSeconds(2);
    private readonly ScrollWindowOperations operations;
    private readonly SnapFusion.Core.Geometry.PixelRect selectionBounds;
    private readonly Action<BitmapSource> completed;
    private readonly Func<bool> canDeliverOutput;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock dimensions = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Image preview = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly Grid previewArea = new();
    private readonly Canvas viewportGuide = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Border viewportMark = new() { BorderBrush = Brushes.DeepSkyBlue,
        BorderThickness = new Thickness(2), Visibility = Visibility.Collapsed };
    private readonly System.Windows.Shapes.Line seamMark = new()
    { Stroke = Brushes.DarkOrange, StrokeThickness = 3, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly DockPanel recoveryPanel = new() { Width = 228, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock recoveryHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Image recoverySample = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private ScrollRecoveryStrip? acceptedStrip;
    private readonly Stack<ScrollRecoveryStrip> previousStrips = new();
    private double? rejectedSeam;
    private readonly CheckBox horizontalMode = new() { Content = "横向长截图（向右滚动，支持冻结列）", Margin = new Thickness(0, 4, 0, 6) };
    private bool Horizontal => horizontalMode.IsChecked == true;
    private string AxisUnit => Horizontal ? "列" : "行";
    private readonly List<byte[]> acceptedDigests = [];
    private readonly Button follow;
    private readonly Button undoFrame;
    private readonly CheckBox detectBands = new() { Content = "保守检测固定顶部和底部", IsChecked = true, Margin = new Thickness(0, 6, 0, 6) };
    private readonly CheckBox manualMode = new() { Content = "手工拼接：逐帧记录，接缝行数自行调整", IsChecked = false, Margin = new Thickness(0, 6, 0, 6) };
    private readonly StackPanel seamPanel = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox headerRows = new() { Text = "0", Width = 68, MaxLength = 6, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox footerRows = new() { Text = "0", Width = 68, MaxLength = 6, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button start;
    private readonly Button append;
    private readonly Button automatic;
    private readonly Button pause;
    private readonly Button finish;
    private readonly Button save;
    private readonly Button reset;
    private readonly Button cancel;
    private CaptureFrame? firstFrame;
    private IScrollWindowSession? session;
    private BitmapSource? finalImage;
    private bool busy;
    private bool runningAutomatically;
    private enum OutputRequest { None, Save, Finish }
    private OutputRequest requestedOutput;
    private bool sessionBroken;
    private bool suspended;
    private bool collecting;
    private bool captureHidden;
    private int captureGeneration;
    private ManualStitchSession? manualSession;
    private int lastSeamCount = -1;
    private readonly Dictionary<int, int> pendingSeamAdjustments = new();
    private readonly List<(Slider Slider, TextBlock Value)> seamControls = [];
    private readonly List<Button> seamActions = [];
    private bool synchronizingSeams;
    private bool closed;
    private bool outputDelivered;

    internal Task PendingOperation { get; private set; } = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    internal WindowWorkArea WorkAreaSizing { get; }
    internal bool IsProcessing => busy;
    internal bool IsAutomatic => runningAutomatically;
    internal bool CaptureTransitionsDisabled { get; private set; }

    public ScrollCaptureWindow(ScrollTarget target, CaptureFrame firstFrame, Action<BitmapSource> completed, Func<bool>? canDeliverOutput = null)
        : this(firstFrame, completed, ScrollWindowOperations.ForTarget(target), canDeliverOutput)
    {
        if (target.Bounds != firstFrame.Bounds) throw new ArgumentException("首帧必须对应选定的物理区域。", nameof(firstFrame));
    }

    // Injected operations control capture timing/failures in STA tests; production uses the native driver.
    internal ScrollCaptureWindow(CaptureFrame firstFrame, Action<BitmapSource> completed, ScrollWindowOperations operations, Func<bool>? canDeliverOutput = null)
    {
        ArgumentNullException.ThrowIfNull(firstFrame);
        ArgumentNullException.ThrowIfNull(completed);
        ArgumentNullException.ThrowIfNull(operations);
        this.firstFrame = firstFrame; selectionBounds = firstFrame.Bounds;
        this.completed = completed; this.operations = operations;
        this.canDeliverOutput = canDeliverOutput ?? (() => true);
        Title = "SnapFusion · 长截图"; Width = 680; Height = 720; MinWidth = 560; MinHeight = 580;
        ShowActivated = false; Topmost = true; UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AutomationProperties.SetName(status, "长截图状态");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(dimensions, "拼接尺寸与进度");
        AutomationProperties.SetName(preview, "已接受的长截图预览");
        AutomationProperties.SetName(recoverySample, "上次成功位置的图像对照");
        AutomationProperties.SetName(recoveryHint, "恢复拼接指引");
        AutomationProperties.SetName(headerRows, "固定顶部像素行数");
        AutomationProperties.SetName(footerRows, "固定底部像素行数");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Continue);

        var root = new DockPanel { Margin = new Thickness(20) };
        var outputCommands = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        save = AddButton(outputCommands, "保存已接部分…", () => RequestOutput(OutputRequest.Save));
        finish = AddButton(outputCommands, "完成回编辑器", () => RequestOutput(OutputRequest.Finish));
        cancel = AddButton(outputCommands, "取消并丢弃", Close);
        UiTheme.SetButtonIcon(save, "save");
        UiTheme.SetButtonIcon(finish, "edit");
        cancel.Style = UiTheme.Style("GhostButton");
        cancel.SetResourceReference(ForegroundProperty, "DangerBrush");
        DockPanel.SetDock(outputCommands, Dock.Bottom); root.Children.Add(outputCommands);

        var header = new StackPanel();
        var heading = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        heading.Children.Add(UiLayout.PageTitle("长截图"));
        var hint = UiLayout.Caption("确认固定栏后开始。采集时此窗口会短暂隐藏。");
        hint.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(hint); header.Children.Add(heading);
        var modes = new WrapPanel();
        UiLayout.ShowCaption(horizontalMode, "横向长截图（向右）");
        UiLayout.ShowCaption(manualMode, "手工拼接");
        foreach (var mode in new[] { horizontalMode, manualMode })
        {
            mode.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(Content)) { Source = mode });
            mode.SetBinding(AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding(nameof(Content)) { Source = mode });
        }
        foreach (var mode in new[] { horizontalMode, detectBands, manualMode })
        {
            mode.Margin = new Thickness(0, 3, 14, 5);
            modes.Children.Add(mode);
        }
        header.Children.Add(modes);
        var bands = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        UiLayout.Field(bands, "顶部／左侧像素", headerRows); UiLayout.Field(bands, "底部／右侧像素", footerRows);
        header.Children.Add(bands);
        header.Children.Add(seamPanel);
        header.Children.Add(new TextBlock
        {
            Text = "无法识别固定栏时，可手动填写像素。关闭检测且均为 0 时不移除。",
            TextWrapping = TextWrapping.Wrap, FontSize = 12
        });
        var setup = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        start = AddButton(setup, "应用设置并开始", () => Begin(StartAsync));
        reset = AddButton(setup, "重新取首帧并清空进度", () => Begin(ResetAsync));
        header.Children.Add(dimensions); start.Style = UiTheme.Style("PrimaryButton");
        var headerScroll = new ScrollViewer { Content = header, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(headerScroll, Dock.Top); root.Children.Add(headerScroll);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(setup);
        var commands = new WrapPanel();
        append = AddButton(commands, "手动添加当前画面", () => Begin(() => AppendOnceAsync(false)));
        automatic = AddButton(commands, "自动滚动", () => Begin(() => AutoAsync(false)));
        follow = AddButton(commands, "跟随我的滚动", () => Begin(() => AutoAsync(true)));
        undoFrame = AddButton(commands, "撤回最后一段", () => Begin(UndoLastFrameAsync));
        pause = AddButton(commands, "暂停", RequestPause);
        footer.Children.Add(commands); footer.Children.Add(status);
        var footerScroll = new ScrollViewer { Content = footer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(footerScroll, Dock.Bottom); root.Children.Add(footerScroll);
        void UpdatePanelHeights()
        {
            // Keep at least 80 px of image inside the padded preview card after the fixed
            // output buttons, including any wrapped rows, have taken their space.
            double panelBudget = Math.Max(0, root.ActualHeight - outputCommands.ActualHeight
                - outputCommands.Margin.Top - outputCommands.Margin.Bottom - 100);
            double headerSpace = Math.Min(root.ActualHeight * .36, panelBudget * .55);
            if (root.ActualHeight < 360) headerSpace = Math.Min(headerSpace, 64);
            headerScroll.MaxHeight = headerSpace;
            double footerSpace = Math.Min(root.ActualHeight * .30, Math.Max(0, panelBudget - headerSpace));
            // In a short work area show a complete setup row, without a sliver
            // of the next row. Keep all subsequent commands in the same scroller.
            if (root.ActualHeight < 360 && setup.ActualHeight > 0)
                footerSpace = Math.Min(footerSpace, footer.Margin.Top + setup.Margin.Top + setup.ActualHeight);
            footerScroll.MaxHeight = footerSpace;
        }
        root.SizeChanged += (_, _) => UpdatePanelHeights();
        setup.SizeChanged += (_, _) => UpdatePanelHeights();
        outputCommands.SizeChanged += (_, _) => UpdatePanelHeights();
        previewArea.Children.Add(preview);
        AutomationProperties.SetName(viewportMark, "长图当前取景范围");
        viewportGuide.Children.Add(viewportMark);
        previewArea.Children.Add(viewportGuide);
        previewArea.Children.Add(seamMark);
        previewArea.SizeChanged += (_, _) => UpdateSeamMark();
        var overview = new DockPanel();
        DockPanel.SetDock(recoveryHint, Dock.Top); recoveryPanel.Children.Add(recoveryHint);
        recoveryPanel.Children.Add(recoverySample);
        DockPanel.SetDock(recoveryPanel, Dock.Right); overview.Children.Add(recoveryPanel);
        overview.Children.Add(previewArea);
        root.Children.Add(UiLayout.Card(overview, new Thickness(8)));
        Content = root;
        WorkAreaSizing = new WindowWorkArea(this, _ => status.Text = "显示器工作区暂不可用，请手动调整窗口；拼接进度已保留。");
        detectBands.Checked += (_, _) => UpdateControls();
        detectBands.Unchecked += (_, _) => UpdateControls();
        horizontalMode.Checked += (_, _) => SetAxisLabels();
        horizontalMode.Unchecked += (_, _) => SetAxisLabels();
        ShowFirstFrame(); status.Text = "预览为首帧，确认设置后开始。";
        UpdateControls();
        SourceInitialized += (_, _) =>
        {
            // Per-window only: fading non-client shadows must not remain over the captured target.
            // Failure does not bypass the independent two-frame stability / overlap checks.
            int disabled = 1;
            CaptureTransitionsDisabled = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 3, ref disabled, sizeof(int)) >= 0;
        };
        ContentRendered += (_, _) => TryPositionOutsideSelection();
        Closed += (_, _) =>
        {
            closed = true; runningAutomatically = false; requestedOutput = OutputRequest.None;
            lifetime.Cancel(); preview.Source = null; recoverySample.Source = null;
            acceptedStrip = null; previousStrips.Clear();
            CleanupTask = CleanupAsync();
        };
    }

    private static Button AddButton(Panel panel, string text, Action action)
    {
        var button = new Button { Content = text, MinHeight = 36, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 6) };
        button.Click += (_, _) => action(); panel.Children.Add(button); return button;
    }

    private void Begin(Func<Task> action)
    {
        if (closed || suspended || busy) return;
        PendingOperation = RunExclusiveAsync(action);
    }

    private async Task RunExclusiveAsync(Func<Task> action)
    {
        busy = true; UpdateControls();
        try
        {
            await action();
            if (requestedOutput != OutputRequest.None && !closed && !suspended && !sessionBroken) await ProcessOutputAsync();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            runningAutomatically = false; requestedOutput = OutputRequest.None;
            if (!closed) status.Text = error is TimeoutException
                ? "处理超时，自动滚动已暂停。已有预览保留；会话无法继续时请重新取首帧。"
                : DescribeError(error);
        }
        finally
        {
            busy = false;
            if (!closed) UpdateControls();
            if (!closed && manualSession is not null && pendingSeamAdjustments.Count > 0) Begin(ProcessSeamAdjustmentsAsync);
        }
    }

    private void SetAxisLabels()
    {
        manualMode.Content = Horizontal ? "手工拼接：逐帧记录，接缝列数自行调整" : "手工拼接：逐帧记录，接缝行数自行调整";
        detectBands.Content = Horizontal ? "保守检测固定左列和右列" : "保守检测固定顶部和底部";
        AutomationProperties.SetName(headerRows, Horizontal ? "固定左侧像素列数" : "固定顶部像素行数");
        AutomationProperties.SetName(footerRows, Horizontal ? "固定右侧像素列数" : "固定底部像素行数");
    }

    private async Task StartAsync()
    {
        if (session is not null || firstFrame is null) return;
        bool manual = manualMode.IsChecked == true, detect = detectBands.IsChecked == true;
        int top = 0, bottom = 0;
        if (!manual && !TryReadBands(Horizontal ? firstFrame.Width : firstFrame.Height, detect, out top, out bottom)) return;
        var first = firstFrame;
        var digest = await Task.Run(() => SHA256.HashData(first.Bgra32), lifetime.Token);
        var rows = await ScrollAxis.ToRowsAsync(first, Horizontal, lifetime.Token);
        acceptedDigests.Clear(); acceptedDigests.Add(digest);
        if (manual)
        {
            status.Text = "正在建立手工拼接会话…";
            session = manualSession = await ManualStitchSession.CreateAsync(rows, lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            sessionBroken = false; finalImage = null; ApplyProgress(session.Progress);
            firstFrame = null;
            status.Text = "手工拼接已开始，可添加画面并用滑杆调整接缝。";
            append.BringIntoView();
            return;
        }
        status.Text = "正在建立长截图会话…";
        session = await operations.Start(rows, detect, top, bottom, lifetime.Token);
        lifetime.Token.ThrowIfCancellationRequested();
        sessionBroken = false; finalImage = null; ApplyProgress(session.Progress);
        acceptedStrip = ScrollRecoveryStrip.FromAccepted(rows, session.Progress, Horizontal);
        firstFrame = null;
        status.Text = Horizontal ? "已保留首帧。向右滚动后手动添加，或尝试自动滚动。"
            : "已保留首帧。手动添加或跟随滚动时，向上补齐、向下接续，经过已截区域不会重复添加。";
        append.BringIntoView();
    }

    private bool TryReadBands(int height, bool detect, out int top, out int bottom)
    {
        top = bottom = 0;
        if (detect) return true;
        if (!int.TryParse(headerRows.Text, NumberStyles.None, CultureInfo.InvariantCulture, out top) ||
            !int.TryParse(footerRows.Text, NumberStyles.None, CultureInfo.InvariantCulture, out bottom) ||
            top < 0 || bottom < 0 || (long)top + bottom >= height - 24)
        {
            status.Text = $"固定栏须为非负整数，扣除两端后必须保留至少 25 {AxisUnit}内容。";
            return false;
        }
        return true;
    }

    private async Task AutoAsync(bool following)
    {
        if (session is null || sessionBroken || !session.Progress.CanContinue) return;
        runningAutomatically = true; UpdateControls();
        uint? lastInput = null;
        if (following) status.Text = !Horizontal && manualSession is null
            ? "向上或向下滚动，停稳后自动添加。蓝框指示当前取景范围。"
            : "请滚动目标，停稳后自动添加画面。点击暂停可检查或重采接缝。";
        try
        {
            while (runningAutomatically && !closed && !suspended && requestedOutput == OutputRequest.None)
            {
                if (following && operations.InputStamp is { } readStamp)
                {
                    // Only inspect the last input timestamp. No hooks, key content or input injection.
                    uint? currentInput = readStamp();
                    if (currentInput.HasValue && currentInput == lastInput)
                    {
                        await Task.Delay(180, lifetime.Token);
                        continue;
                    }
                    if (currentInput.HasValue && unchecked((uint)Environment.TickCount - currentInput.Value) < 200)
                    {
                        await Task.Delay(120, lifetime.Token);
                        continue;
                    }
                    lastInput = currentInput;
                }
                bool accepted = await CaptureAndAppendAsync(!following, following);
                if (!accepted || !session.Progress.CanContinue) runningAutomatically = false;
                if (!closed)
                {
                    UpdateControls();
                    // Keep visible time between steps so Pause / Finish / Cancel remain reachable.
                    await Task.Delay(500, lifetime.Token);
                }
            }
        }
        finally { runningAutomatically = false; }
    }

    private async Task AppendOnceAsync(bool scroll)
    {
        if (session is null || sessionBroken || !session.Progress.CanContinue) return;
        await CaptureAndAppendAsync(scroll);
    }

    private async Task<bool> CaptureAndAppendAsync(bool scroll, bool following = false)
    {
        collecting = true; UpdateControls();
        try { return await CaptureAndAppendCoreAsync(scroll, following); }
        finally { collecting = false; if (!closed) UpdateControls(); }
    }

    private async Task<bool> CaptureAndAppendCoreAsync(bool scroll, bool following)
    {
        int generation = captureGeneration;
        CaptureFrame? frame = await CaptureStableAsync(scroll, following);
        if (closed || suspended || generation != captureGeneration) return false;
        if (frame is null)
        {
            if (session is { } retained) ShowRecovery(retained.Progress);
            return false;
        }
        var current = session ?? throw new InvalidOperationException();
        var digest = await Task.Run(() => SHA256.HashData(frame.Bgra32), lifetime.Token);
        if (following && acceptedDigests.Count > 0 && acceptedDigests[^1].AsSpan().SequenceEqual(digest))
        {
            status.Text = rejectedSeam.HasValue
                ? $"已回到上次成功位置。向{(Horizontal ? "右" : "下")}滚动一小段，保持对照图可见。"
                : "等待滚动：当前画面与最近一帧相同。";
            return true;
        }
        var rows = await ScrollAxis.ToRowsAsync(frame, Horizontal, lifetime.Token);
        if (closed || suspended || generation != captureGeneration) return false;
        status.Text = "正在检查重叠并追加；暂停或完成会等待此帧检查结束。";
        ScrollProgress progress;
        try
        {
            progress = !scroll && !Horizontal && manualSession is null
                ? await current.TrackViewportAsync(rows, lifetime.Token)
                : await current.AppendAsync(rows, lifetime.Token);
        }
        catch { if (current is not ManualStitchSession) sessionBroken = true; throw; }
        lifetime.Token.ThrowIfCancellationRequested();
        bool recovering = rejectedSeam.HasValue;
        ApplyProgress(progress);
        if (progress.Code == "Revisited")
        {
            acceptedDigests[^1] = digest;
            acceptedStrip = ScrollRecoveryStrip.FromAccepted(rows, progress, Horizontal);
            status.Text = progress.Message;
            return true;
        }
        if (!progress.Accepted)
        {
            ShowRecovery(progress);
            status.Text = $"已暂停，未强制拼接。{ProgressMessage(progress)}";
            return false;
        }
        acceptedDigests.Add(digest);
        if (manualSession is null)
        {
            if (acceptedStrip is not null) previousStrips.Push(acceptedStrip);
            acceptedStrip = ScrollRecoveryStrip.FromAccepted(rows, progress, Horizontal);
        }
        if (recovering && manualSession is null)
        {
            int overlap = rows.Height - progress.HeaderRows - progress.FooterRows - progress.AddedRows;
            status.Text = $"重叠已恢复。第 {progress.FrameCount} 帧匹配 {overlap} {AxisUnit}，新增 {progress.AddedRows} {AxisUnit}。";
            dimensions.Text += $"\n重叠已恢复 · 已验证 {overlap} {AxisUnit}";
        }
        else status.Text = progress.Message;
        if (!progress.CanContinue) status.Text += " 已达到会话上限，可保存或完成已接部分。";
        return true;
    }

    private async Task UndoLastFrameAsync()
    {
        if (session is null || !session.Progress.CanUndo || pendingSeamAdjustments.Count > 0) return;
        ScrollProgress restored;
        try { restored = await session.UndoLastAppendAsync(lifetime.Token); }
        catch { if (session is not ManualStitchSession) sessionBroken = true; throw; }
        if (acceptedDigests.Count > restored.FrameCount)
            acceptedDigests.RemoveRange(restored.FrameCount, acceptedDigests.Count - restored.FrameCount);
        ApplyProgress(restored);
        if (manualSession is null && previousStrips.TryPop(out var previous))
        {
            acceptedStrip = previous;
            ShowRecovery(restored);
        }
        status.Text = restored.Message;
    }

    private async Task<CaptureFrame?> CaptureStableAsync(bool scroll, bool following = false)
    {
        int generation = captureGeneration;
        bool hideForCapture = !following || PanelOverlapsCapture();
        if (hideForCapture) { captureHidden = true; Hide(); }
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationToken token = sampling.Token;
        try
        {
            await Task.Delay(80, token);
            if (!IsCurrentCapture()) return null;
            if (scroll)
            {
                var stepOperation = Horizontal ? operations.HorizontalStep : operations.Step;
                var step = stepOperation is null ? new ScrollStepResult(false) : await Bounded(stepOperation);
                if (!IsCurrentCapture()) return null;
                if (!step.Success)
                {
                    status.Text = $"自动滚动已暂停。{step.Message ?? "目标未响应滚轮消息。"} 请手动滚动后添加当前画面，或完成已有部分。";
                    return null;
                }
            }
            CaptureFrame? previous = null;
            for (int sample = 0; sample < StabilitySampleLimit; sample++)
            {
                if (sample > 0) await Task.Delay(120, token);
                if (!IsCurrentCapture()) return null;
                CaptureFrame current = await Bounded(operations.Capture);
                if (!IsCurrentCapture()) return null;
                if (previous is { } prior)
                {
                    bool stable = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        return prior.Bounds == current.Bounds && prior.Stride == current.Stride &&
                            prior.Bgra32.AsSpan().SequenceEqual(current.Bgra32);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    if (!IsCurrentCapture()) return null;
                    if (stable) return current;
                }
                previous = current;
            }
            status.Text = "画面仍在变化，已暂停且未追加。请等待动画或加载结束，再手动重试；已有结果保留。";
            return null;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (sampling.IsCancellationRequested)
        {
            if (IsCurrentCapture()) status.Text = "等待稳定画面超时，已暂停且未追加。请等待动画或加载结束后重试；已有结果保留。";
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            status.Text = $"采集已暂停，已有结果保留。{UiErrors.Describe(error)}";
            return null;
        }
        finally { captureHidden = false; if (hideForCapture && !closed && !suspended) Show(); }

        bool IsCurrentCapture() => !closed && !suspended && generation == captureGeneration;

        // Bound native work itself. Repainting or a descheduled UI thread between samples
        // must not consume the next read's budget. The sample count bounds unstable content.
        async Task<T> Bounded<T>(Func<CancellationToken, Task<T>> read)
        {
            sampling.CancelAfter(StabilityTimeout);
            try { return await read(token).WaitAsync(token).ConfigureAwait(false); }
            finally { if (!sampling.IsCancellationRequested) sampling.CancelAfter(Timeout.InfiniteTimeSpan); }
        }
    }

    private void RequestPause()
    {
        if (closed || !runningAutomatically) return;
        runningAutomatically = false;
        status.Text = "已请求暂停；当前采集/拼接完成后停止，保留已接受的结果。";
        UpdateControls();
    }

    private void RequestOutput(OutputRequest output)
    {
        if (closed || suspended || sessionBroken || requestedOutput != OutputRequest.None) return;
        if (session is null && (output != OutputRequest.Save || firstFrame is null)) return;
        if (busy && !collecting && !runningAutomatically) return;
        requestedOutput = output;
        runningAutomatically = false;
        if (busy)
        {
            status.Text = output == OutputRequest.Save ? "正在等待当前帧完成，随后保存已接部分。" : "正在等待当前帧完成，随后返回编辑器。";
            UpdateControls();
        }
        else Begin(ProcessOutputAsync);
    }

    private async Task ProcessOutputAsync()
    {
        var output = requestedOutput;
        requestedOutput = OutputRequest.None;
        if (output == OutputRequest.Finish) await FinishAsync();
        else if (output == OutputRequest.Save)
        {
            string? path = operations.ChooseSavePath(this);
            if (path is null || closed || suspended) return;
            BitmapSource? image = finalImage;
            if (image is null && session is { } active)
            {
                try { image = ScrollAxis.ToScreen(await active.SnapshotAsync(lifetime.Token), Horizontal); }
                catch { if (active is not ManualStitchSession) sessionBroken = true; throw; }
            }
            image ??= preview.Source as BitmapSource;
            if (image is null || closed) return;
            await ImageTransfer.SaveAsync(image, path, lifetime.Token);
            status.Text = $"已保存 {image.PixelWidth} × {image.PixelHeight} 像素到 {Path.GetFileName(path)}。";
        }
    }

    private async Task FinishAsync()
    {
        if (session is null || sessionBroken || outputDelivered || closed || suspended) return;
        status.Text = "正在生成完整长图…";
        if (finalImage is null)
        {
            try { finalImage = ScrollAxis.ToScreen(await session.FinishAsync(lifetime.Token), Horizontal); }
            catch { if (session is not ManualStitchSession) sessionBroken = true; throw; }
        }
        lifetime.Token.ThrowIfCancellationRequested();
        if (suspended) { requestedOutput = OutputRequest.Finish; return; }
        if (!canDeliverOutput())
        {
            status.Text = "尚未替换编辑器图片。完整长图仍保留，可保存当前编辑后再次点击完成回编辑器。";
            return;
        }
        // Confirmation can run a nested message loop: closing or core capture may have intervened.
        if (closed || lifetime.IsCancellationRequested) return;
        if (suspended) { requestedOutput = OutputRequest.Finish; return; }
        // The editor callback is the only output mutation; a failed callback can retry this final bitmap.
        completed(finalImage); outputDelivered = true; Close();
    }

    private async Task ResetAsync()
    {
        CaptureFrame? replacement = await CaptureStableAsync(false);
        if (replacement is null || closed || suspended) return;
        if (session is not null) await session.DisposeAsync();
        session = null; sessionBroken = false; finalImage = null; requestedOutput = OutputRequest.None;
        acceptedStrip = null; previousStrips.Clear();
        manualSession = null; lastSeamCount = -1; pendingSeamAdjustments.Clear();
        seamPanel.Children.Clear(); seamControls.Clear(); seamActions.Clear();
        acceptedDigests.Clear(); firstFrame = replacement; ShowFirstFrame();
        status.Text = "已把当前稳定画面设为新首帧并清空拼接进度。请调整固定栏设置，再点击应用设置并开始。";
    }

    private string ProgressMessage(ScrollProgress progress) => Horizontal ? progress.Code switch
    {
        "ReverseScroll" => "画面向左回滚，请向右滚动后重试。",
        "HorizontalShift" => "出现了纵向偏移，请回到相同行后再向右滚动。",
        "FixedEdgesUncertain" or "FixedEdgesChanged" => "无法确认冻结列，请重试或重新指定固定左右列。",
        _ => progress.Message
    } : progress.Message;

    private void ShowRecovery(ScrollProgress progress)
    {
        if (acceptedStrip is not { } strip) return;
        rejectedSeam = strip.Last / (double)progress.Height;
        recoverySample.Source = strip.Image;
        string location = Horizontal ? "左半部" : "上半部", backward = Horizontal ? "左" : "上";
        string retry = Horizontal
            ? $"在目标中将图中内容移到可滚动区域的{location}，保持整段可见，再点“手动添加当前画面”。若已滚过，向{backward}滚回。"
            : "向下接续时把对照图移到上半部。向上补截时先回到上次取景范围，再小幅上滚。停稳后点“手动添加当前画面”。";
        recoveryHint.Text = $"上次成功位置 · 第 {progress.FrameCount} 帧\n长图第 {strip.First}–{strip.Last} {AxisUnit}\n" +
            (progress.CanContinue ? retry : "已达到上限，可保存已接部分或完成回编辑器。");
        recoveryPanel.Visibility = Visibility.Visible;
        UpdateSeamMark();
    }

    private void HideRecovery()
    {
        rejectedSeam = null;
        recoveryPanel.Visibility = Visibility.Collapsed;
        recoverySample.Source = null;
        UpdateSeamMark();
    }

    private void UpdateSeamMark()
    {
        viewportMark.Visibility = Visibility.Collapsed;
        if (preview.Source is not BitmapSource bitmap ||
            previewArea.ActualWidth <= 0 || previewArea.ActualHeight <= 0)
        { seamMark.Visibility = Visibility.Collapsed; return; }
        double scale = Math.Min(1, Math.Min(previewArea.ActualWidth / bitmap.Width, previewArea.ActualHeight / bitmap.Height));
        double w = scale * bitmap.Width, h = scale * bitmap.Height;
        double left = (previewArea.ActualWidth - w) / 2, top = (previewArea.ActualHeight - h) / 2;
        if (rejectedSeam is not { } fraction)
        {
            seamMark.Visibility = Visibility.Collapsed;
            if (!Horizontal && manualSession is null && finalImage is null && session?.Progress is { } view &&
                view.Height > selectionBounds.Height)
            {
                viewportMark.Width = w;
                viewportMark.Height = Math.Max(2, h * selectionBounds.Height / view.Height);
                Canvas.SetTop(viewportMark, top + h * view.ViewTop / view.Height);
                Canvas.SetLeft(viewportMark, left);
                viewportMark.Visibility = Visibility.Visible;
            }
            return;
        }
        seamMark.X1 = Horizontal ? left + fraction * Math.Max(0, w - 1) : left;
        seamMark.X2 = Horizontal ? seamMark.X1 : left + w;
        seamMark.Y1 = Horizontal ? top : top + fraction * Math.Max(0, h - 1);
        seamMark.Y2 = Horizontal ? top + h : seamMark.Y1;
        seamMark.Visibility = Visibility.Visible;
    }

    private void ApplyProgress(ScrollProgress progress)
    {
        finalImage = null;
        preview.Source = ScrollAxis.ToScreen(progress.Preview, Horizontal);
        HideRecovery();
        dimensions.Text = $"{progress.Width} × {progress.Height} 像素 · 已接受 {progress.FrameCount} 帧 · 本次追加 {progress.AddedRows} 行\n固定顶部 {progress.HeaderRows} 行 / 底部 {progress.FooterRows} 行";
        if (!Horizontal && manualSession is null && progress.Code is "Revisited" or "Prepended")
            dimensions.Text = $"{progress.Width} × {progress.Height} 像素 · 已接受 {progress.FrameCount} 帧 · " +
                (progress.Code == "Prepended" ? $"向上新增 {progress.AddedRows} 行" : "已截区域") +
                $"\n当前正文从第 {progress.ViewTop + progress.HeaderRows + 1} 行开始";
        if (Horizontal) dimensions.Text = $"{progress.Height} × {progress.Width} 像素 · 已接受 {progress.FrameCount} 帧 · 本次追加 {progress.AddedRows} 列\n固定左侧 {progress.HeaderRows} 列 / 右侧 {progress.FooterRows} 列";
        if (manualSession is not null && manualSession.SeamCount != lastSeamCount) RebuildSeamControls();
        SynchronizeSeamControls();
    }

    private void RebuildSeamControls()
    {
        seamPanel.Children.Clear(); seamControls.Clear(); seamActions.Clear();
        if (manualSession is null || manualSession.SeamCount == 0) { lastSeamCount = manualSession?.SeamCount ?? -1; return; }
        lastSeamCount = manualSession.SeamCount;
        var actions = new WrapPanel();
        seamActions.Add(AddButton(actions, "撤销接缝调整", () => Begin(() => ApplySeamProgressAsync(manualSession.UndoSeamAsync(lifetime.Token)))));
        seamActions.Add(AddButton(actions, "重做接缝调整", () => Begin(() => ApplySeamProgressAsync(manualSession.RedoSeamAsync(lifetime.Token)))));
        seamActions.Add(AddButton(actions, "重置全部接缝", () => Begin(() => ApplySeamProgressAsync(manualSession.ResetSeamsAsync(lifetime.Token)))));
        seamPanel.Children.Add(actions);
        for (int seam = 0; seam < manualSession.SeamCount; seam++)
        {
            int index = seam;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            var label = new TextBlock
            {
                Text = $"接缝 {seam + 1}（第{seam + 1}帧↔第{seam + 2}帧）",
                Width = 190, VerticalAlignment = VerticalAlignment.Center
            };
            var value = new TextBlock
            {
                Text = $"{manualSession.Offsets[seam]} {AxisUnit}",
                Width = 64, VerticalAlignment = VerticalAlignment.Center
            };
            var slider = new Slider
            {
                Minimum = 0, Maximum = manualSession.FrameHeight - 1,
                Value = manualSession.Offsets[seam], Width = 190, IsMoveToPointEnabled = true,
                TickFrequency = 1, IsSnapToTickEnabled = true
            };
            AutomationProperties.SetName(slider, $"接缝 {seam + 1} 重叠{AxisUnit}数");
            slider.ValueChanged += (_, e) =>
            {
                if (synchronizingSeams) return;
                int offset = (int)Math.Round(e.NewValue);
                value.Text = $"{offset} {AxisUnit}";
                EnqueueSeamAdjustment(index, offset);
            };
            row.Children.Add(label); row.Children.Add(slider); row.Children.Add(value);
            seamControls.Add((slider, value));
            seamPanel.Children.Add(row);
        }
    }

    private void EnqueueSeamAdjustment(int seam, int offset)
    {
        if (closed || suspended || finalImage is not null) { SynchronizeSeamControls(); return; }
        pendingSeamAdjustments[seam] = offset;
        if (!busy) Begin(ProcessSeamAdjustmentsAsync);
    }

    private async Task ProcessSeamAdjustmentsAsync()
    {
        while (pendingSeamAdjustments.Count > 0 && !closed && !suspended)
        {
            var (seam, offset) = pendingSeamAdjustments.First();
            pendingSeamAdjustments.Remove(seam);
            if (manualSession is null || closed) continue;
            try { ApplyProgress(await manualSession.SetSeamAsync(seam, offset, lifetime.Token)); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = DescribeError(error); SynchronizeSeamControls(); }
        }
    }

    private async Task ApplySeamProgressAsync(Task<ScrollProgress> operation)
    {
        try { ApplyProgress(await operation); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { status.Text = DescribeError(error); SynchronizeSeamControls(); }
    }

    private void SynchronizeSeamControls()
    {
        if (manualSession is null || closed) return;
        var offsets = manualSession.Offsets;
        synchronizingSeams = true;
        try
        {
            for (int i = 0; i < seamControls.Count; i++)
            {
                // A drag may already have queued a newer value while the background preview was built.
                int offset = pendingSeamAdjustments.GetValueOrDefault(i, offsets[i]);
                seamControls[i].Slider.Value = offset;
                seamControls[i].Value.Text = $"{offset} {AxisUnit}";
            }
        }
        finally { synchronizingSeams = false; }
    }

    private static string DescribeError(Exception error) => error is InvalidDataException && error.Message.StartsWith("手工拼接", StringComparison.Ordinal)
        ? error.Message : UiErrors.Describe(error);

    private void ShowFirstFrame()
    {
        if (firstFrame is not { } frame) return;
        HideRecovery();
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra32, frame.Stride);
        bitmap.Freeze(); preview.Source = bitmap;
        dimensions.Text = $"首帧 {frame.Width} × {frame.Height} 像素 · 尚未开始拼接";
    }

    private void UpdateControls()
    {
        bool active = !closed && session is not null && !sessionBroken;
        bool canAppend = active && session!.Progress.CanContinue && finalImage is null;
        start.IsEnabled = !closed && !busy && session is null;
        detectBands.IsEnabled = !closed && !busy && session is null;
        horizontalMode.IsEnabled = manualMode.IsEnabled = !closed && !busy && session is null;
        headerRows.IsEnabled = footerRows.IsEnabled = detectBands.IsEnabled && detectBands.IsChecked != true;
        follow.IsEnabled = append.IsEnabled = canAppend && !busy;
        automatic.IsEnabled = canAppend && !busy && (!Horizontal || operations.HorizontalStep is not null);
        undoFrame.IsEnabled = active && !busy && session!.Progress.CanUndo && finalImage is null;
        pause.IsEnabled = !closed && runningAutomatically;
        bool canRequestOutput = !closed && !suspended && requestedOutput == OutputRequest.None && (!busy || collecting || runningAutomatically);
        finish.IsEnabled = canRequestOutput && active;
        save.IsEnabled = canRequestOutput && (active || firstFrame is not null);
        reset.IsEnabled = !closed && !busy;
        cancel.IsEnabled = !closed;
        foreach (var action in seamActions) action.IsEnabled = active && !busy && !suspended && finalImage is null;
        foreach (var control in seamControls) control.Slider.IsEnabled = active && !collecting && !suspended && finalImage is null;
    }

    private async Task CleanupAsync()
    {
        // Close can happen synchronously inside the callback before Begin has assigned its task.
        await Task.Yield();
        try { await PendingOperation; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { if (session is not null) await session.DisposeAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        finally { session = null; manualSession = null; firstFrame = null; finalImage = null; acceptedDigests.Clear(); lifetime.Dispose(); }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape && e.SystemKey != Key.Escape) return;
        e.Handled = true;
        if (runningAutomatically) RequestPause();
        else status.Text = "如要退出并丢弃本次长截图，请点击取消并丢弃；已有结果可先完成回编辑器。";
    }

    internal void SuspendForCoreCapture()
    {
        Dispatcher.VerifyAccess();
        if (closed) return;
        suspended = true; runningAutomatically = false; captureGeneration++;
        pendingSeamAdjustments.Clear(); SynchronizeSeamControls(); UpdateControls();
        Hide();
    }

    internal void ResumeAfterCoreCapture()
    {
        Dispatcher.VerifyAccess();
        if (closed) return;
        suspended = false;
        if (!captureHidden) Show();
        status.Text = "核心截图已结束。长截图保持暂停，可手动继续；自动滚动不会自行恢复。";
        if (requestedOutput != OutputRequest.None && !busy) Begin(ProcessOutputAsync);
        UpdateControls();
    }

    private bool PanelOverlapsCapture()
    {
        if (!GetWindowRect(new WindowInteropHelper(this).Handle, out var rect)) return true;
        // Allow for the compositor's shadow beyond the native window bounds.
        return rect.Left - 24 < selectionBounds.Right && rect.Right + 24 > selectionBounds.X &&
            rect.Top - 24 < selectionBounds.Bottom && rect.Bottom + 24 > selectionBounds.Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PanelRect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out PanelRect rect);

    private void TryPositionOutsideSelection()
    {
        if (closed) return;
        try
        {
            var geometry = new DisplayGeometryService();
            var area = selectionBounds;
            var displays = geometry.GetDisplays();
            nint hwnd = new WindowInteropHelper(this).Handle;
            double scale = geometry.GetDpiForWindow(hwnd) / 96d;
            int width = (int)Math.Ceiling(ActualWidth * scale), height = (int)Math.Ceiling(ActualHeight * scale);
            int gap = (int)Math.Ceiling(32 * scale);
            foreach (var display in displays.OrderBy(d => d.Bounds.Intersect(area).IsEmpty))
            {
                var work = display.WorkingArea;
                (int X, int Y)[] positions = [(area.Right + gap, work.Y), (area.X - width - gap, work.Y), (work.X, area.Bottom + gap), (work.X, area.Y - height - gap)];
                foreach (var (x, y) in positions)
                {
                    var candidate = new SnapFusion.Core.Geometry.PixelRect(x, y, width, height);
                    if (work.Contains(candidate) && candidate.Intersect(area).IsEmpty)
                    { SetWindowPos(hwnd, 0, x, y, 0, 0, 0x0010 | 0x0004 | 0x0001); return; }
                }
            }
            // If no safe outside position exists, capture still unconditionally hides this window.
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, uint size);
}

internal interface IScrollWindowSession : IAsyncDisposable
{
    ScrollProgress Progress { get; }
    Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken);
    Task<ScrollProgress> TrackViewportAsync(CaptureFrame frame, CancellationToken token) => AppendAsync(frame, token);
    Task<BitmapSource> FinishAsync(CancellationToken cancellationToken);
    Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken);
    Task<ScrollProgress> UndoLastAppendAsync(CancellationToken token) => Task.FromResult(Progress);
    // G12C manual seams. Defaults keep automatic sessions unchanged.
    int SeamCount => 0;
    Task<ScrollProgress> SetSeamAsync(int seam, int offset, CancellationToken cancellationToken = default) => Task.FromResult(Progress);
    Task<ScrollProgress> UndoSeamAsync(CancellationToken cancellationToken = default) => Task.FromResult(Progress);
    Task<ScrollProgress> RedoSeamAsync(CancellationToken cancellationToken = default) => Task.FromResult(Progress);
    Task<ScrollProgress> ResetSeamsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Progress);
}

internal sealed record ScrollWindowOperations(
    Func<CaptureFrame, bool, int, int, CancellationToken, Task<IScrollWindowSession>> Start,
    Func<CancellationToken, Task<CaptureFrame>> Capture,
    Func<CancellationToken, Task<ScrollStepResult>> Step)
{
    internal Func<CancellationToken, Task<ScrollStepResult>>? HorizontalStep { get; init; }
    internal Func<uint?>? InputStamp { get; init; }
    internal Func<Window, string?> ChooseSavePath { get; init; } = owner =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG 图片|*.png", DefaultExt = ".png", AddExtension = true, OverwritePrompt = true,
            FileName = $"SnapFusion-scroll-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    };
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Time; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);
    private static uint? ReadInputStamp()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }

    internal static ScrollWindowOperations ForTarget(ScrollTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var driver = new ScrollCaptureDriver();
        return new(async (frame, detect, header, footer, token) => new WorkerSessionAdapter(
                await ScrollWorkerSession.StartAsync(frame, detect, header, footer, token)),
            token => driver.CaptureAsync(target, token), token => driver.AutoStepAsync(target, -360, token))
        { HorizontalStep = token => driver.AutoStepAsync(target, 360, token, horizontal: true), InputStamp = ReadInputStamp };
    }

    private sealed class WorkerSessionAdapter(ScrollWorkerSession inner) : IScrollWindowSession
    {
        public ScrollProgress Progress => inner.Progress;
        public Task<ScrollProgress> AppendAsync(CaptureFrame frame, CancellationToken cancellationToken) => inner.AppendAsync(frame, cancellationToken);
        public Task<ScrollProgress> TrackViewportAsync(CaptureFrame frame, CancellationToken token) =>
            inner.AppendViewportAsync(frame, true, token);
        public Task<BitmapSource> FinishAsync(CancellationToken cancellationToken) => inner.FinishAsync(cancellationToken);
        public Task<ScrollProgress> UndoLastAppendAsync(CancellationToken token) => inner.UndoLastAppendAsync(token);
        public Task<BitmapSource> SnapshotAsync(CancellationToken cancellationToken) => inner.SnapshotAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
