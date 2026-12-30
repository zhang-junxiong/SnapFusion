using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.App;

/// <summary>A frozen physical-pixel canvas. Selection never recaptures the live desktop.</summary>
public sealed partial class CaptureOverlayWindow : Window
{
    private const int CandidateRefreshMs = 80;
    private const int IdleCandidateRefreshMs = 400;
    private static readonly RoutedCommand ConfirmCommand = new();
    private static readonly RoutedCommand CancelCommand = new();
    private static readonly Brush MaskBrush = FrozenBrush(Color.FromArgb(135, 0, 0, 0));
    private static readonly Brush AccentBrush = FrozenBrush(Color.FromRgb(45, 212, 191));
    private static readonly Brush PanelBrush = FrozenBrush(Color.FromRgb(15, 23, 42));
    private static readonly Pen OutlinePen = FrozenPen(Brushes.Black, 3);
    private static readonly Pen SelectionPen = FrozenPen(AccentBrush, 1.5);
    private static readonly Pen PanelPen = FrozenPen(Brushes.SlateGray, 1);
    private static readonly Pen PixelPen = FrozenPen(Brushes.White, 1);
    private static readonly Typeface FeedbackTypeface = new("Segoe UI, Microsoft YaHei UI");
    private CaptureFrame frozenFrame = null!;
    private BitmapSource frozenBitmap = null!;
    private PixelRect captureBounds;
    private SelectionModel selection;
    private readonly DisplayGeometryService geometry = new();
    private readonly IWindowLocator locator;
    private readonly Func<PixelPoint> readCursor;
    internal Func<bool> CaptureDragPointer { get; set; }
    private IReadOnlyList<DisplayInfo> monitors;
    private readonly bool includeWindowBorders;
    private readonly WindowCaptureMargins windowMargins;
    private readonly int magnifierScale;
    private readonly bool pickColor;
    private readonly TaskCompletionSource<CaptureFrame?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<PixelRect?> regionCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool regionOnly;
    private readonly DispatcherTimer pointerTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
    private OverlaySurface surface;
    private readonly Canvas chrome = new();
    private readonly Border toolbar;
    private readonly TextBlock selectionText;
    private readonly TextBlock instructions;
    private bool copyOnRelease;
    private readonly Button confirmButton, cancelButton;
    private bool PointerOverActions => pickColor ? toolbar.IsMouseOver : confirmButton.IsMouseOver || cancelButton.IsMouseOver;
    private IReadOnlyList<WindowCandidate> candidates = [];
    private int candidateIndex;
    private int wheelRemainder;
    private (PixelPoint Point, nint Root)? wheelLookup;
    private nint? tabbedCandidate;
    private PixelPoint cursor;
    private PixelPoint lastPhysicalCursor;
    private PixelPoint mouseDownPoint;
    private PixelPoint? lastQueriedPoint;
    private PixelRect sampleBounds;
    private BitmapSource? sampleBitmap;
    private byte[]? samplePixels;
    private bool pointerFramePending;
    private PixelColor sampleColor;
    private HwndSource? source;
    private nint handle;
    private uint dpi = 96;
    private PixelRect toolbarMonitor;
    private uint toolbarDpi;
    private long lastQueryAt;
    private int candidateRevision;
    private long pointerRevision;
    private bool queryPending;
    private bool started;
    private bool interactionStarted;
    private bool closed;
    private bool closing;
    private bool positioned;
    private bool hasActivated;
    private bool dragMoved;
    private bool selectionFromWindow;
    private bool retainRegionForHandoff;
    private Action<PixelRect>? regionSelected;
    private bool completingRegion;
    private bool regionHandoffPending;
    private bool retireAfterRender;
    private bool handingOffActivation;
    private string? candidateError;
    private long mouseUpEnteredQpc, pointerRefreshedQpc, selectionFinalizedQpc,
        captureReleasedQpc, handoffEnteredQpc, completionSetQpc, closeEnteredQpc, closingEventQpc, closedEventQpc, closeReturnedQpc;
    private readonly long constructorEnteredQpc = Stopwatch.GetTimestamp();
    private long bitmapReadyQpc, constructorCompletedQpc, sourceEnteredQpc, sourceReturnedQpc, loadedEnteredQpc, loadedReturnedQpc;
    internal int NativePlacementCount { get; private set; }
    internal int LayoutRefreshCount { get; private set; }
    internal int ReusedLayoutCount { get; private set; }
    internal int? DisableTransitionsResult { get; private set; }
    internal bool IsFrameBound => frozenFrame is not null && frozenBitmap is not null;
    internal bool IsReadyForInitialPresentation => IsFrameBound && started && IsVisible && !closed && !closing;
    internal bool CanPrepareQuickEditor => IsReadyForInitialPresentation && !regionHandoffPending &&
        !selection.IsDragging && Mouse.LeftButton == MouseButtonState.Released;
    internal bool PreparedBeforeCapture { get; private set; }
    internal bool PreparedContentLayout { get; private set; }
    internal object StartupDiagnostics => new
    {
        constructorEnteredQpc, bitmapReadyQpc, constructorCompletedQpc, sourceEnteredQpc, sourceReturnedQpc,
        loadedEnteredQpc, loadedReturnedQpc, NativePlacementCount, LayoutRefreshCount, ReusedLayoutCount, DisableTransitionsResult,
        PreparedBeforeCapture, PreparedContentLayout, IsFrameBound
    };

    internal object RegionCompletionDiagnostics => new { mouseUpEnteredQpc, pointerRefreshedQpc,
        selectionFinalizedQpc, captureReleasedQpc, handoffEnteredQpc, completionSetQpc, closeEnteredQpc,
        closingEventQpc, closedEventQpc, closeReturnedQpc };

    public CaptureOverlayWindow(CaptureFrame frozenFrame, bool includeWindowBorders = false, int magnifierScale = 8, bool pickColor = false, bool regionOnly = false,
        int aspectWidth = 1, int aspectHeight = 1, WindowCaptureMargins windowMargins = default)
        : this(frozenFrame?.Bounds ?? throw new ArgumentNullException(nameof(frozenFrame)), includeWindowBorders,
            magnifierScale, pickColor, regionOnly, aspectWidth, aspectHeight, windowMargins)
    {
        BindFrozenFrame(frozenFrame);
        constructorCompletedQpc = Stopwatch.GetTimestamp();
    }

    internal CaptureOverlayWindow(CaptureFrame frozenFrame, IWindowLocator locator, Func<PixelPoint> readCursor)
        : this(frozenFrame.Bounds, locator: locator, readCursor: readCursor)
    {
        BindFrozenFrame(frozenFrame);
        constructorCompletedQpc = Stopwatch.GetTimestamp();
    }

    // This shell has geometry and controls, but no substitute or previous capture pixels.
    internal CaptureOverlayWindow(PixelRect bounds, bool includeWindowBorders = false, int magnifierScale = 8, bool pickColor = false, bool regionOnly = false,
        int aspectWidth = 1, int aspectHeight = 1, WindowCaptureMargins windowMargins = default,
        IWindowLocator? locator = null, Func<PixelPoint>? readCursor = null)
    {
        if (bounds.IsEmpty) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (magnifierScale is < 2 or > 24) throw new ArgumentOutOfRangeException(nameof(magnifierScale));
        captureBounds = bounds;
        this.includeWindowBorders = includeWindowBorders;
        this.windowMargins = windowMargins;
        this.magnifierScale = magnifierScale;
        this.pickColor = pickColor;
        this.regionOnly = regionOnly;
        this.locator = locator ?? new Win32WindowLocator();
        this.readCursor = readCursor ?? geometry.GetCursorPosition;
        CaptureDragPointer = CaptureMouse;
        selection = new SelectionModel(bounds, pickColor ? 1 : aspectWidth, pickColor ? 1 : aspectHeight);
        monitors = geometry.GetDisplays();
        // The hidden, unbound layout only needs an in-bounds point. Reading the
        // input desktop here can fail while locked and would be stale at capture.
        // BindFrozenFrame samples the actual pointer before first presentation.
        cursor = lastPhysicalCursor = bounds.Origin;

        Title = pickColor ? UiText.T("SnapFusion · 拾取颜色") : UiText.T("SnapFusion · 选择截图区域");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        UseLayoutRounding = true;
        // Seed the HWND with the requested rectangle to avoid stretching an intermediate
        // surface. ApplyPhysicalBounds still verifies native pixels across DPI boundaries.
        var initialDpi = VisualTreeHelper.GetDpi(this);
        Left = bounds.X / initialDpi.DpiScaleX;
        Top = bounds.Y / initialDpi.DpiScaleY;
        Width = bounds.Width / initialDpi.DpiScaleX;
        Height = bounds.Height / initialDpi.DpiScaleY;

        surface = new OverlaySurface(this) { Focusable = true, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(surface, pickColor
            ? "从冻结画面拾取一个像素。方向键逐像素移动，单击或 Enter 确认，Esc 取消。"
            : regionOnly ? "拖选松手直接标注。方向键逐像素移动，Enter 进入标注，Esc 取消。"
            : "冻结截图选区。方向键逐像素移动，Shift 加方向键调整大小，Enter 确认，Esc 取消。");
        var layout = new Grid();
        layout.Children.Add(surface);
        layout.Children.Add(chrome);

        var toolbarContent = new StackPanel();
        toolbarContent.Children.Add(new TextBlock
        {
            Text = pickColor ? UiText.T("拾取颜色") : UiText.T("选择截图区域"), FontSize = 16, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 5)
        });
        toolbarContent.Children.Add(instructions = new TextBlock
        {
            Text = pickColor ? UiText.T("单击 / Enter 取色 · Esc 取消\n方向键移动采样点（1 像素）")
                : regionOnly ? UiText.T("拖选松手 / 单击窗口后直接标注 · 滚轮 / Tab 切换层级 · F2 控件 / Ctrl+F2 画面\n方向键微调 · Enter 进入标注 · Esc 取消")
                : $"拖选 / 单击窗口 · 滚轮 / Tab 切换层级 · F2 控件 / Ctrl+F2 画面 · Enter / 双击确认 · Esc 取消\n方向键移动 1 像素 · Shift+方向键改大小 · Shift 拖动 {selection.AspectWidth}:{selection.AspectHeight} · R 重选",
            Foreground = Brushes.White, FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        selectionText = new TextBlock { Foreground = Brushes.White, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        toolbarContent.Children.Add(selectionText);
        var actions = new WrapPanel();
        confirmButton = new Button { Content = pickColor ? UiText.T("选取颜色  Enter") : regionOnly ? UiText.T("进入标注  Enter") : UiText.T("完成选区  Enter"), Command = ConfirmCommand, MinHeight = 36, Padding = new Thickness(12, 6, 12, 6), IsEnabled = false };
        cancelButton = new Button { Content = UiText.T("取消  Esc"), Command = CancelCommand, MinHeight = 36, Padding = new Thickness(12, 6, 12, 6) };
        confirmButton.Cursor = cancelButton.Cursor = Cursors.Arrow;
        AutomationProperties.SetName(confirmButton, pickColor ? "选取当前像素颜色" : regionOnly ? "进入快捷标注" : "完成当前截图选区");
        AutomationProperties.SetName(cancelButton, "取消截图并关闭覆盖层");
        actions.Children.Add(confirmButton);
        actions.Children.Add(cancelButton);
        toolbarContent.Children.Add(actions);
        toolbar = new Border
        {
            Child = toolbarContent, Background = PanelBrush, BorderBrush = Brushes.SlateGray,
            BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 16, 8),
            CornerRadius = new CornerRadius(8), Cursor = pickColor ? Cursors.Arrow : Cursors.Cross
        };
        chrome.Children.Add(toolbar);
        Content = layout;

        CommandBindings.Add(new CommandBinding(ConfirmCommand, (_, _) => Confirm()));
        CommandBindings.Add(new CommandBinding(CancelCommand, (_, _) => Close()));
        InputBindings.Add(new KeyBinding(ConfirmCommand, Key.Enter, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(CancelCommand, Key.Escape, ModifierKeys.None));
        SourceInitialized += (_, _) =>
        {
            sourceEnteredQpc = Stopwatch.GetTimestamp();
            handle = new WindowInteropHelper(this).Handle;
            int disableTransitions = 1;
            DisableTransitionsResult = DwmSetWindowAttribute(handle, 3, ref disableTransitions, sizeof(int));
            source = HwndSource.FromHwnd(handle);
            source?.AddHook(WindowHook);
            ApplyPhysicalBounds();
            sourceReturnedQpc = Stopwatch.GetTimestamp();
        };
        Loaded += (_, _) =>
        {
            loadedEnteredQpc = Stopwatch.GetTimestamp();
            ApplyPhysicalBounds();
            StartInteraction();
            loadedReturnedQpc = Stopwatch.GetTimestamp();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(ApplyPhysicalBounds), DispatcherPriority.Loaded);
        Activated += (_, _) => { if (started && IsFrameBound && IsVisible) hasActivated = true; };
        Deactivated += (_, _) => { if (hasActivated && !closed && !closing && !handingOffActivation) Close(); };
        Closing += (_, _) => { closing = true; closingEventQpc = Stopwatch.GetTimestamp(); };
        pointerTimer.Tick += (_, _) => RefreshPointerAndDrag();
        Closed += (_, _) =>
        {
            closed = true;
            panelQuery?.Cancel(); shell = null;
            InvalidateWindowRequest();
            regionHandoffPending = false;
            pointerTimer.Stop();
            CompositionTarget.Rendering -= OnPointerFrame;
            if (IsMouseCaptured) ReleaseMouseCapture();
            source?.RemoveHook(WindowHook);
            completion.TrySetResult(null);
            if (!completingRegion) regionCompletion.TrySetResult(null);
            regionSelected = null;
            closedEventQpc = Stopwatch.GetTimestamp();
        };
        RefreshSelectionVisuals();
        constructorCompletedQpc = Stopwatch.GetTimestamp();
    }

    internal void PrepareNativeSurface()
    {
        Dispatcher.VerifyAccess();
        if (started || closed || closing || IsFrameBound || PreparedBeforeCapture)
            throw new InvalidOperationException("Only a fresh, unbound capture overlay can be prepared.");
        try
        {
            ShowActivated = false;
            Visibility = Visibility.Hidden;
            // Let Window attach its RootVisual only on the real Show. Attaching it
            // while hidden consumes WPF's one-shot initial ContentRendered callback.
            nint preparedHandle = new WindowInteropHelper(this).EnsureHandle();
            // Measure only the detached content. Attaching the Window or forcing
            // Window.UpdateLayout here would consume its initial presentation event.
            if (Content is FrameworkElement content && VisualTreeHelper.GetParent(content) is null &&
                HwndSource.FromHwnd(preparedHandle) is { RootVisual: null })
            {
                double scale = geometry.GetDpiForWindow(preparedHandle) / 96d;
                if (scale > 0)
                {
                    VisualTreeHelper.SetRootDpi(content, new DpiScale(scale, scale));
                    var size = new Size(captureBounds.Width / scale, captureBounds.Height / scale);
                    content.Measure(size);
                    content.Arrange(new Rect(size));
                    PreparedContentLayout = true;
                }
            }
            PreparedBeforeCapture = true;
        }
        catch
        {
            ReleasePreparedSurface();
            throw;
        }
    }

    internal void BindFrozenFrame(CaptureFrame frame)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(frame);
        if (started || closed || closing || IsVisible || IsFrameBound)
            throw new InvalidOperationException("The capture overlay must be hidden and bound exactly once.");
        // Complete allocations before publishing the only frame this window can display.
        var bitmap = ImageTransfer.ToDisplayBitmap(frame);
        var selected = new SelectionModel(frame.Bounds, selection.AspectWidth, selection.AspectHeight);
        if (captureBounds != frame.Bounds)
        {
            monitors = geometry.GetDisplays();
            toolbarDpi = 0;
        }
        captureBounds = frame.Bounds;
        selection = selected;
        lastPhysicalCursor = readCursor();
        cursor = ClampPixel(lastPhysicalCursor);
        if (pickColor) selection.Select(new PixelRect(cursor.X, cursor.Y, 1, 1));
        frozenFrame = frame;
        frozenBitmap = bitmap;
        // Include the first pixel sample in the initial layout. A stationary pointer
        // then needs no second full-screen invalidation from StartInteraction.
        UpdateMagnifier();
        bitmapReadyQpc = Stopwatch.GetTimestamp();
        RefreshSelectionVisuals();
        if (handle != 0) ApplyPhysicalBounds();
    }

    internal void ReleasePreparedSurface()
    {
        Dispatcher.VerifyAccess();
        try { if (!closed) Close(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // EnsureHandle can fail after allocating a partial native surface.
            closed = true;
            panelQuery?.Cancel(); shell = null;
            pointerTimer.Stop();
            CompositionTarget.Rendering -= OnPointerFrame;
            source?.RemoveHook(WindowHook);
            if (handle != 0) HwndSource.FromHwnd(handle)?.Dispose();
            completion.TrySetResult(null);
            regionCompletion.TrySetResult(null);
            regionSelected = null;
        }
        finally
        {
            if (closed)
            {
                // Closed subscribers still need to distinguish a bound capture from a
                // shell lost before readback. Release pixels only after they have run.
                // The frame can be shared with the successor editor; never erase it.
                frozenFrame = null!;
                frozenBitmap = null!;
                sampleBitmap = null;
                samplePixels = null;
                if (surface is not null)
                {
                    // Its retained drawing also references the bitmap. Detach it and
                    // drop our reference even if a completed task retains this window.
                    if (VisualTreeHelper.GetParent(surface) is Panel parent) parent.Children.Remove(surface);
                    surface = null!;
                }
                source = null;
            }
        }
    }

    private void StartInteraction()
    {
        if (interactionStarted || !started || !IsFrameBound || !IsVisible || closed || closing) return;
        interactionStarted = true;
        if (!IsActive) Activate();
        if (!surface.Focus()) Keyboard.Focus(surface);
        RefreshPointer(detectWindow: false);
        // Complete the first real frame before a background hover can repaint it. Pointer
        // and keyboard requests remain live even before this once-only notification.
        ContentRendered += FirstHover;
        if (!closed && !closing) pointerTimer.Start();
    }

    internal CaptureMetrics? Metrics { get; set; }
    internal long CaptureStart { get; set; }
    private void FirstHover(object? sender, EventArgs e)
    {
        ContentRendered -= FirstHover;
        if (IsFrameBound && started && IsVisible) Metrics?.Record(CaptureStage.SelectionRendered, CaptureStart, Stopwatch.GetTimestamp());
        if (!closed && !closing && !regionHandoffPending && !selection.IsDragging) shell?.RaiseIfStillForeground(handle);
        if (!closed && !closing && !regionHandoffPending && !selection.IsDragging) RefreshPointer();
    }

    private void ShowBoundSurface()
    {
        if (!IsFrameBound) throw new InvalidOperationException("A real capture frame must be bound before showing the overlay.");
        // Activate only once WPF has attached the bound visual; StartInteraction owns focus.
        ShowActivated = false;
        PresentationTiming.Begin(this);
        Show();
        // Remain safe if Loaded occurred earlier; only a real, bound Show may
        // activate the overlay and begin sampling the pointer.
        StartInteraction();
    }

    public PixelRect? SelectedBounds => selection.Selection;

    // Read-only rendering evidence for the owned-window layout regression.
    internal Rect LastMagnifierBounds { get; private set; } = Rect.Empty;
    internal long LastSurfaceRenderQpc { get; private set; }
    internal bool LastSurfaceRenderHadFrame { get; private set; }
    internal PixelRect? LastRenderedHighlight { get; private set; }
    internal long FirstBoundSurfaceRenderQpc { get; private set; }
    internal PixelRect? FirstRenderedHighlight { get; private set; }

    /// <summary>G01 闭环诊断只读快照；不参与产品决策，不改变对外行为。</summary>
    public IReadOnlyList<WindowCandidate> CandidateSnapshot => candidates.ToArray();

    /// <summary>G01 闭环诊断：当前候选序号（与界面「窗口 k/N」一致）。</summary>
    public int CandidateIndex => candidateIndex;

    /// <summary>G01 闭环诊断：候选查询失败降级提示。</summary>
    public string? CandidateError => candidateError;

    /// <summary>Region-only selection used by inline editing; the frozen frame is never recaptured.</summary>
    public Task<PixelRect?> SelectRegionAsync()
    {
        Dispatcher.VerifyAccess();
        if (!IsFrameBound && !closed) throw new InvalidOperationException("No capture frame has been bound.");
        if (!started && !closed)
        {
            started = true;
            try { ShowBoundSurface(); }
            catch (Exception error)
            {
                regionCompletion.TrySetException(error);
                ReleasePreparedSurface();
            }
        }
        return regionCompletion.Task;
    }

    // Only the Workbench inline path holds the old surface during the synchronous
    // Show of its successor. Other selection callers keep close-before-return.
    internal Task<PixelRect?> SelectRegionForQuickEditAsync(Action<PixelRect>? onSelected = null)
    {
        Dispatcher.VerifyAccess();
        if (!regionOnly || started || closed) throw new InvalidOperationException("The region handoff must start on a fresh region-only overlay.");
        retainRegionForHandoff = true;
        // An explicit same-thread callback avoids relying on Task continuation
        // inlining: WPF can still post an await continuation to its Dispatcher.
        // The callback only starts the editor; editing/output remain asynchronous.
        regionSelected = onSelected;
        return SelectRegionAsync();
    }

    internal bool HasPendingRegionHandoff => regionHandoffPending && !closing && !closed;

    internal T HandoffRegion<T>(Func<T> showNext, bool presentFirst = false)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(showNext);
        if (!HasPendingRegionHandoff) throw new OperationCanceledException("The selected region was cancelled before the editor opened.");
        handingOffActivation = true;
        try
        {
            T result = showNext();
            retireAfterRender = presentFirst && completingRegion && !Dispatcher.HasShutdownStarted;
            return result;
        }
        finally
        {
            handingOffActivation = false;
            if (!retireAfterRender)
            {
                regionHandoffPending = false;
                CloseSelectedRegion();
            }
        }
    }

    internal void ConfigureQuickText()
    {
        if (!regionOnly || started) throw new InvalidOperationException("框选提字需要尚未显示的区域选框。");
        instructions.Text = UiText.T("拖选松手或单击窗口后在本机提字 · 滚轮 / Tab 切换层级 · F2 控件 / Ctrl+F2 画面\n方向键微调 · Enter 提字 · Esc 取消");
        confirmButton.Content = UiText.T("提取文字  Enter");
        AutomationProperties.SetName(confirmButton, "提取选区文字");
    }

    internal void ConfigureQuickCopy()
    {
        if (!regionOnly || started) throw new InvalidOperationException("快截模式需要尚未显示的区域选框。");
        copyOnRelease = true;
        instructions.Text = UiText.T("拖动松手或单击已识别的窗口即复制 · 滚轮 / Tab 切换层级 · F2 控件 / Ctrl+F2 画面\n方向键微调 · Enter 复制 · Esc 取消");
        confirmButton.Content = "复制选区  Enter";
        AutomationProperties.SetName(confirmButton, "复制当前选区");
        AutomationProperties.SetName(surface, "拖选松手复制到剪贴板。Enter 复制，Esc 取消。");
    }

    internal string? LastRegionHint { get; set; }

    internal void OfferLastRegion(PixelRect bounds)
    {
        LastRegionHint = "Alt+R 重用上次成功截图的选区";
        // Window-local shortcut: the global capture binding and the existing R gesture stay intact.
        var command = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(command, (_, _) => CompleteRegion(bounds),
            (_, args) => args.CanExecute = IsFrameBound && frozenFrame.Bounds.Contains(bounds) && !bounds.IsEmpty &&
                regionOnly && !closed && !closing && !regionHandoffPending && !selection.IsDragging));
        InputBindings.Add(new KeyBinding(command, Key.R, ModifierKeys.Alt));
    }

    private void CompleteRegion(PixelRect bounds)
    {
        if (closed || closing || regionHandoffPending) return;
        selectionFinalizedQpc = Stopwatch.GetTimestamp();
        if (retainRegionForHandoff)
        {
            regionHandoffPending = true;
            pointerTimer.Stop();
            IsHitTestVisible = false;
        }
        if (IsMouseCaptured) ReleaseMouseCapture();
        captureReleasedQpc = Stopwatch.GetTimestamp();
        var selected = regionSelected;
        regionSelected = null;
        completingRegion = true;
        try
        {
            handoffEnteredQpc = Stopwatch.GetTimestamp();
            selected?.Invoke(bounds);
            if (retireAfterRender)
            {
                // Let the newly bound layer submit its first render before retiring the
                // frozen backdrop. Signal completion only after the native window is gone.
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (closed || closing) return;
                    completingRegion = true;
                    try
                    {
                        // The successor has submitted its own pixels. Retire the compositor layer
                        // before WPF tears down the full-screen HWND; Close remains authoritative.
                        int cloak = 1;
                        try
                        {
                            if (DwmSetWindowAttribute(handle, 13, ref cloak, sizeof(int)) == 0 && source is { IsDisposed: false })
                                source.RootVisual = null;
                        }
                        catch (InvalidOperationException) { /* The HWND may already be detaching. */ }
                        finally { if (!closed && !closing) CloseSelectedRegion(); }
                        regionCompletion.TrySetResult(bounds);
                        completionSetQpc = Stopwatch.GetTimestamp();
                    }
                    catch (Exception error) { regionCompletion.TrySetException(error); }
                    finally { completingRegion = false; }
                }));
                return;
            }
            regionCompletion.TrySetResult(bounds);
            completionSetQpc = Stopwatch.GetTimestamp();
        }
        catch (Exception error)
        {
            regionCompletion.TrySetException(error);
            CloseSelectedRegion();
        }
        finally { completingRegion = false; }
        if (!retainRegionForHandoff) CloseSelectedRegion();
    }

    private void CloseSelectedRegion()
    {
        closeEnteredQpc = Stopwatch.GetTimestamp();
        Close();
        closeReturnedQpc = Stopwatch.GetTimestamp();
        if (retireAfterRender) Metrics?.Record(CaptureStage.EditorHandoff,mouseUpEnteredQpc,closeReturnedQpc);
    }

    public Task<CaptureFrame?> SelectAsync()
    {
        Dispatcher.VerifyAccess();
        if (!IsFrameBound && !closed) throw new InvalidOperationException("No capture frame has been bound.");
        if (!started && !closed)
        {
            started = true;
            try { ShowBoundSurface(); }
            catch (Exception error)
            {
                completion.TrySetException(error);
                ReleasePreparedSurface();
            }
        }
        return completion.Task;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (closed || regionHandoffPending || PointerOverActions) return;
        RefreshPointer(detectWindow: false);
        if (pickColor)
        {
            Confirm();
            e.Handled = true;
            return;
        }
        if (e.ClickCount >= 2 && selection.Selection is { IsEmpty: false })
        {
            Confirm();
            e.Handled = true;
            return;
        }
        mouseDownPoint = cursor;
        InvalidateWindowRequest();
        candidateRevision++;
        selection.BeginDrag(BeginSnappedDrag());
        if (Keyboard.IsKeyDown(Key.Space)) selection.SetDragPan(true, cursor);
        dragMoved = false;
        selectionFromWindow = false;
        if (!CaptureDragPointer()) selection.EndDrag();
        surface.Focus();
        RefreshSelectionVisuals();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (closed || regionHandoffPending) return;
        // Latch the first movement even if the pointer returns to the anchor before the next frame.
        if (selection.IsDragging && !dragMoved) RefreshPointerAndDrag();
        // High polling-rate mice can send many moves before the next displayed frame.
        // Sample once per composition tick; button-down/up still sample synchronously.
        if (!pointerFramePending)
        {
            pointerFramePending = true;
            CompositionTarget.Rendering += OnPointerFrame;
        }
    }

    private void OnPointerFrame(object? sender, EventArgs args)
    {
        // A permanent Rendering subscription keeps WPF drawing even while the pointer
        // is idle and can starve first-presentation work. Request only the pending frame.
        CompositionTarget.Rendering -= OnPointerFrame;
        if (!pointerFramePending) return;
        pointerFramePending = false;
        RefreshPointerAndDrag();
    }

    private void RefreshPointerAndDrag()
    {
        if (closed || regionHandoffPending) return;
        var previousCursor = cursor;
        RefreshPointer();
        if (closed || !selection.IsDragging) return;
        if (cursor != mouseDownPoint) dragMoved = true;
        if (dragMoved)
        {
            var previousSelection = selection.Selection;
            UpdateDragPoint();
            if (cursor != previousCursor || selection.Selection != previousSelection) surface.InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (regionOnly) mouseUpEnteredQpc = Stopwatch.GetTimestamp();
        base.OnMouseLeftButtonUp(e);
        if (regionHandoffPending || !selection.IsDragging) return;
        RefreshPointer();
        if (regionOnly) pointerRefreshedQpc = Stopwatch.GetTimestamp();
        if (cursor != mouseDownPoint) dragMoved = true;
        if (dragMoved)
        {
            UpdateDragPoint();
            selection.EndDrag();
        }
        else
        {
            selection.Clear();
            if (IsMouseCaptured) ReleaseMouseCapture();
            RefreshSelectionVisuals();
            RequestWindowSelection(confirm: false);
            e.Handled = true;
            return;
        }
        if (regionOnly && selection.Selection is { IsEmpty: false } region) { e.Handled = true; CompleteRegion(region); return; }
        if (IsMouseCaptured) ReleaseMouseCapture();
        RefreshSelectionVisuals();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!selection.IsDragging) return;
        selection.EndDrag();
        RefreshSelectionVisuals();
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key == Key.Space && selection.IsDragging && !regionHandoffPending)
        {
            RefreshPointerAndDrag();
            selection.SetDragPan(false, cursor);
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!e.Handled && Keyboard.Modifiers == ModifierKeys.None && !PointerOverActions &&
            Mouse.LeftButton == MouseButtonState.Released)
            e.Handled = StepCandidateByWheel(e.Delta);
    }

    internal bool StepCandidateByWheel(int delta)
    {
        if (pickColor || selection.IsDragging || selection.Selection is not null || closing || closed ||
            regionHandoffPending || candidates.Count == 0 || HoverBounds is null)
        {
            wheelRemainder = 0;
            return false;
        }
        // Reuse the hover snapshot. Never block input on a fresh UIA lookup.
        wheelRemainder += Math.Clamp(delta, -1200, 1200);
        int steps = wheelRemainder / 120;
        wheelRemainder %= 120;
        if (steps == 0) return true;
        var levels = candidates.Select((item, index) => (item.Bounds, index))
            .Where(pair => pair.Bounds.Contains(cursor))
            .OrderBy(pair => (long)pair.Bounds.Width * pair.Bounds.Height)
            .DistinctBy(pair => pair.Bounds).ToArray();
        int current = Array.FindIndex(levels, pair => pair.Bounds == candidates[candidateIndex].Bounds);
        if (current < 0) return false;
        if (levels.Length == 1 && steps < 0 && CurrentDetection == WindowDetection.Controls &&
            fineCandidates.Length == 0 && requestPoint is null && fineLookup is null &&
            wheelLookup != (cursor, candidates[candidateIndex].Handle))
        {
            // Some applications expose children only through UI Automation. Ask at most once
            // for this hover point and leave an explicit F2 retry available on slow providers.
            wheelLookup = (cursor, candidates[candidateIndex].Handle);
            RequestFinePick();
            return true;
        }
        int target = Math.Clamp(current + steps, 0, levels.Length - 1);
        if (target != current)
        {
            candidateIndex = levels[target].index;
            tabbedCandidate = candidates[candidateIndex].Handle;
            tabbedBounds = candidates[candidateIndex].Bounds;
            RefreshSelectionVisuals();
        }
        return true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (regionHandoffPending) { e.Handled = true; Close(); return; }
        if (selection.Selection is null) Close(); else ResetSelection();
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Space && selection.IsDragging && !regionHandoffPending)
        {
            if (!e.IsRepeat) { RefreshPointerAndDrag(); snapTarget=null; selection.SetDragPan(true, cursor); }
            e.Handled = true;
            return;
        }
        // Cancellation must remain available while Shift constrains a drag or other modifiers are held.
        if (e.Key == Key.Escape || e.SystemKey == Key.Escape)
        {
            e.Handled = true; Close(); return;
        }
        if (regionHandoffPending) { e.Handled = true; return; }
        if (pickColor && e.Key == Key.Enter)
        {
            e.Handled = true; Confirm(); return;
        }
        if (e.Key == Key.F3 && !pickColor && !selection.IsDragging && selection.Selection is null &&
            (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift))
        {
            if (!e.IsRepeat)
            {
                if (Keyboard.Modifiers == ModifierKeys.Shift) _ = RememberDetectionAsync();
                else CycleDetection();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F2 && !pickColor && !selection.IsDragging && selection.Selection is null)
        {
            if (!e.IsRepeat) RequestControl(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab)
        {
            if (pickColor) return;
            if (!selection.IsDragging && candidates.Count > 0 && (selection.Selection is null || selectionFromWindow))
            {
                candidateIndex = (candidateIndex + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? candidates.Count - 1 : 1)) % candidates.Count;
                tabbedCandidate = candidates[candidateIndex].Handle;
                tabbedBounds = candidates[candidateIndex].Bounds;
                if (selectionFromWindow) selection.Select(WindowOutputBounds(candidates[candidateIndex]));
                RefreshSelectionVisuals();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None)
        {
            ResetSelection();
            e.Handled = true;
            return;
        }
        var delta = e.Key switch
        {
            Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
        };
        if (delta == (0, 0) || selection.IsDragging) return;
        if (pickColor)
        {
            cursor = new PixelPoint((int)Math.Clamp((long)cursor.X + delta.Item1, frozenFrame.Bounds.X, frozenFrame.Bounds.Right - 1),
                (int)Math.Clamp((long)cursor.Y + delta.Item2, frozenFrame.Bounds.Y, frozenFrame.Bounds.Bottom - 1));
            selection.Select(new PixelRect(cursor.X, cursor.Y, 1, 1));
            UpdateMagnifier();
            PositionToolbar();
            RefreshSelectionVisuals();
            e.Handled = true;
            return;
        }
        if (selection.Selection is null)
            selection.Select(HoverBounds ?? new PixelRect(cursor.X, cursor.Y, 1, 1));
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) selection.Resize(delta.Item1, delta.Item2);
        else selection.Move(delta.Item1, delta.Item2);
        RefreshSelectionVisuals();
        e.Handled = true;
    }

    private PixelRect? HoverBounds
    {
        get
        {
            if (pickColor || candidates.Count == 0) return null;
            var candidate = candidates[Math.Min(candidateIndex, candidates.Count - 1)];
            // The configured margin is visible output, never a new hit target over another window.
            return candidate.Bounds.Contains(cursor) ? WindowOutputBounds(candidate) : null;
        }
    }

    private PixelRect WindowOutputBounds(WindowCandidate candidate) => windowMargins.ApplyTo(candidate, frozenFrame.Bounds);

    private void Confirm()
    {
        if (!IsFrameBound || closed || regionHandoffPending || selection.IsDragging) return;
        if (pickColor) selection.Select(new PixelRect(cursor.X, cursor.Y, 1, 1));
        if (selection.Selection is null) { RequestWindowSelection(confirm: true); return; }
        if (selection.Selection is not { IsEmpty: false } bounds) return;
        if (regionOnly) { CompleteRegion(bounds); return; }
        completion.TrySetResult(frozenFrame.Crop(bounds));
        Close();
    }

    private void ResetSelection()
    {
        selection.Clear();
        if (pickColor) selection.Select(new PixelRect(cursor.X, cursor.Y, 1, 1));
        selectionFromWindow = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        RestartDetection();
    }

    private void ApplyPhysicalBounds()
    {
        if (closed || handle == 0 || positioned) return;
        positioned = true;
        try
        {
            var bounds = captureBounds;
            uint actualDpi = geometry.GetDpiForWindow(handle);
            bool boundsMatch = NativeBoundsMatch();
            double scale = actualDpi / 96d;
            // Show and the initial DPI notification can follow SourceInitialized with
            // exactly the layout already submitted. Only reuse a verified physical fit.
            if (boundsMatch && actualDpi == dpi && VisualTreeHelper.GetDpi(this).DpiScaleX == scale &&
                toolbar.IsMeasureValid && toolbar.IsArrangeValid &&
                Math.Round(surface.ActualWidth * scale) == bounds.Width &&
                Math.Round(surface.ActualHeight * scale) == bounds.Height)
            {
                ReusedLayoutCount++;
                return;
            }
            if (!boundsMatch)
            {
                if (!SetWindowPos(handle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法定位截图覆盖层。");
                NativePlacementCount++;
            }
            dpi = geometry.GetDpiForWindow(handle);
            PositionToolbar();
            surface.InvalidateVisual();
            LayoutRefreshCount++;
        }
        finally { positioned = false; }
    }

    private bool NativeBoundsMatch() => GetWindowRect(handle, out var actual) &&
        actual.Left == captureBounds.X && actual.Top == captureBounds.Y &&
        actual.Right == captureBounds.Right && actual.Bottom == captureBounds.Bottom;

    private void RefreshPointer(bool detectWindow = true)
    {
        if (!IsFrameBound || !started || !IsVisible || closed || regionHandoffPending) return;
        try
        {
            var physical = readCursor();
            bool physicallyMoved = physical != lastPhysicalCursor;
            lastPhysicalCursor = physical;
            // Keyboard nudges remain selected until the physical cursor actually moves.
            // Hovering the confirmation toolbar must not silently change the selected color.
            if (pickColor && ((sampleBitmap is not null && !physicallyMoved) || toolbar.IsMouseOver)) return;
            var next = ClampPixel(physical);
            if (cursor != next || sampleBitmap is null) UpdatePointerPosition(next);
            int refreshMs = lastQueriedPoint == cursor ? IdleCandidateRefreshMs : CandidateRefreshMs;
            if (detectWindow && !pickColor && !selection.IsDragging && selection.Selection is null && !PointerOverActions && !queryPending &&
                temporaryDetection != WindowDetection.Manual &&
                (boundaryLookupNeeded || Environment.TickCount64 - lastQueryAt >= refreshMs))
                _ = QueryCandidatesAsync(cursor);
        }
        catch (Win32Exception)
        {
            // A locked/disconnected desktop cannot safely retain an interactive frozen overlay.
            Close();
        }
    }

    private void UpdatePointerPosition(PixelPoint point)
    {
        var previousHover = HoverBounds;
        var previousCandidates = candidates;
        var previousFineStatus = fineStatus;
        if (cursor != point)
        {
            pointerRevision++;
            lastQueriedPoint = null;
            // A released mouse click already chose a screen coordinate. A hover or
            // accessibility request tracks the pointer and can safely be discarded.
            if (requestPoint is null || windowRequest == WindowRequest.Fine) InvalidateWindowRequest();
            DropFineCandidates();
            if (!selection.IsDragging && selection.Selection is null && requestPoint is null)
            {
                bool crossedRoot = hoveredRoot is { } root && IsInsideHoveredRoot(root, cursor) != IsInsideHoveredRoot(root, point);
                bool crossedChild = nativeSnapshot.Any(item => item.IsChild && item.Bounds.Contains(cursor) != item.Bounds.Contains(point));
                if (crossedRoot || crossedChild)
                {
                    candidateRevision++;
                    boundaryLookupNeeded = true;
                    // Keep only the enclosing app between child hits. An adjacent or
                    // overlapping app needs a fresh top-level hit.
                    candidates = crossedRoot ? [] : nativeSnapshot.Where(item => !item.IsChild && item.Bounds.Contains(point)).ToArray();
                    if (crossedRoot) nativeSnapshot = [];
                    candidateIndex = 0;
                    tabbedCandidate = null;
                    tabbedBounds = null;
                }
            }
        }
        cursor = point;
        if (pickColor) selection.Select(new PixelRect(cursor.X, cursor.Y, 1, 1));
        if (selection.Selection is null && HoverBounds is null)
        {
            tabbedCandidate = null;
            int containing = 0;
            // Leaving a child control is not leaving the app. Keep an enclosing
            // highlight until discovery resolves the newly hovered child.
            while (containing < candidates.Count && !candidates[containing].Bounds.Contains(cursor)) containing++;
            if (containing < candidates.Count) candidateIndex = containing;
            else
            {
                candidates = [];
                candidateIndex = 0;
                lastQueriedPoint = null;
            }
        }
        UpdateMagnifier();
        // The drag path presents the current pointer and selection together.
        // Its hidden help panel only needs placement when the drag ends.
        if (selection.IsDragging) return;
        PositionToolbar();
        if (pickColor || previousHover != HoverBounds || previousCandidates != candidates || previousFineStatus != fineStatus)
            RefreshSelectionVisuals();
        else surface.InvalidateVisual();
    }

    private void ApplyCandidates(IReadOnlyList<WindowCandidate> found, PixelPoint point)
    {
        var visible = found.Select(candidate => candidate with { Bounds = candidate.Bounds.Intersect(frozenFrame.Bounds) })
            .Where(candidate => candidate.Bounds.Contains(cursor) && (point == cursor || !candidate.IsChild ||
                // A late hover must not undo Tab while the chosen child still encloses the pointer.
                (candidate.Handle == tabbedCandidate && candidate.Bounds == tabbedBounds))).ToArray();
        // A projected highlight is only visual. Click, Enter and F2 still need an exact hit.
        lastQueriedPoint = point == cursor ? point : null;
        SetCandidateSnapshot(IncludeFineCandidates(visible, point));
    }

    private void SetCandidateSnapshot(WindowCandidate[] visible)
    {
        // Default to the top-level window. Exact bounds distinguish accessibility
        // elements sharing an HWND when the user explicitly chose one.
        int selected = tabbedCandidate is nint handle
            ? Array.FindIndex(visible, item => item.Handle == handle && (tabbedBounds is null || item.Bounds == tabbedBounds))
            : -1;
        if (selected < 0)
        {
            tabbedCandidate = null;
            tabbedBounds = null;
            selected = Array.FindIndex(visible, item => !item.IsChild);
            selected = Math.Max(0, selected);
        }
        if (candidateError is null && selected == candidateIndex && visible.SequenceEqual(candidates)) return;
        wheelRemainder = 0;
        candidates = visible;
        candidateIndex = selected;
        candidateError = null;
        RefreshSelectionVisuals();
    }

    private void ApplyCandidateFailure(PixelPoint point)
    {
        bool changed = candidates.Count != 0 || candidateError is null;
        candidates = [];
        nativeSnapshot = [];
        DropFineCandidates();
        candidateIndex = 0;
        tabbedCandidate = null;
        candidateError = "窗口识别暂不可用；仍可拖动选择。";
        lastQueriedPoint = point;
        if (changed) RefreshSelectionVisuals();
    }

    private async Task QueryCandidatesAsync(PixelPoint point)
    {
        queryPending = true;
        boundaryLookupNeeded = false;
        var requestedMode = temporaryDetection;
        lastQueryAt = Environment.TickCount64;
        int revision = candidateRevision;
        long queryPointerRevision = pointerRevision;
        try
        {
            var hit = await Task.Run(() => DetectWindow(point, requestedMode));
            var found = hit.Candidates;
            if (!CanApplyCandidateResult(revision)) return;
            if (requestPoint == point && windowRequest != WindowRequest.Fine && queryPointerRevision >= requestedPointerRevision)
            {
                if (hit.Mode == WindowDetection.Manual)
                {
                    requestPoint = null;
                    if (cursor == point) ApplyWindowHit(hit, point);
                }
                else CompleteNativeSelection(found, point);
                return;
            }
            if (cursor == point && queryPointerRevision != pointerRevision)
            {
                boundaryLookupNeeded = true;
                return;
            }
            // Ignore obsolete misses, while still using a hit that contains the
            // newer cursor position. Fast pointer motion need not wait to stop.
            if (cursor != point && (!found.Any(candidate => candidate.Bounds.Contains(cursor)) ||
                hit.WindowsAbove.Any(bounds => bounds.Contains(cursor)))) return;
            ApplyWindowHit(hit, point);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            if (!CanApplyCandidateResult(revision)) return;
            if (requestPoint == point && windowRequest != WindowRequest.Fine && queryPointerRevision >= requestedPointerRevision)
            {
                CompleteNativeSelection([], point); return;
            }
            if (cursor == point && queryPointerRevision == pointerRevision) ApplyCandidateFailure(point);
        }
        finally
        {
            queryPending = false;
            if (requestPoint is { } waiting && CanApplyCandidateResult(candidateRevision) && (cursor == waiting || windowRequest != WindowRequest.Fine))
            {
                if (revision != candidateRevision || point != waiting || queryPointerRevision < requestedPointerRevision) _ = QueryCandidatesAsync(waiting);
                else FinishWindowRequest();
            }
            else if (boundaryLookupNeeded && CanApplyCandidateResult(candidateRevision) &&
                started && IsVisible && !PointerOverActions && temporaryDetection != WindowDetection.Manual)
                _ = QueryCandidatesAsync(cursor);
        }
    }

    private bool CanApplyCandidateResult(int revision) => revision == candidateRevision && !closed && !closing && !regionHandoffPending &&
        !selection.IsDragging && selection.Selection is null;

    private void UpdateMagnifier()
    {
        var width = Math.Min(13, frozenFrame.Width);
        var height = Math.Min(13, frozenFrame.Height);
        sampleBounds = new PixelRect(Math.Clamp(cursor.X - width / 2, frozenFrame.Origin.X, frozenFrame.Bounds.Right - width),
            Math.Clamp(cursor.Y - height / 2, frozenFrame.Origin.Y, frozenFrame.Bounds.Bottom - height), width, height);
        int stride = width * 4;
        if (sampleBitmap is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            sampleBitmap = bitmap;
            samplePixels = new byte[stride * height];
        }
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(frozenFrame.Bgra32, (sampleBounds.Y - frozenFrame.Origin.Y + y) * frozenFrame.Stride
                + (sampleBounds.X - frozenFrame.Origin.X) * 4, samplePixels!, y * stride, stride);
        bitmap.WritePixels(new Int32Rect(0, 0, width, height), samplePixels!, stride, 0);
        sampleColor = frozenFrame.GetPixel(cursor);
    }

    private void RefreshSelectionVisuals()
    {
        var bounds = selection.Selection ?? HoverBounds;
        // During a captured drag the large help/actions panel must not cover the pixels
        // being selected. The magnifier retains dimensions and the release/cancel hint.
        if (IsFrameBound && !selection.IsDragging && toolbar.Visibility == Visibility.Collapsed)
            PositionToolbar();
        toolbar.Visibility = selection.IsDragging ? Visibility.Collapsed : Visibility.Visible;
        confirmButton.IsEnabled = !selection.IsDragging && selection.Selection is { IsEmpty: false };
        if (selection.IsDragging) { surface.InvalidateVisual(); return; }
        selectionText.Text = bounds is { IsEmpty: false } rectangle
            ? $"{rectangle.Width} × {rectangle.Height} 像素 · 左上角 ({rectangle.X}, {rectangle.Y})" +
              (selection.Selection is null ? $" · 窗口 {candidateIndex + 1}/{candidates.Count}" : " · 可继续微调")
            : UiText.T("拖动创建选区，或移动鼠标识别窗口。");
        if (pickColor && IsFrameBound)
        {
            var color = frozenFrame.GetPixel(cursor);
            selectionText.Text = $"{color.Hex} · RGB {color.R}, {color.G}, {color.B}\n1 × 1 像素 · ({cursor.X}, {cursor.Y})";
        }
        if (!pickColor && selection.Selection is null)
        {
            if (CurrentDetection == WindowDetection.Manual) selectionText.Text = UiText.T("拖动创建选区。");
            selectionText.Text += "\n" + DetectionLabel(CurrentDetection) + " · F3 切换" +
                (DetectionRules is null ? "" : " · Shift+F3 记住此程序");
            if (detectionNotice is not null) selectionText.Text += "\n" + detectionNotice;
        }
        if (fineStatus is not null) selectionText.Text += "\n" + fineStatus;
        if (LastRegionHint is not null) selectionText.Text += "\n" + LastRegionHint;
        if (candidateError is not null) selectionText.Text += "\n" + candidateError;
        if (IsFrameBound && frozenFrame.Warnings.Any(x => x.Code == CaptureWarningCode.AllBlackFrame))
            selectionText.Text += "\n当前截图全黑：请核对受保护内容或桌面会话。";
        surface.InvalidateVisual();
    }

    private PixelPoint ClampPixel(PixelPoint point) => new(
        Math.Clamp(point.X, captureBounds.X, captureBounds.Right - 1),
        Math.Clamp(point.Y, captureBounds.Y, captureBounds.Bottom - 1));

    private PixelRect CurrentMonitorBounds => (monitors.FirstOrDefault(x => x.Bounds.Contains(cursor))?.Bounds ?? captureBounds).Intersect(captureBounds);

    private Rect ToDip(PixelRect rectangle)
    {
        var point = DisplayGeometryService.PhysicalToLocalDip(rectangle.Origin, captureBounds.Origin, dpi, dpi);
        var end = DisplayGeometryService.PhysicalToLocalDip(new PixelPoint(rectangle.Right, rectangle.Bottom), captureBounds.Origin, dpi, dpi);
        return new Rect(point.X, point.Y, Math.Max(0, end.X - point.X), Math.Max(0, end.Y - point.Y));
    }

    private void PositionToolbar()
    {
        var physicalMonitor = CurrentMonitorBounds;
        bool placeBelow = PlaceHelpBelow(physicalMonitor);
        if (toolbarMonitor == physicalMonitor && toolbarDpi == dpi && helpAtBottom == placeBelow) return;
        helpAtBottom = placeBelow;
        toolbarMonitor = physicalMonitor;
        toolbarDpi = dpi;
        var monitor = ToDip(physicalMonitor);
        toolbar.Width = Math.Max(120, Math.Min(760, monitor.Width - 32));
        Canvas.SetLeft(toolbar, monitor.Left + Math.Max(0, (monitor.Width - toolbar.Width) / 2));
        if (placeBelow && !toolbar.IsMeasureValid)
            toolbar.Measure(new Size(toolbar.Width, double.PositiveInfinity));
        Canvas.SetTop(toolbar, placeBelow
            ? Math.Max(monitor.Top + 16, monitor.Bottom - Math.Max(136, toolbar.DesiredSize.Height) - 16)
            : monitor.Top + 16);
    }

    private void RenderSurface(DrawingContext context)
    {
        LastMagnifierBounds = Rect.Empty;
        LastSurfaceRenderQpc = Stopwatch.GetTimestamp();
        LastSurfaceRenderHadFrame = IsFrameBound;
        LastRenderedHighlight = null;
        if (!IsFrameBound) return;
        var entire = ToDip(frozenFrame.Bounds);
        context.DrawImage(frozenBitmap, entire);
        var highlighted = selection.Selection ?? HoverBounds;
        LastRenderedHighlight = highlighted;
        if (FirstBoundSurfaceRenderQpc == 0)
        {
            FirstBoundSurfaceRenderQpc = LastSurfaceRenderQpc;
            FirstRenderedHighlight = highlighted;
        }
        if (highlighted is { IsEmpty: false } bounds)
        {
            var area = ToDip(bounds);
            context.DrawRectangle(MaskBrush, null, new Rect(0, 0, entire.Width, Math.Max(0, area.Top)));
            context.DrawRectangle(MaskBrush, null, new Rect(0, area.Bottom, entire.Width, Math.Max(0, entire.Height - area.Bottom)));
            context.DrawRectangle(MaskBrush, null, new Rect(0, area.Top, Math.Max(0, area.Left), area.Height));
            context.DrawRectangle(MaskBrush, null, new Rect(area.Right, area.Top, Math.Max(0, entire.Width - area.Right), area.Height));
            context.DrawRectangle(null, OutlinePen, area);
            context.DrawRectangle(null, SelectionPen, area);
        }
        else context.DrawRectangle(MaskBrush, null, entire);
        if (sampleBitmap is null || (toolbar.IsVisible && PointerOverActions)) return;

        var monitor = ToDip(CurrentMonitorBounds);
        var point = DisplayGeometryService.PhysicalToLocalDip(cursor, frozenFrame.Origin, dpi, dpi);
        var imageWidth = sampleBounds.Width * magnifierScale * 96d / dpi;
        var imageHeight = sampleBounds.Height * magnifierScale * 96d / dpi;
        var panelWidth = Math.Max(238, imageWidth + 16);
        var hint = PointerHint;
        var panelHeight = imageHeight + (hint is null ? 78 : 96);
        var panelScale = Math.Min(1, Math.Min(monitor.Width / panelWidth, monitor.Height / panelHeight));
        if (panelScale <= 0) return;
        var left = point.X + 24;
        var top = point.Y + 24;
        if (left + panelWidth * panelScale > monitor.Right - 8) left = point.X - panelWidth * panelScale - 24;
        if (top + panelHeight * panelScale > monitor.Bottom - 8) top = point.Y - panelHeight * panelScale - 24;
        var excluded = selection.IsDragging && highlighted is { IsEmpty: false } dragged ? ToDip(dragged) : Rect.Empty;
        if (!selection.IsDragging && toolbar.IsVisible && toolbar.ActualWidth > 0 && toolbar.ActualHeight > 0)
            excluded = new Rect(Canvas.GetLeft(toolbar), Canvas.GetTop(toolbar), toolbar.ActualWidth, toolbar.ActualHeight);
        var panel = PlaceMagnifier(monitor, excluded, new Size(panelWidth * panelScale, panelHeight * panelScale), new Point(left, top));
        LastMagnifierBounds = panel;
        context.PushTransform(new MatrixTransform(panelScale, 0, 0, panelScale, panel.Left, panel.Top));
        context.DrawRoundedRectangle(PanelBrush, PanelPen, new Rect(0, 0, panelWidth, panelHeight), 6, 6);
        var imageRect = new Rect(8, 8, imageWidth, imageHeight);
        context.DrawImage(sampleBitmap, imageRect);
        var pixelSize = magnifierScale * 96d / dpi;
        var pixelRect = new Rect(imageRect.X + (cursor.X - sampleBounds.X) * pixelSize,
            imageRect.Y + (cursor.Y - sampleBounds.Y) * pixelSize, pixelSize, pixelSize);
        context.DrawRectangle(null, OutlinePen, pixelRect);
        context.DrawRectangle(null, PixelPen, pixelRect);
        var dimensions = highlighted is { } selected ? $"{selected.Width} × {selected.Height} px" : "尚未选择";
        var text = new FormattedText($"{sampleColor.Hex}  RGB {sampleColor.R}, {sampleColor.G}, {sampleColor.B}\n({cursor.X}, {cursor.Y}) · {magnifierScale}× 像素放大\n{dimensions}{(hint is null ? "" : "\n" + hint)}",
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, FeedbackTypeface, 12, Brushes.White, dpi / 96d)
        { MaxTextWidth = panelWidth - 16 };
        context.DrawText(text, new Point(8, imageRect.Bottom + 8));
        context.Pop();
    }

    /// <summary>Keep the drag feedback outside the selection whenever a complete panel fits.</summary>
    internal static Rect PlaceMagnifier(Rect monitor, Rect selected, Size size, Point preferred)
    {
        double width = Math.Min(size.Width, monitor.Width), height = Math.Min(size.Height, monitor.Height);
        Rect ClampTo(Rect area) => new(Math.Clamp(preferred.X, area.Left, area.Right - width),
            Math.Clamp(preferred.Y, area.Top, area.Bottom - height), width, height);
        var fallback = ClampTo(monitor);
        if (selected.IsEmpty || !monitor.IntersectsWith(selected)) return fallback;
        selected.Intersect(monitor);
        const double gap = 8;
        Rect best = Rect.Empty;
        double distance = double.PositiveInfinity;
        void ConsiderBand(double x, double y, double availableWidth, double availableHeight)
        {
            if (availableWidth < width || availableHeight < height) return;
            var candidate = ClampTo(new Rect(x, y, availableWidth, availableHeight));
            double dx = candidate.X - preferred.X, dy = candidate.Y - preferred.Y;
            double score = dx * dx + dy * dy;
            if (score < distance) { best = candidate; distance = score; }
        }
        ConsiderBand(monitor.Left, monitor.Top, monitor.Width, selected.Top - monitor.Top - gap);
        ConsiderBand(monitor.Left, selected.Bottom + gap, monitor.Width, monitor.Bottom - selected.Bottom - gap);
        ConsiderBand(monitor.Left, monitor.Top, selected.Left - monitor.Left - gap, monitor.Height);
        ConsiderBand(selected.Right + gap, monitor.Top, monitor.Right - selected.Right - gap, monitor.Height);
        if (!best.IsEmpty) return best;

        // A nearly/full-screen selection may leave no readable panel-sized exterior.
        // Keep feedback within this monitor and minimize the unavoidable overlap.
        double Overlap(Rect candidate)
        {
            candidate.Intersect(selected);
            return candidate.IsEmpty ? 0 : candidate.Width * candidate.Height;
        }
        double overlap = Overlap(fallback);
        foreach (var corner in new[] { monitor.TopLeft, new Point(monitor.Right - width, monitor.Top),
            new Point(monitor.Left, monitor.Bottom - height), new Point(monitor.Right - width, monitor.Bottom - height) })
        {
            var candidate = new Rect(corner, new Size(width, height));
            double candidateOverlap = Overlap(candidate);
            if (candidateOverlap < overlap) { fallback = candidate; overlap = candidateOverlap; }
        }
        return fallback;
    }

    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x007E && !closed) Dispatcher.BeginInvoke(new Action(Close)); // WM_DISPLAYCHANGE
        return 0;
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private sealed class OverlaySurface(CaptureOverlayWindow owner) : FrameworkElement
    {
        protected override void OnRender(DrawingContext drawingContext) => owner.RenderSurface(drawingContext);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}


