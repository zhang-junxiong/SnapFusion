using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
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
using SnapFusion.Infrastructure;
using SnapFusion.Editor;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App;

public sealed partial class WorkbenchWindow : Window
{
    private readonly ContentControl preview = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel emptyState = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 16), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock hotkeyWarning = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border hotkeyBanner = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 12, 6), Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6) };
    private readonly HotkeyService hotkeys = new();
    private readonly HotkeyService pinHotkeys = new();
    private readonly HotkeyService pinTopmostHotkeys = new();
    private readonly HotkeyService clipboardPinHotkeys = new();
    private readonly HotkeyService quickCopyHotkeys = new();
    private readonly HotkeyService quickTextHotkeys = new();
    private readonly HotkeyService recoverHotkeys = new();
    private readonly PinManager pins;
    private readonly ICaptureProvider captureProvider;
    private readonly Func<PixelPoint>? captureCursor;
    private readonly DisplayGeometryService geometry = new();
    private readonly AppSettingsStore settingsStore;
    private readonly string dataDirectory;
    private readonly SafeDiagnosticsLog diagnostics;
    private readonly HistoryService history;
    private readonly PinSessionService pinSessions;
    private IReadOnlyList<PinRestoreItem> unrestoredPins = [];
    private readonly DispatcherTimer checkpointTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly Button sensitiveButton;
    private readonly Button historyPauseButton;
    private readonly Button longOcr = new() { Content = UiText.T("识别长图…"), Visibility = Visibility.Collapsed, Padding = new(7, 2, 7, 2),
        ToolTip = UiText.T("整张识别或框选局部，使用当前合成图") };
    private bool hasLongImage;
    private readonly TextBlock captureHint = new() { FontSize = 12, TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly bool persistenceEnabled;
    private readonly Expander moreTools = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox retainEditable = new()
    {
        Content = UiText.T("下次输出保留可编辑原图（被遮挡内容可恢复）"), Margin = new Thickness(0, 2, 0, 2),
        ToolTip = "仅下次成功复制、保存或贴图时保存到本地历史。原图含裁剪、遮挡前内容；默认关闭。再次只存合成图会回收同条历史的可编辑原图。"
    };
    private HistoryView? historyPage;
    private PinManagementView? pinManagementPage;
    private bool applyingSettings;
    private long editablePolicyVersion;
    private int saveSequence;
    private Task? persistenceStartup;
    private Guid captureSessionId = Guid.NewGuid();
    private string sourceKind = "capture";
    private string? sourceApplication;
    private readonly ComboBox captureDelay = new() { ItemsSource = new[] { 0, 3, 5, 10 }, SelectedIndex = 0, Width = 65, Margin = new Thickness(0, 0, 12, 8) };
    private AdvancedToolsWindow? advancedWindow;
    private Task advancedWindowCleanup = Task.CompletedTask;
    private ScrollCaptureWindow? scrollWindow;
    private RecordingWindow? recordingWindow;
    private ComparisonWindow? comparisonWindow;
    private Task comparisonWindowCleanup = Task.CompletedTask;
    private BugAttachmentWindow? attachmentWindow;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? captureCancellation;
    private Action? captureRestore;
    private readonly bool exitOnClose;
    private readonly ComboBox monitors = new() { MinWidth = 180, Margin = new Thickness(0, 0, 8, 8), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button copyButton;
    private readonly Button saveButton;
    private readonly Button pinButton;
    private readonly Button cancelOutputButton;
    private readonly Button openImageButton;
    private readonly Button filePinButton;
    private readonly Button cancelImportButton;
    private CancellationTokenSource? importCancellation;
    internal bool IsImportPending => importCancellation is not null;
    internal void CancelCurrentImport() => importCancellation?.Cancel();
    private CancellationTokenSource? outputCancellation;
    private readonly Dictionary<CancellationTokenSource, TaskCompletionSource> pendingOutputs = [];
    internal bool IsOutputPending => outputCancellation is not null;
    internal Task PendingCommand { get; private set; } = Task.CompletedTask;
    internal long CapturePreparationStartedQpc { get; private set; }
    internal long CaptureWindowsHiddenQpc { get; private set; }
    internal long CaptureDesktopReadyQpc { get; private set; }
    internal long CaptureBarriersCompletedQpc { get; private set; }
    internal long QuickEditorPreparationStartedQpc { get; private set; }
    internal long QuickEditorPreparationCompletedQpc { get; private set; }
    internal object? LastCaptureFailure { get; private set; }
    internal object CapturePreparationDiagnostics => new
    {
        CapturePreparationStartedQpc, CaptureWindowsHiddenQpc, CaptureDesktopReadyQpc, CaptureBarriersCompletedQpc,
        Recording = recordingWindow?.CoreCaptureDiagnostics
    };
    internal void CancelCurrentOutput() => outputCancellation?.Cancel();
    private readonly TrayService? tray;
    internal bool IsTrayRegistered => tray?.IsRegistered == true;
    private AppSettings settings;
    private BitmapSource? image;
    private EditorView? editor;
    private PixelPoint? imageOrigin;
    private long editRevision;
    private long exportedRevision;
    private bool unsavedCapture;
    private bool confirmingReplacement;
    private CaptureOverlayWindow? overlay;
    private QuickEditWindow? activeQuickEdit;
    private CaptureCopyNotice? captureCopyNotice;
    private Task quickEditCleanup = Task.CompletedTask;
    private bool capturing;
    private bool exiting;
    private bool exitCheckpointPending;
    private bool exitCleanupPending;
    private ExitInteractionBarrier? exitInteractions;
    private bool exitSaveFailed;
    private readonly WrapPanel exitFailureActions = new() { Visibility = Visibility.Collapsed };
    private Button? themeButton;
    private Action? refreshShell;

    internal static WorkbenchWindow CreatePrimary()
    {
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SnapFusion");
        var store=new AppSettingsStore(Path.Combine(dir,"config.json"));
        var loaded=store.Load();
        UiText.Initialize(loaded.Settings.Language);
        return new(true,dir,new GdiCaptureProvider(),null,store,loaded);
    }

    public WorkbenchWindow(bool exitOnClose = true, string? dataDirectory = null)
        : this(exitOnClose, dataDirectory, new GdiCaptureProvider()) { }

    internal WorkbenchWindow(bool exitOnClose, string? dataDirectory, ICaptureProvider captureProvider, Func<PixelPoint>? captureCursor = null,
        AppSettingsStore? initialStore = null, SettingsLoadResult? initialSettings = null)
    {
        this.captureProvider = captureProvider ?? throw new ArgumentNullException(nameof(captureProvider));
        this.captureCursor = captureCursor;
        this.exitOnClose = exitOnClose;
        persistenceEnabled = exitOnClose || dataDirectory is not null;
        this.dataDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFusion");
        settingsStore = initialStore ?? new AppSettingsStore(Path.Combine(this.dataDirectory, "config.json"));
        diagnostics = new SafeDiagnosticsLog(Path.Combine(this.dataDirectory, "logs"));
        history = new HistoryService(Path.Combine(this.dataDirectory, "history"), diagnostics,
            message => Dispatcher.BeginInvoke(() => { if (!exiting) status.Text = message; }));
        pinSessions = new PinSessionService(Path.Combine(this.dataDirectory, "pins"), diagnostics);
        pins = new PinManager(bitmap => _ = CopyPinnedImageAsync(bitmap), bitmap => _ = SavePinnedImageAsync(bitmap), selectText: SelectPinTextAsync, edit: EditPin);
        Title = UiText.T("SnapFusion · 截图工作台");
        Width = 1120; Height = 820; MinWidth = 840; MinHeight = 600;
        InitializeWorkAreaSizing();
        var loaded = initialSettings ?? settingsStore.Load(); settings = loaded.Settings;
        if (loaded.IsReadOnly || loaded.WarningCode == "CONFIG_READ_FAILED") settings = settings with { SensitiveMode = true, HistoryEnabled = false };
        UiTheme.Apply(UiTheme.Parse(settings.Theme));
        var layout = new DockPanel();
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        var actions = new WrapPanel();
        var outputs = new WrapPanel();
        var preferences = new WrapPanel();
        var captureButton = AddButton(actions, "区域 / 窗口截图", async () => await CaptureAsync(selectRegion: true), "PrimaryButton");
        var regionLibraryButton = AddButton(actions, "最近与常用选区…", OpenRegionLibraryAsync);
        var repeatRegionButton = AddButton(actions, "重截上次区域", RepeatLastRegionAsync);
        repeatRegionButton.ToolTip = "在当前屏幕上重用上次成功复制、保存或贴图的选区。普通截图时也可按 Alt+R；首次使用时请框选。";
        openImageButton = AddButton(actions, "打开图片…", () => OpenImageAsync());
        var secondary = new WrapPanel();
        AddButton(secondary, "快截复制", CaptureToClipboardAsync);
        AddButton(secondary, "框选提字", CaptureTextAsync);
        AddButton(secondary, "当前屏幕", async () => await CaptureAsync(false, MonitorUnderPointer(), inlineOutput: true));
        AddButton(secondary, "全部屏幕", async () => await CaptureAsync(false, inlineOutput: true));
        monitors.DisplayMemberPath = "Label";
        monitors.DropDownOpened += (_, _) => RefreshMonitors();
        RefreshMonitors(); secondary.Children.Add(monitors);
        AddButton(secondary, "截取指定屏幕", async () => { if (monitors.SelectedItem is MonitorChoice selected) await CaptureAsync(false, selected.Bounds, inlineOutput: true); });
        copyButton = AddButton(outputs, "复制  Ctrl+C", CopyAsync); copyButton.IsEnabled = false;
        saveButton = AddButton(outputs, "保存…  Ctrl+S", SaveAsync); saveButton.IsEnabled = false;
        pinButton = AddButton(outputs, "贴出当前图", PinCurrentAsync); pinButton.IsEnabled = false;
        // Keep accessible command names and shortcuts; the visible toolbar uses
        // concise labels so primary actions never require horizontal scrolling.
        void CompactCaption(Button button, string caption)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(TextBlock.TextProperty, caption);
            button.ContentTemplate = new DataTemplate { VisualTree = text };
            button.ToolTip ??= button.Content;
        }
        CompactCaption(captureButton, UiText.T("新建截图"));
        CompactCaption(regionLibraryButton, UiText.T("常用选区"));
        CompactCaption(repeatRegionButton, UiText.T("重截"));
        CompactCaption(openImageButton, UiText.T("打开图片"));
        CompactCaption(copyButton, UiText.T("复制"));
        CompactCaption(saveButton, UiText.T("保存"));
        CompactCaption(pinButton, UiText.T("贴图"));
        cancelOutputButton = AddButton(outputs, "取消输出", () => { CancelCurrentOutput(); return Task.CompletedTask; }); cancelOutputButton.IsEnabled = false;
        cancelOutputButton.Visibility = Visibility.Collapsed;
        cancelImportButton = AddButton(outputs, "取消导入", () => { CancelCurrentImport(); return Task.CompletedTask; });
        cancelImportButton.IsEnabled = false; cancelImportButton.Visibility = Visibility.Collapsed;
        AddButton(preferences, "本地扩展…", () => { OpenDataExtensions(); return Task.CompletedTask; });
        AddButton(preferences, "本地自动化…", OpenAutomationAsync);
        AddButton(preferences, "性能概览…", () => { captureMetrics.Open(this); return Task.CompletedTask; });
        AddButton(preferences, "导出诊断…", ExportDiagnosticsAsync);
        AddButton(preferences, "退出", () => { Exit(); return Task.CompletedTask; });
        var commandRow = new WrapPanel { Margin = new Thickness(12, 8, 12, 2) };
        commandRow.Children.Add(actions); commandRow.Children.Add(Rule()); commandRow.Children.Add(outputs);
        var extraTools = new StackPanel();
        extraTools.Children.Add(Section(UiText.T("屏幕选择"), secondary));
        var captureModes = new WrapPanel();
        captureModes.Children.Add(new Label { Content = UiText.T("截图延时（秒）"), Target = captureDelay }); captureModes.Children.Add(captureDelay);
        AddButton(captureModes, "长截图…", StartScrollCaptureAsync);
        extraTools.Children.Add(Section(UiText.T("延时与长截图"), captureModes));
        var imports = new WrapPanel();
        AddButton(imports, "剪贴板贴图", PinClipboardContentAsync);
        filePinButton = AddButton(imports, "文件贴图…", () => OpenImageAsync(asPin: true));
        AddButton(imports, "批量贴图…", OpenImagesAsPinsAsync);
        AddButton(imports, "显示 / 隐藏贴图", () => { pins.ToggleVisibility(); return Task.CompletedTask; });
        AddButton(imports, "恢复穿透贴图", () => { RecoverPins(); return Task.CompletedTask; });
        var toolActions = new WrapPanel();
        AddToolCard(toolActions, UiText.T("文字识别 / 二维码…"), UiText.T("文字与二维码"), UiText.T("提取文字、识别或生成二维码"), "scan", OpenAdvancedToolsAsync);
        AddToolCard(toolActions, UiText.T("屏幕取色"), UiText.T("屏幕取色"), UiText.T("选取屏幕像素，查看颜色值"), "pipette", async () => await CaptureAsync(true, pickColor: true));
        AddToolCard(toolActions, UiText.T("图片对比…"), UiText.T("图片对比"), UiText.T("对照两张图片，定位不同之处"), "compare", OpenComparisonAsync);
        AddToolCard(toolActions, UiText.T("问题附件…"), UiText.T("问题附件"), UiText.T("整理截图和环境信息，导出附件"), "attachment", OpenAttachmentAsync);
        AddToolCard(toolActions, UiText.T("截图工作流…"), UiText.T("截图工作流"), UiText.T("复制错误码、取证、对比或打码"), "workflow", OpenWorkflowAsync);
        var persistenceActions = new WrapPanel();
        historyPauseButton = AddButton(persistenceActions, "", async () => await ApplyQuickSettingAsync(settings with { HistoryEnabled = !settings.HistoryEnabled }));
        sensitiveButton = AddButton(persistenceActions, "", async () => await ApplyQuickSettingAsync(settings with { SensitiveMode = !settings.SensitiveMode }));
        UpdatePolicyLabels();
        var toolScroll = new ScrollViewer { Content = extraTools, MaxHeight = 190, Margin = new Thickness(12, 4, 12, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        moreTools.Content = toolScroll;
        moreTools.Margin = new Thickness(12, 0, 12, 4);
        // Primary commands stay put while the single tools drawer scrolls independently.
        var header = new StackPanel();
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 14, 8, 24) };
        brandRow.Children.Add(BrandIdentity.CreateMark(34));
        var brandText = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        brandText.Children.Add(new TextBlock { Text = "SnapFusion", FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"), FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap });
        var brandCaption = new TextBlock { Text = UiText.T("捕捉 · 标注 · 分享"), FontSize = 10, Margin = new Thickness(0, 3, 0, 0) };
        brandCaption.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        brandText.Children.Add(brandCaption);
        brandRow.Children.Add(brandText);
        status.Margin = new Thickness(0);
        status.FontSize = 12;
        var feedbackScroll = new ScrollViewer { Content = status, Height = 22, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        feedbackScroll.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = status });
        var statusDot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        statusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "MutedForegroundBrush");
        themeButton = RailButton(UiTheme.IsDark ? "sun" : "moon", UiTheme.IsDark ? "切换到浅色主题" : "切换到深色主题", () => { ToggleTheme(); return Task.CompletedTask; });
        var homeTitle = new TextBlock { Text = UiText.T("工作台"), FontSize = 16, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 16, 5) };
        commandRow.Children.Insert(0, homeTitle);
        foreach (Button button in new[] { copyButton, saveButton, pinButton }) button.Style = UiTheme.Style("GhostButton");
        var commandScroll = new ScrollViewer { Content = commandRow, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        header.Children.Add(commandScroll);
        header.Children.Add(moreTools);
        var warningRow = new DockPanel();
        var fixHotkeys = new Button { Content = UiText.T("更换快捷键"), MinHeight = 28, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(12, 0, 0, 0) };
        fixHotkeys.Click += (_, _) =>
        {
            if (CaptureShortcutUnavailable) _ = GuardAsync(() => RunTrayCaptureAsync(chooseMode: true));
            else OpenSettings(1);
        };
        DockPanel.SetDock(fixHotkeys, Dock.Right); warningRow.Children.Add(fixHotkeys); warningRow.Children.Add(hotkeyWarning);
        hotkeyBanner.Child = warningRow;
        UiTheme.SetThemeBrush(hotkeyBanner, Border.BackgroundProperty, "SurfaceAltBrush", Colors.WhiteSmoke);
        UiTheme.SetThemeBrush(hotkeyWarning, TextBlock.ForegroundProperty, "WarningBrush", Colors.DarkOrange);
        System.Windows.Automation.AutomationProperties.SetName(hotkeyBanner, UiText.T("快捷键冲突提示"));
        System.Windows.Automation.AutomationProperties.SetLiveSetting(hotkeyWarning, System.Windows.Automation.AutomationLiveSetting.Polite);
        header.Children.Add(hotkeyBanner);
        // The consent control stays a direct child of the header so it is always visible and reachable.
        header.Children.Add(retainEditable);
        retainEditable.FontSize = 12;
        retainEditable.Margin = new Thickness(18, 3, 12, 10);
        UiTheme.SetThemeBrush(retainEditable, Control.ForegroundProperty, "MutedForegroundBrush", Colors.Gray);
        moreTools.FontSize = 12;
        // The exit recovery actions appear here only when a pending save failed.
        UiTheme.SetThemeBrush(header, Panel.BackgroundProperty, "SurfaceBrush", Colors.White);
        // Operation feedback gets the full window width. Cancellation never disappears in a drawer.
        outputs.Children.Remove(cancelOutputButton);
        outputs.Children.Remove(cancelImportButton);
        var feedback = new DockPanel { Margin = new Thickness(12, 4, 12, 6), LastChildFill = true };
        var writeIssue = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        var reviewIssue = new Button { Content = UiText.T("历史未更新 · 查看"), ToolTip = "历史可能仍保留修改前的图片和文字，点击检查历史记录。" };
        reviewIssue.SetResourceReference(Control.ForegroundProperty, "WarningBrush");
        var retryIssue = new Button { Content = UiText.T("重试写入"), ToolTip = "仅重试最近失败的合成图片，不保留可编辑原图。" };
        var dismissIssue = new Button { Content = UiText.T("忽略"), ToolTip = "放弃本次重试，不删除已有历史。" };
        reviewIssue.Click += (_, _) => OpenHistory();
        retryIssue.Click += (_, _) => { if (history.RetryWrite()) status.Text = "已重新提交合成图，正在更新历史。"; };
        dismissIssue.Click += (_, _) => history.DismissWriteIssue();
        writeIssue.Children.Add(reviewIssue); writeIssue.Children.Add(retryIssue); writeIssue.Children.Add(dismissIssue);
        history.WriteIssueChanged += () => Dispatcher.BeginInvoke(() =>
        {
            var issue = history.WriteIssue;
            writeIssue.Visibility = !exiting && issue.Id.HasValue ? Visibility.Visible : Visibility.Collapsed;
            retryIssue.Visibility = issue.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        });
        DockPanel.SetDock(writeIssue, Dock.Right); feedback.Children.Add(writeIssue);
        DockPanel.SetDock(cancelOutputButton, Dock.Right); feedback.Children.Add(cancelOutputButton);
        DockPanel.SetDock(cancelImportButton, Dock.Right); feedback.Children.Add(cancelImportButton);
        longOcr.Click += async (_, _) => await GuardAsync(OpenAdvancedToolsAsync);
        DockPanel.SetDock(holdDraft, Dock.Right); feedback.Children.Add(holdDraft);
        DockPanel.SetDock(longOcr, Dock.Right); feedback.Children.Add(longOcr);
        DockPanel.SetDock(statusDot, Dock.Left); feedback.Children.Add(statusDot);
        feedback.Children.Add(feedbackScroll);
        emptyState.Margin = new Thickness(20);
        var welcomeMark = BrandIdentity.CreateMark(60);
        emptyState.Children.Add(welcomeMark);
        var welcomeTitle = new TextBlock { Text = UiText.T("截取屏幕或打开图片"), FontSize = 22, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 4) };
        emptyState.Children.Add(welcomeTitle);
        var welcomeActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 6) };
        var startCapture = AddButton(welcomeActions, "开始截图", () => CaptureAsync(selectRegion: true), "PrimaryButton");
        startCapture.Padding = new Thickness(22, 9, 22, 9);
        var startImage = AddButton(welcomeActions, "打开本地图片", () => OpenImageAsync());
        startImage.Padding = new Thickness(20, 9, 20, 9);
        UiTheme.SetButtonIcon(startImage, "open");
        emptyState.Children.Add(welcomeActions);
        var paste = AddButton(welcomeActions, "粘贴图片", () => PasteImageAsync());
        paste.ToolTip = UiText.T("从剪贴板粘贴图片到工作台  Ctrl+V");
        UiTheme.SetButtonIcon(paste, "clipboard");
        UiTheme.SetThemeBrush(captureHint, TextBlock.ForegroundProperty, "MutedForegroundBrush", Colors.Gray);
        emptyState.Children.Add(captureHint);
        var canvas = new Grid(); canvas.Children.Add(preview); canvas.Children.Add(emptyState);
        var canvasFrame = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(10), Margin = new Thickness(12), Child = WithDrafts(canvas),
            BorderThickness = new Thickness(1) };
        UiTheme.SetThemeBrush(canvasFrame, Border.BackgroundProperty, "SurfaceBrush", Colors.White);
        UiTheme.SetThemeBrush(canvasFrame, Border.BorderBrushProperty, "BorderBrush", Colors.LightGray);
        var navigationHost = new Grid { Width = 184 };
        var navigation = new DockPanel { Margin = new Thickness(10, 0, 10, 10) };
        DockPanel.SetDock(brandRow, Dock.Top); navigation.Children.Add(brandRow);
        var navigationLabels = new List<TextBlock>();
        var navigationButtons = new List<Button>();
        Button NavigationButton(Panel host, string text, string icon, Func<Task> action)
        {
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            var button = AddButton(host, text, action, "GhostButton");
            button.Content = label; button.ToolTip = text; button.MinHeight = 40;
            button.Margin = new Thickness(0, 0, 0, 4); button.Padding = new Thickness(10, 7, 10, 7);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            UiTheme.SetButtonIcon(button, icon); navigationLabels.Add(label); navigationButtons.Add(button);
            return button;
        }
        var navigationFooter = new StackPanel();
        pageButtons[WorkbenchPage.Updates] = NavigationButton(navigationFooter, UiText.T("软件更新"), "download", () => { NavigateTo(WorkbenchPage.Updates); return Task.CompletedTask; });
        pageButtons[WorkbenchPage.Settings] = NavigationButton(navigationFooter, UiText.T("偏好设置"), "settings", () => { NavigateTo(WorkbenchPage.Settings); return Task.CompletedTask; });
        navigationFooter.Children.Add(themeButton);
        themeButton.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(navigationFooter, Dock.Bottom); navigation.Children.Add(navigationFooter);
        var navigationItems = new StackPanel();
        foreach (var entry in new[] { (WorkbenchPage.Home, "capture"), (WorkbenchPage.Recording, "video"), (WorkbenchPage.History, "history"), (WorkbenchPage.Pins, "layers"), (WorkbenchPage.Tools, "grid") })
            pageButtons[entry.Item1] = NavigationButton(navigationItems, PageTitle(entry.Item1), entry.Item2, () => { NavigateTo(entry.Item1); return Task.CompletedTask; });
        navigation.Children.Add(navigationItems);
        var navigationFrame = new Border { Child = navigation, BorderThickness = new Thickness(0, 0, 1, 0) };
        navigationFrame.SetResourceReference(Border.BackgroundProperty, "SidebarBrush");
        navigationFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        navigationHost.Children.Add(navigationFrame);
        DockPanel.SetDock(navigationHost, Dock.Left); layout.Children.Add(navigationHost);
        AddButton(exitFailureActions, "重试保存并退出", ExitAsync);
        AddButton(exitFailureActions, "放弃本次保存并退出…", () => DiscardFailedExitAsync());
        AddButton(exitFailureActions, "继续使用", () => { exitSaveFailed = false; exitFailureActions.Visibility = Visibility.Collapsed; return Task.CompletedTask; });
        // Keep the canvas dominant: the top bar stays one row and the drawer stays folded.
        bool? compactCommands = null;
        void UpdateCommandHeight()
        {
            bool tight = layout.ActualHeight < 430;
            bool compactNavigation = (CurrentPage == WorkbenchPage.Home && editor is not null) || ActualWidth < 1000;
            navigationHost.Width = compactNavigation ? 64 : 184;
            bool narrow = layout.ActualWidth - navigationHost.Width < 730;
            if (narrow != compactCommands)
            {
                compactCommands = narrow;
                homeTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
                foreach (Button button in actions.Children.OfType<Button>().Concat(new[] { copyButton, saveButton, pinButton }))
                {
                    double pad = narrow ? 5 : button == captureButton ? 12 : 8;
                    button.Padding = new Thickness(pad, 5, pad, 5);
                    button.Margin = new Thickness(0, 0, narrow ? 2 : 6, 4);
                }
                CompactCaption(regionLibraryButton, narrow ? UiText.T("选区") : UiText.T("常用选区"));
                CompactCaption(openImageButton, narrow ? UiText.T("打开") : UiText.T("打开图片"));
            }
            welcomeMark.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
            welcomeTitle.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
            emptyState.Margin = new Thickness(tight ? 4 : 20);
            brandText.Visibility = compactNavigation ? Visibility.Collapsed : Visibility.Visible;
            brandRow.Margin = tight ? new Thickness(0, 4, 0, 4) : compactNavigation ? new Thickness(0, 14, 0, 24) : new Thickness(8, 14, 8, 24);
            foreach (var label in navigationLabels) label.Visibility = compactNavigation ? Visibility.Collapsed : Visibility.Visible;
            foreach (var button in navigationButtons)
            {
                button.HorizontalContentAlignment = compactNavigation ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                button.MinHeight = tight ? 32 : 40;
                button.Margin = new Thickness(0, 0, 0, tight ? 0 : 4);
                button.Padding = compactNavigation ? new Thickness(2, tight ? 4 : 7, 2, tight ? 4 : 7) : new Thickness(10, 7, 10, 7);
            }
            double inset = tight ? 2 : layout.ActualHeight < 650 ? 3 : 6;
            commandRow.Margin = tight ? new Thickness(6, 0, 6, 0) : new Thickness(12, 8, 12, 2);
            retainEditable.Margin = new Thickness(18, 3, 12, tight ? 2 : 10);
            feedback.Margin = tight ? new Thickness(8, 1, 8, 1) : new Thickness(12, 4, 12, 6);
            moreTools.Padding = tight ? new Thickness(4, 3, 4, 3) : new Thickness(4, 7, 4, 7);
            canvasFrame.Margin = new Thickness(inset);
            canvasFrame.Padding = new Thickness(inset);
            // Measure the current theme's chrome, including wrapping editor commands.
            // Subtract only the open drawer so changing its budget does not feed back
            // into the space reserved for the canvas.
            double drawerHeight = moreTools.IsExpanded
                ? toolScroll.ActualHeight : 0;
            double fixedHeight = Math.Max(0, header.ActualHeight - drawerHeight)
                + exitFailureActions.ActualHeight
                + feedback.ActualHeight + feedback.Margin.Top + feedback.Margin.Bottom + inset * 4
                + canvasFrame.BorderThickness.Top + canvasFrame.BorderThickness.Bottom;
            double editorChrome = editor is { ActualHeight: > 0 }
                ? Math.Max(0, editor.ActualHeight - editor.CanvasViewportHeight) : 64;
            double requiredEditor = (tight ? 64 : 120) + editorChrome;
            double available = layout.ActualHeight - fixedHeight - requiredEditor;
            // Do not enlarge the drawer beyond the space remaining for the canvas.
            // Compact consent spacing above leaves room for a complete command row.
            toolScroll.MaxHeight = Math.Max(0, Math.Min(190, available));
        }
        refreshShell = UpdateCommandHeight;
        layout.SizeChanged += (_, _) => UpdateCommandHeight();
        retainEditable.SizeChanged += (_, _) => UpdateCommandHeight();
        feedbackScroll.SizeChanged += (_, _) => UpdateCommandHeight();
        commandScroll.SizeChanged += (_, _) => UpdateCommandHeight();
        feedback.SizeChanged += (_, _) => UpdateCommandHeight();
        exitFailureActions.SizeChanged += (_, _) => UpdateCommandHeight();
        moreTools.SizeChanged += (_, _) => UpdateCommandHeight();
        preview.SizeChanged += (_, _) => UpdateCommandHeight();

        DockPanel.SetDock(exitFailureActions, Dock.Bottom); layout.Children.Add(exitFailureActions);
        DockPanel.SetDock(feedback, Dock.Bottom); layout.Children.Add(feedback);
        var homePage = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); homePage.Children.Add(header); homePage.Children.Add(canvasFrame);
        RegisterPage(WorkbenchPage.Home, homePage);
        historyPageActions = persistenceActions; RegisterPage(WorkbenchPage.History, historyHost);
        pinPageActions = imports; RegisterPage(WorkbenchPage.Pins, pinsHost);
        settingsPageActions = preferences; RegisterPage(WorkbenchPage.Settings, settingsHost);
        RegisterPage(WorkbenchPage.Tools, BuildToolbox(toolActions));
        RegisterPage(WorkbenchPage.Recording, BuildRecordingPage());
        RegisterPage(WorkbenchPage.Updates, new UpdateView(this.dataDirectory));
        layout.Children.Add(pageHost);
        SelectPage(WorkbenchPage.Home);
        Content = layout;

        StackPanel Section(string title, UIElement content)
        {
            var body = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var label = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 6) };
            UiTheme.SetThemeBrush(label, TextBlock.ForegroundProperty, "MutedForegroundBrush", Color.FromRgb(0x5A, 0x64, 0x72));
            body.Children.Add(label);
            body.Children.Add(content);
            return body;
        }

        Border Rule()
        {
            var rule = new Border { Width = 1, Height = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            UiTheme.SetThemeBrush(rule, Border.BackgroundProperty, "BorderBrush", Color.FromRgb(0xE4, 0xE8, 0xEC));
            return rule;
        }

        Button RailButton(string icon, string tip, Func<Task> action)
        {
            var glyph = new System.Windows.Shapes.Path { Data = UiTheme.GeometryFor(icon), Stretch = Stretch.Uniform, Width = 18, Height = 18 };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "MutedForegroundBrush");
            var button = new Button { Style = UiTheme.Style("RailButton"), ToolTip = tip, Content = glyph };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Click += async (_, _) => await action();
            return button;
        }
        hotkeys.Pressed += async (_, _) => await GuardAsync(() => CaptureAsync(selectRegion: true));
        status.Text = RegisterConfiguredHotkey() ? ReadyMessage() : "截图热键已被占用。点击“设置”更换；截图按钮仍可使用。";
        if (loaded.WarningCode is not null) status.Text += loaded.IsReadOnly ? " 检测到较新配置，当前仅供读取，保存设置已禁用。" : " 配置已恢复或迁移；无法恢复时使用默认值，原异常文件保留。";
        try
        {
            tray = new TrayService(() => _ = GuardAsync(() => RunTrayCaptureAsync()), ShowWorkbench, Exit);
            tray.AddMenuAction(UiText.T("托盘截图方式与快捷键…"), () => _ = GuardAsync(() => RunTrayCaptureAsync(chooseMode: true)));
            tray.AddMenuAction(UiText.T("剪贴板贴图"), () => _ = GuardAsync(PinClipboardContentAsync));
            tray.AddMenuAction(UiText.T("快截复制"), () => _ = GuardAsync(CaptureToClipboardAsync));
            tray.AddMenuAction(UiText.T("框选提字"), () => _ = GuardAsync(CaptureTextAsync));
            tray.AddMenuAction(UiText.T("重截上次区域"), () => _ = GuardAsync(RepeatLastRegionAsync));
        tray.AddMenuAction(UiText.T("最近与常用选区…"), () => _ = GuardAsync(OpenRegionLibraryAsync));
            tray.AddMenuAction(UiText.T("显示 / 隐藏所有贴图"), () => RunPinAction(pins.ToggleVisibility));
            tray.AddMenuAction(UiText.T("切换所有贴图置顶"), () => RunPinAction(pins.ToggleTopmost));
            tray.AddMenuAction(UiText.T("退出所有穿透模式"), () => RunPinAction(RecoverPins));
            tray.AddMenuAction(UiText.T("关闭所有贴图"), () => RunPinAction(pins.CloseAll));
            tray.AddMenuAction(UiText.T("本地历史"), OpenHistory);
            tray.AddMenuAction(UiText.T("切换敏感模式"), () => _ = GuardAsync(() => ApplyQuickSettingAsync(settings with { SensitiveMode = !settings.SensitiveMode })));
            if (!tray.IsRegistered) status.Text += " 托盘暂不可用，关闭窗口将退出程序。";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { status.Text += " 托盘暂不可用，请保留此窗口。"; }
        clipboardPinHotkeys.Pressed += (_, _) => _ = GuardAsync(PinClipboardContentAsync);
        clipboardPinHotkeys.TrySet(Binding(settings.ClipboardPinHotkeyEnabled, settings.ClipboardPinModifiers, settings.ClipboardPinKey));
        quickTextHotkeys.Pressed += (_, _) => _ = GuardAsync(CaptureTextAsync);
        quickTextHotkeys.TrySet(Binding(settings.QuickTextHotkeyEnabled, settings.QuickTextModifiers, settings.QuickTextKey));
        quickCopyHotkeys.Pressed += (_, _) => _ = GuardAsync(CaptureToClipboardAsync);
        quickCopyHotkeys.TrySet(Binding(settings.QuickCopyHotkeyEnabled, settings.QuickCopyModifiers, settings.QuickCopyKey));
        pinHotkeys.Pressed += (_, _) => RunPinAction(pins.ToggleVisibility);
        pinTopmostHotkeys.Pressed += (_, _) => RunPinAction(pins.ToggleTopmost);
        recoverHotkeys.Pressed += (_, _) => RunPinAction(RecoverPins);
        if (!pinHotkeys.TrySet(Binding(settings.PinVisibilityHotkeyEnabled, settings.PinVisibilityModifiers, settings.PinVisibilityKey))) status.Text += " 贴图显隐热键已占用，请使用按钮或设置其他组合。";
        if (!pinTopmostHotkeys.TrySet(Binding(settings.PinTopmostHotkeyEnabled, settings.PinTopmostModifiers, settings.PinTopmostKey))) status.Text += " 贴图置顶热键已占用，请使用菜单或设置其他组合。";
        if (!recoverHotkeys.TrySet(Binding(settings.PinRecoverHotkeyEnabled, settings.PinRecoverModifiers, settings.PinRecoverKey))) status.Text += " 穿透恢复热键已占用，请使用按钮或托盘。";
        UpdateHotkeyWarning();
        Bind(Key.C, ModifierKeys.Control, CopyAsync, () => CurrentPage == WorkbenchPage.Home && image is not null && !IsOutputPending);
        Bind(Key.S, ModifierKeys.Control, SaveAsync, () => CurrentPage == WorkbenchPage.Home && image is not null && !IsOutputPending);
        Bind(Key.V, ModifierKeys.Control, () => PasteImageAsync(), () => CurrentPage == WorkbenchPage.Home &&
            !IsImportPending && !IsOutputPending && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or PasswordBox));
        Bind(Key.Escape, ModifierKeys.None, () =>
        {
            if (CurrentPage == WorkbenchPage.Settings) settingsPage?.Cancel();
            else if (CurrentPage != WorkbenchPage.Home) SelectPage(WorkbenchPage.Home);
            else if (tray?.IsRegistered == true) Hide();
            return Task.CompletedTask;
        });
        Closing += OnClosing;
        UiTheme.Changed += OnThemeChanged;
        if (persistenceEnabled) Loaded += async (_, _) =>
        {
            try { await EnsurePersistenceAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                diagnostics.Write(DiagnosticEventCode.PinRecoveryFailed, error);
                status.Text = "本地存储初始化失败，截图和贴图仍可使用。请检查存储空间、权限或文件占用；保存设置或重试退出时将重新尝试初始化。";
            }
        };
        checkpointTimer.Tick += async (_, _) =>
        {
            if (capturing || exiting || applyingSettings || persistenceStartup?.IsCompletedSuccessfully != true) return;
            try { await pinSessions.CheckpointAsync(pins, unrestored: unrestoredPins); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            { diagnostics.Write(DiagnosticEventCode.PinSnapshotFailed, error); status.Text = "贴图快照未能保存，当前贴图仍可使用。"; }
        };
        Closed += (_, _) =>
        {
            exiting = true;
            ReleaseIdleCaptureOverlay();
            ReleaseIdleEditor();
            inactiveDrafts.Clear(); documentTabs.Children.Clear();
            screenshotAi?.Revoke();
            UiTheme.Changed -= OnThemeChanged;
            checkpointTimer.Stop(); pinManagementPage?.Close(); historyPage?.Close(); advancedWindow?.Close(); scrollWindow?.Close(); comparisonWindow?.Close(); attachmentWindow?.Close(); extensionsWindow?.Close();
            pendingClipboard?.Dispose(); pendingClipboard = null;
            desktopChannel?.Dispose(); desktopChannel=null;
            lifetime.Cancel(); overlay?.Close(); captureCopyNotice?.Close(); activeQuickEdit?.CancelSession(); exitInteractions?.Complete(); exitInteractions = null;
            pins.Dispose(); tray?.Dispose(); hotkeys.Dispose();
            pinHotkeys.Dispose(); pinTopmostHotkeys.Dispose(); recoverHotkeys.Dispose(); quickCopyHotkeys.Dispose(); quickTextHotkeys.Dispose(); clipboardPinHotkeys.Dispose(); lifetime.Dispose();
            if (exitOnClose) Application.Current.Shutdown();
        };
        ScheduleCapturePreparation();
    }

    private Button AddButton(Panel panel, string text, Func<Task> action, string? style = null)
    {
        var button = new Button { Content = UiText.T(text) };
        if (style is not null) button.Style = UiTheme.Style(style);
        if (UiTheme.SuggestIcon(text) is { } icon) UiTheme.SetButtonIcon(button, icon);
        button.Click += async (_, _) => { PendingCommand = GuardAsync(action); await PendingCommand; };
        panel.Children.Add(button); return button;
    }

    private void ToggleTheme()
    {
        var next = UiTheme.IsDark ? AppTheme.Light : AppTheme.Dark;
        UiTheme.Apply(next);
        settings = settings with { Theme = UiTheme.ToSetting(next) };
        UpdateThemeLabel();
        try
        {
            if (!settingsStore.IsReadOnly) settingsStore.Save(settings);
            status.Text = next == AppTheme.Dark ? UiText.T("已切换为深色主题。") : UiText.T("已切换为浅色主题。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            status.Text = "主题已切换，但未能写入配置；下次启动可能使用原主题。";
        }
    }

    private void UpdateThemeLabel()
    {
        if (themeButton is null) return;
        string tip = UiTheme.IsDark ? "切换到浅色主题" : "切换到深色主题";
        if (themeButton.Content is System.Windows.Shapes.Path glyph) glyph.Data = UiTheme.GeometryFor(UiTheme.IsDark ? "sun" : "moon");
        themeButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(themeButton, tip);
    }

    private void OnThemeChanged(object? sender, EventArgs args) => UpdateThemeLabel();

    internal async Task<InlineEditOutcome> CopyFrozenRegionAsync(CaptureFrame frame, PixelRect bounds,
        string? sourceApp, CaptureDisplayLayout? layout, CancellationToken token,
        Func<BitmapSource, CancellationToken, Task>? copy = null)
    {
        token.ThrowIfCancellationRequested();
        var session = new CaptureSession(frame, bounds);
        try
        {
            var bitmap = ImageTransfer.ToBitmap(session.Region);
            var output = CreateQuickEditServices(session, () => this, sourceApp, copy: copy, captureLayout: layout);
            await output.CopyAsync(bitmap, token);
            return new InlineEditOutcome(InlineEditOutcomeKind.Copied, bitmap, "已复制截图。", bounds.Origin);
        }
        finally { session.Close(); }
    }

    internal async Task<InlineEditOutcome?> CopyQuickSelectionAsync(CaptureOverlayWindow selector, CaptureFrame frame,
        string? sourceApp, CaptureDisplayLayout? layout, CancellationToken token,
        Func<BitmapSource, CancellationToken, Task>? copy = null)
    {
        selector.ConfigureQuickCopy();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        void CancelPendingCopy(object? sender, EventArgs args) => pending.Cancel();
        selector.Closed += CancelPendingCopy;
        try
        {
            var area = await selector.SelectRegionForQuickEditAsync();
            if (area is not { IsEmpty: false } bounds) return null;
            // Esc can also arrive while a successful clipboard writer is returning.
            // Its committed result must reach history and the success notification.
            return await CopyFrozenRegionAsync(frame, bounds, sourceApp, layout, pending.Token, copy);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested && !token.IsCancellationRequested)
        { return null; }
        finally { selector.Closed -= CancelPendingCopy; }
    }

    private Task CaptureTextAsync() => CaptureAsync(selectRegion: true, recognizeOnRelease: true);
    private Task CaptureToClipboardAsync() => CaptureAsync(selectRegion: true, copyOnRelease: true);

    private string HotkeySummary() => settings.CaptureHotkeyEnabled
        ? "全局截图快捷键：" + HotkeyLabel()
        : "全局截图快捷键：未启用";

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (persistenceEnabled) diagnostics.Write(DiagnosticEventCode.ExportFailed, ex); if (!exiting) status.Text = UiErrors.Describe(ex) + " 当前图片已保留。"; }
    }

    private void Bind(Key key, ModifierKeys modifiers, Func<Task> action, Func<bool>? enabled = null)
    {
        var command = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(command, async (_, _) => await GuardAsync(action), (_, e) => e.CanExecute = enabled?.Invoke() ?? true));
        InputBindings.Add(new KeyBinding(command, new KeyGesture(key, modifiers)));
    }

    internal async Task CaptureAsync(bool selectRegion, PixelRect? target = null, bool pickColor = false, Func<bool>? confirm = null, bool inlineOutput = false,
        bool repeatLastRegion = false, bool copyOnRelease = false, RegionCaptureRequest? regionRequest = null, bool recognizeOnRelease = false)
    {
        if (exiting || regionLibraryOpen || trayCaptureChoice is not null) return;
        if (capturing)
        {
            if (selectRegion && !pickColor && target is null && activeQuickEdit is { CanResumeEditing: true } quick)
                quick.ResumeEditing();
            return;
        }
        captureCopyNotice?.Close();
        capturing = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        captureCancellation = cancellation;
        var token = cancellation.Token;
        var previousFocus = CaptureReturnFocus.Remember();
        var previousSource = previousFocus.ProcessId == Environment.ProcessId ? HwndSource.FromHwnd(previousFocus.Handle) : null;
        Window? previousWindow = previousSource is not null && previousSource.Dispatcher == Dispatcher &&
            previousSource.RootVisual is Window { IsVisible: true } visible ? visible : null;
        bool wasVisible = IsVisible;
        bool pinEditVisible = pinEditor?.IsVisible == true;
        bool advancedWasVisible = advancedWindow?.IsVisible == true;
        bool comparisonWasVisible = comparisonWindow?.IsVisible == true;
        bool attachmentWasVisible = attachmentWindow?.IsVisible == true;
        bool extensionsWasVisible = extensionsWindow?.IsVisible == true;
        bool showResult = false;
        bool keepWorkbenchHidden = false;
        InlineEditOutcome? copied = null;
        void CompleteInlineCapture(InlineEditOutcome outcome)
        {
            status.Text = outcome.Message;
            keepWorkbenchHidden = outcome.Kind == InlineEditOutcomeKind.Pinned;
            showResult = outcome.Kind == InlineEditOutcomeKind.Advanced;
            if (outcome.Kind == InlineEditOutcomeKind.Copied) copied = outcome;
        }
        void RestoreFocusAfterCopy()
        {
            if (!exiting && activeQuickEdit is { } quick)
                previousFocus.TryRestore(new WindowInteropHelper(quick).Handle, previousWindow);
        }
        Task recordingSuspended = Task.CompletedTask;
        CaptureOverlayWindow? preparedCapture = null;
        var repeatRegion = regionRequest?.Region ?? lastCaptureRegion;
        bool deferSelectionOverlay = repeatLastRegion && repeatRegion is not null;
        void PrepareSelectionOverlay(PixelRect bounds)
        {
            token.ThrowIfCancellationRequested();
            var plan = CaptureOverlayPlan(bounds, pickColor);
            preparedCapture = !pickColor ? TakeIdleCaptureOverlay(plan) : null;
            preparedCapture ??= plan.Create(captureCursor);
            preparedCapture.SnapToEdges = settings.SnapToEdges;
            overlay = preparedCapture;
            preparedCapture.Closed += (sender, _) =>
            {
                // A display change can close the shell while the readback is still pending.
                if (sender is CaptureOverlayWindow { IsFrameBound: false }) cancellation.Cancel();
            };
            if (!preparedCapture.PreparedBeforeCapture) preparedCapture.PrepareNativeSurface();
        }
        CapturePreparationStartedQpc = Stopwatch.GetTimestamp();
        CaptureWindowsHiddenQpc = CaptureDesktopReadyQpc = CaptureBarriersCompletedQpc = 0;
        QuickEditorPreparationStartedQpc = QuickEditorPreparationCompletedQpc = 0;
        LastCaptureFailure = null;
        try
        {
            // Use the empty shell prepared at idle, or finish building it before hiding.
            // The desktop-ready timeout must cover the actual hide and compositor barrier,
            // without synchronously creating another HWND in the render queue between them.
            if (selectRegion && !deferSelectionOverlay)
                PrepareSelectionOverlay(target ?? geometry.GetVirtualBounds());
            using var transitions = CaptureWindowTransitions.Disable(this, advancedWindow, pinEditor,
                comparisonWindow, attachmentWindow, extensionsWindow);
            transitions.ObserveAlreadyNonAnimating(recordingWindow, scrollWindow);
            // Start the same bounded pause before synchronous UI hiding, so that work
            // overlaps its deadline. Both barriers still finish before any readback.
            recordingSuspended = recordingWindow?.SuspendForCoreCaptureAsync(TimeSpan.FromMilliseconds(80)) ?? Task.CompletedTask;
            Hide();
            advancedWindow?.Hide(); 
            comparisonWindow?.SuspendForCoreCapture();
            attachmentWindow?.Hide();
            extensionsWindow?.Hide(); pinEditor?.Hide();
            scrollWindow?.SuspendForCoreCapture();
            CaptureWindowsHiddenQpc = Stopwatch.GetTimestamp();
            async Task ObserveDesktopReadyAsync()
            {
                await transitions.WaitForHiddenDesktopAsync(token);
                CaptureDesktopReadyQpc = Stopwatch.GetTimestamp();
            }
            Task desktopSettled = ObserveDesktopReadyAsync();
            await Task.WhenAll(recordingSuspended, desktopSettled);
            CaptureBarriersCompletedQpc = Stopwatch.GetTimestamp();
            token.ThrowIfCancellationRequested();
            if (captureDelay.SelectedItem is int seconds && seconds > 0)
            {
                var countdown = new CaptureCountdownWindow(seconds);
                try
                {
                    Task<bool> pendingCountdown = countdown.WaitAsync(token);
                    using var countdownTransitions = CaptureWindowTransitions.Disable(countdown);
                    bool elapsed = await pendingCountdown;
                    token.ThrowIfCancellationRequested();
                    if (!elapsed) { status.Text = "已取消延时截图。"; return; }
                    await countdownTransitions.WaitForHiddenDesktopAsync(token);
                }
                finally { if (countdown.IsVisible) countdown.Close(); }
            }
            string? capturedApp = !pickColor && settings.SourceAppEnabled && settings.HistoryEnabled && !settings.SensitiveMode
                ? SourceApplication.TryGetForegroundName() : null;
            // Snapshot monitor identity/physical bounds at readback. In the ordinary region path this
            // replaces GetVirtualBounds' own display enumeration; no extra desktop read or layout query.
            var layout = !pickColor && (selectRegion || inlineOutput) ? CaptureDisplayLayout.From(geometry.GetDisplays()) : null;
            if (captureProvider is GdiCaptureProvider) preparedCapture?.ObserveSystemPanel();
            if (preparedCapture is not null && !pickColor && captureDelay.SelectedItem is null or 0)
            {
                preparedCapture.Metrics = captureMetrics;
                preparedCapture.CaptureStart = CapturePreparationStartedQpc;
            }
            var frame = await captureProvider.CaptureAsync(new CaptureRequest(target ?? layout?.Bounds ?? geometry.GetVirtualBounds()), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (deferSelectionOverlay)
            {
                var now = CaptureDisplayLayout.From(geometry.GetDisplays());
                if (!layout!.Matches(now))
                {
                    // A monitor moved during readback. Bind pixels from the new topology, not the old frame.
                    layout = now;
                    frame = await captureProvider.CaptureAsync(new CaptureRequest(now.Bounds), token).WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!now.Matches(CaptureDisplayLayout.From(geometry.GetDisplays())))
                        throw new InvalidOperationException("显示器布局仍在变化，请在布局稳定后重新截图。");
                }
            }
            PixelRect? previousRegion = layout is null ? null : repeatRegion?.Resolve(layout, frame.Bounds);
            if (regionRequest?.Receive is { } receive)
            {
                if (previousRegion is { } bounds) receive(ImageTransfer.ToBitmap(frame.Crop(bounds)));
                else status.Text = "显示器布局或可用范围已改变，请重新框选并保存区域。";
                return;
            }
            if (deferSelectionOverlay && previousRegion is { } reusable)
            {
                // Retain the entire fresh frame so the user can move or enlarge the result.
                CompleteInlineCapture(await RunInlineEdit(frame, reusable, token, capturedApp, confirm,
                    restoreFocusAfterCopy: RestoreFocusAfterCopy, captureLayout: layout));
                return;
            }
            if (selectRegion && preparedCapture is null) PrepareSelectionOverlay(frame.Bounds);
            preparedCapture?.BindFrozenFrame(frame);
            if (recognizeOnRelease) preparedCapture?.ConfigureQuickText();
            if (copyOnRelease && preparedCapture is { } quickSelector)
            {
                var result = await CopyQuickSelectionAsync(quickSelector, frame, capturedApp, layout, token);
                if (result is null) { status.Text = UiText.T("已取消快截。"); return; }
                CompleteInlineCapture(result);
                if (quickSelector.IsVisible)
                    previousFocus.TryRestore(new WindowInteropHelper(quickSelector).Handle, previousWindow);
                return;
            }
            if (selectRegion && !pickColor)
            {
                // Inline editing: releasing the selection opens the quick editor on the same frozen pixels.
                CaptureOverlayWindow? selecting = preparedCapture ?? throw new InvalidOperationException("The capture overlay was not prepared.");
                Task<InlineEditOutcome>? editing = null;
                QuickEditWindow? prepared = null;
                var preparation = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.SystemIdle, Dispatcher)
                    { Interval = TimeSpan.FromMilliseconds(150) };
                // A SystemIdle operation can run between ContentRendered and the
                // next presentation/input turn. Give the first frame and an initial
                // drag a quiet interval before doing synchronous HWND preparation.
                void PrepareEditor(object? sender, EventArgs args)
                {
                    preparation.Stop();
                    if (token.IsCancellationRequested || exiting || selecting?.CanPrepareQuickEditor != true) return;
                    QuickEditorPreparationStartedQpc = Stopwatch.GetTimestamp();
                    try
                    {
                        var candidate = PrepareInlineEditor(frame);
                        if (token.IsCancellationRequested || exiting || editing is not null || selecting?.IsVisible != true)
                            candidate.CancelSession();
                        else prepared = candidate;
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    { prepared = null; } // Fall back to ordinary initialization on release.
                    finally { QuickEditorPreparationCompletedQpc = Stopwatch.GetTimestamp(); }
                }
                preparation.Tick += PrepareEditor;
                void SchedulePreparation(object? sender, EventArgs args)
                {
                    if (sender is CaptureOverlayWindow rendered) rendered.ContentRendered -= SchedulePreparation;
                    preparation.Start();
                }
                if (previousRegion is { } previousBounds) selecting.OfferLastRegion(previousBounds);
                else if (repeatLastRegion) selecting.LastRegionHint = repeatRegion is null
                    ? "本次运行还没有已输出的选区，请先框选。"
                    : "显示器布局或可用范围已改变，请重新框选。";
                selecting.ContentRendered += SchedulePreparation;
                try
                {
                    var region = await selecting.SelectRegionForQuickEditAsync(bounds =>
                    {
                        token.ThrowIfCancellationRequested();
                        var successor = prepared ?? TakeIdleEditor(frame); prepared = null;
                        editing = RunInlineEdit(frame, bounds, token, capturedApp, confirm, selecting, successor,
                            RestoreFocusAfterCopy, layout);
                    });
                    if (region is not { IsEmpty: false } || editing is null)
                    { status.Text = image is null ? UiText.T("已取消截图。") : UiText.T("已取消截图，上一张图片保留。"); return; }
                }
                finally
                {
                    selecting.ContentRendered -= SchedulePreparation;
                    preparation.Stop();
                    preparation.Tick -= PrepareEditor;
                    if (prepared is not null) { prepared.CancelSession(); await prepared.CleanupTask; }
                    selecting.ReleasePreparedSurface();
                    if (ReferenceEquals(overlay, selecting)) overlay = null;
                    if (ReferenceEquals(preparedCapture, selecting)) preparedCapture = null;
                    selecting = null;
                }
                if (recognizeOnRelease && !token.IsCancellationRequested && activeQuickEdit is { IsVisible: true } reader)
                    reader.RecognizeOnOpen();
                CompleteInlineCapture(await editing);
                ScheduleNextEditor(frame.Origin, frame.Warnings);
                // The approved document is installed synchronously by ConfirmAdvancedAsync before
                // the quick window closes; no queued callback can invalidate approval in between.
                return;
            }
            if (selectRegion)
            {
                overlay = preparedCapture ?? throw new InvalidOperationException("The capture overlay was not prepared.");
                var selected = await overlay.SelectAsync(); overlay = null;
                token.ThrowIfCancellationRequested();
                if (selected is null) { status.Text = image is null ? UiText.T("已取消截图。") : UiText.T("已取消截图，上一张图片保留。"); return; }
                frame = selected;
            }
            if (exiting) return;
            if (pickColor)
            {
                ShowWorkbench(); ShowPickedColor(ImageTransfer.ToBitmap(frame)); showResult = true; return;
            }
            if (inlineOutput)
            {
                CompleteInlineCapture(await RunInlineEdit(frame, frame.Bounds, token, capturedApp, confirm,
                    restoreFocusAfterCopy: RestoreFocusAfterCopy, captureLayout: layout));
                return;
            }
            var captured = ImageTransfer.ToBitmap(frame);
            showResult = true;
            if (!(confirm is null ? ConfirmReplace() : ConfirmReplace(confirm)))
            { status.Text = UiText.T("已取消替换，当前图片和编辑内容保留。"); return; }
            token.ThrowIfCancellationRequested();
            SetImage(captured, frame.Origin, sourceApp: capturedApp, captureLayout: layout);
            status.Text = $"{frame.Width} × {frame.Height} 像素 · 可标注、复制、保存或贴图。 " + string.Join(" ", frame.Warnings.Select(x => x.Message));
            showResult = true;
        }
        catch (OperationCanceledException ex)
        { LastCaptureFailure = new { Type = ex.GetType().FullName, ex.Message, ex.StackTrace }; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LastCaptureFailure = new { Type = ex.GetType().FullName, ex.Message, ex.StackTrace };
            status.Text = UiErrors.Describe(ex) + " 原图片保留。"; showResult = true;
        }
        finally
        {
            preparedCapture?.ReleasePreparedSurface();
            if (ReferenceEquals(overlay, preparedCapture)) overlay = null;
            // Hiding can fail before the normal join. Do not restore controls or allow
            // another capture while this bounded pause is still completing.
            try { await recordingSuspended; }
            catch (Exception error) when (error is not OutOfMemoryException) { } // The primary failure was reported above.
            capturing = false; captureCancellation = null;
            RestoreCaptureWindows(() =>
            {
                void RestoreWindow(Window window, Action restore)
                {
                    if (copied is null) restore();
                    else CaptureReturnFocus.ShowWithoutActivation(window, restore);
                }

                if (scrollWindow is { } scroll) RestoreWindow(scroll, scroll.ResumeAfterCoreCapture);
                if (recordingWindow is { } recording) RestoreWindow(recording, recording.ResumeAfterCoreCapture);
                if (pinEditVisible && pinEditor is { } editPin) RestoreWindow(editPin, editPin.Show);
                if (advancedWasVisible && advancedWindow is { } advanced) RestoreWindow(advanced, advanced.Show);
                if (comparisonWasVisible && comparisonWindow is { } comparison) RestoreWindow(comparison, comparison.Show);
                if (attachmentWasVisible && attachmentWindow is { } attachment) RestoreWindow(attachment, attachment.Show);
                if (extensionsWasVisible && extensionsWindow is { } extensions) RestoreWindow(extensions, extensions.Show);
                if (!keepWorkbenchHidden && (wasVisible || showResult)) RestoreWindow(this, copied is null ? ShowWorkbench : Show);
                var receipt = pendingClipboard; pendingClipboard = null;
                if (copied is not null && !exiting) ShowCaptureCopyNotice(copied.Origin,receipt);
                else receipt?.Dispose();
            });
            if (selectRegion && !pickColor) ScheduleCapturePreparation();
        }
    }

    private readonly CaptureMetrics captureMetrics = new();
    private ClipboardReceipt? pendingClipboard;

    private async Task CopyWithFeedbackAsync(BitmapSource bitmap, CancellationToken token, bool deferred = false)
    {
        captureCopyNotice?.Close();
        pendingClipboard?.Dispose(); pendingClipboard = null;
        long start = Stopwatch.GetTimestamp();
        var receipt = await ClipboardReceipt.CopyAsync(bitmap, settings.SensitiveMode, token);
        captureMetrics.Record(CaptureStage.ClipboardWrite, start, Stopwatch.GetTimestamp());
        if (exiting || settings.SensitiveMode || token.IsCancellationRequested)
        {
            receipt?.Dispose();
            return;
        }
        if (deferred && capturing) pendingClipboard = receipt;
        else if (!capturing) ShowCaptureCopyNotice(null,receipt);
        else receipt?.Dispose();
    }

    private void ShowCaptureCopyNotice(PixelPoint? origin, ClipboardReceipt? receipt = null)
    {
        try
        {
            captureCopyNotice?.Close();
            var notice = new CaptureCopyNotice(geometry, origin, receipt);
            captureCopyNotice = notice;
            notice.Closed += (_, _) =>
            {
                if (ReferenceEquals(captureCopyNotice, notice)) captureCopyNotice = null;
            };
            notice.Show();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            receipt?.Dispose();
            // Clipboard commitment predates this optional visual confirmation.
            captureCopyNotice?.Close();
        }
    }

    private async Task StartScrollCaptureAsync()
    {
        if (exiting) return;
        if (scrollWindow is not null) { scrollWindow.Activate(); return; }
        if (capturing || exiting) return;
        capturing = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        captureCancellation = cancellation;
        var token = cancellation.Token;
        bool opened = false;
        bool pinEditVisible = pinEditor?.IsVisible == true;
        bool advancedWasVisible = advancedWindow?.IsVisible == true;
        bool comparisonWasVisible = comparisonWindow?.IsVisible == true;
        bool attachmentWasVisible = attachmentWindow?.IsVisible == true;
        bool extensionsWasVisible = extensionsWindow?.IsVisible == true;
        void RestoreWindows()
        {
            if (exiting) return;
            
            
            if (pinEditVisible) pinEditor?.Show();
            if (advancedWasVisible) advancedWindow?.Show();
            if (comparisonWasVisible) comparisonWindow?.Show();
            if (attachmentWasVisible) attachmentWindow?.Show();
            if (extensionsWasVisible) extensionsWindow?.Show();
            ShowWorkbench();
        }
        try
        {
            using var transitions = CaptureWindowTransitions.Disable(this, advancedWindow, pinEditor,
                comparisonWindow, attachmentWindow, extensionsWindow);
            Hide(); advancedWindow?.Hide(); 
            comparisonWindow?.SuspendForCoreCapture(); attachmentWindow?.Hide();
            extensionsWindow?.Hide(); pinEditor?.Hide();
            await Task.Delay(80, token);
            var desktop = await captureProvider.CaptureAsync(new CaptureRequest(geometry.GetVirtualBounds()), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            overlay = new CaptureOverlayWindow(desktop, settings.IncludeWindowBorders, settings.MagnifierScale,
                aspectWidth: settings.CaptureAspectWidth, aspectHeight: settings.CaptureAspectHeight) { SnapToEdges = settings.SnapToEdges };
            var selected = await overlay.SelectAsync(); overlay = null;
            token.ThrowIfCancellationRequested();
            if (selected is null) { status.Text = "已取消长截图选区。"; return; }
            await Task.Delay(80, token);
            ScrollTarget target = ScrollTarget.Create(selected.Bounds);
            var first = await new ScrollCaptureDriver().CaptureAsync(target, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            PixelPoint captureOrigin = first.Origin;
            string? capturedApp = settings.SourceAppEnabled && settings.HistoryEnabled && !settings.SensitiveMode
                ? SourceApplication.TryGetForegroundName() : null;
            scrollWindow = new ScrollCaptureWindow(target, first, bitmap =>
            {
                if (exiting) return;
                SetImage(bitmap, captureOrigin, sourceApp: capturedApp);
                hasLongImage = true;
                longOcr.Visibility = Visibility.Visible;
                status.Text = $"长截图已完成 · {bitmap.PixelWidth} × {bitmap.PixelHeight} 像素 · 可识别整图或框选局部。";
            }, () => !exiting && ConfirmReplace());
            scrollWindow.Closed += (_, _) => { scrollWindow = null; RestoreWindows(); };
            scrollWindow.Show(); opened = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { capturing = false; captureCancellation = null; if (!opened) RestoreCaptureWindows(RestoreWindows); }
    }

    private void OpenPinManagement()
    {
        if (exiting || settingsPage?.IsSaving == true) return;
        if (pinManagementPage is null)
        {
            pinManagementPage = new PinManagementView(pins, new PinLayoutStore(Path.Combine(dataDirectory, "pin-layouts.json")), pinPageActions);
            pinsHost.Children.Add(pinManagementPage);
        }
        pinManagementPage.Refresh(); SelectPage(WorkbenchPage.Pins); ShowWorkbench();
    }
    private async Task OpenWorkflowAsync()
    {
        if (image is null)
        {
            var chooser = new Microsoft.Win32.OpenFileDialog { Title="选择工作流输入图片",Filter="图片|*.png;*.jpg;*.jpeg;*.bmp" };
            if (chooser.ShowDialog(this)!=true) return;
            var source = await ImageTransfer.LoadFileAsync(chooser.FileName,cancellationToken:lifetime.Token);
            await Run(source,lifetime.Token);
            return;
        }
        await OutputCurrentAsync((bitmap,_,token)=>Run(bitmap,token),acknowledge:false,requireCurrent:true);

        async Task<bool> Run(BitmapSource bitmap,CancellationToken token)
        {
            var workflow=WorkflowWindow.Open(this,bitmap,token);
            if (workflow.CopyOriginal)
            {
                await CopyWithFeedbackAsync(bitmap,token);
                status.Text=UiText.T("合成图片已复制。");
            }
            else status.Text=workflow.Completed ?? "已返回，原图和标注保留。";
            return true;
        }
    }

    private async Task OpenAdvancedToolsAsync()
    {
        if (exiting) return;
        if (advancedWindow is not null) { advancedWindow.Activate(); return; }
        if (image is null) { Open(null); return; }
        await OutputCurrentAsync((bitmap, _, _) => { Open(bitmap); return Task.FromResult(true); }, acknowledge: false, requireCurrent: true);
        void Open(BitmapSource? bitmap)
        {
            if (exiting) return;
            advancedWindow = new AdvancedToolsWindow(bitmap,
                result => { if (exiting) return false; pins.Create(result); RecordOutput(result, Guid.NewGuid(), "other"); return true; },
                result => { if (exiting || !ConfirmReplace()) return false; SetImage(result, kind: "other"); ShowWorkbench(); return true; },
                RefreshToolImageAsync) { Owner = this };
            var opened = advancedWindow;
            opened.Closed += (_, _) =>
            {
                advancedWindowCleanup = Task.WhenAll(advancedWindowCleanup, opened.CleanupTask);
                if (ReferenceEquals(advancedWindow, opened)) advancedWindow = null;
            };
            advancedWindow.Show(); status.Text = "已打开所选版本的文字识别 / 二维码工具。";
        }
    }

    private async Task OpenComparisonAsync()
    {
        if (exiting) return;
        if (comparisonWindow is not null) { comparisonWindow.Show(); comparisonWindow.Activate(); return; }
        if (image is null) { Open(null); return; }
        await OutputCurrentAsync((bitmap, _, _) => { Open(bitmap); return Task.FromResult(true); }, acknowledge: false);
        void Open(BitmapSource? bitmap)
        {
            if (exiting) return;
            CreateComparisonWindow(bitmap).Show(); status.Text = "已打开所选版本的图片对比。";
        }
    }
    private Task OpenAttachmentAsync()
    {
        if (exiting) return Task.CompletedTask;
        if (attachmentWindow is not null) { attachmentWindow.Show(); attachmentWindow.Activate(); return Task.CompletedTask; }
        if (image is null) { status.Text = "请先截图或导入需要说明的图片。"; return Task.CompletedTask; }
        return OutputCurrentAsync((bitmap, _, _) =>
        {
            attachmentWindow = new BugAttachmentWindow(bitmap, RefreshToolImageAsync);
            attachmentWindow.Closed += (_, _) => attachmentWindow = null;
            attachmentWindow.Show(); status.Text = "已打开所选版本的问题附件。";
            return Task.FromResult(true);
        }, acknowledge: false, requireCurrent: true);
    }

    private async Task RefreshToolImageAsync(Action<BitmapSource> accept, CancellationToken token)
    {
        if (IsOutputPending) throw new InvalidOperationException("工作台正在合成图片，请稍后刷新。");
        bool accepted = false;
        await OutputCurrentAsync((bitmap, _, _) =>
        {
            accept(bitmap);
            accepted = true;
            return Task.FromResult(true);
        }, acknowledge: false, requireCurrent: true, cancellationToken: token);
        token.ThrowIfCancellationRequested();
        if (!accepted) throw new InvalidOperationException("未取得最新编辑图像，请刷新重试。");
    }

    private async Task StartRecordingAsync(bool window)
    {
        if (exiting) return;
        if (recordingWindow is not null) { recordingWindow.Activate(); return; }
        if (capturing || exiting) return;
        capturing = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        captureCancellation = cancellation;
        var token = cancellation.Token;

        bool pinEditVisible = pinEditor?.IsVisible == true;
        bool advancedVisible = advancedWindow?.IsVisible == true;
        bool comparisonVisible = comparisonWindow?.IsVisible == true, attachmentVisible = attachmentWindow?.IsVisible == true;
        bool extensionsVisible = extensionsWindow?.IsVisible == true;
        try
        {
            using var transitions = CaptureWindowTransitions.Disable(this, advancedWindow, pinEditor,
                comparisonWindow, attachmentWindow, extensionsWindow);
            Hide(); advancedWindow?.Hide(); scrollWindow?.SuspendForCoreCapture();
            comparisonWindow?.SuspendForCoreCapture(); attachmentWindow?.Hide();
            extensionsWindow?.Hide(); pinEditor?.Hide();
            await Task.Delay(80, token);
            var desktop = await captureProvider.CaptureAsync(new CaptureRequest(geometry.GetVirtualBounds()), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            overlay = new CaptureOverlayWindow(desktop, settings.IncludeWindowBorders, settings.MagnifierScale,
                aspectWidth: settings.CaptureAspectWidth, aspectHeight: settings.CaptureAspectHeight) { SnapToEdges = settings.SnapToEdges };
            var selection = await overlay.SelectAsync(); overlay = null;
            token.ThrowIfCancellationRequested();
            if (selection is null) { status.Text = "已取消录制选区。"; return; }
            await Task.Delay(80, token);
            OpenRecording(RecordingTargetFactory.Create(selection.Bounds, window));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            capturing = false; captureCancellation = null;
            RestoreCaptureWindows(() =>
            {
                scrollWindow?.ResumeAfterCoreCapture();
                
                if (pinEditVisible) pinEditor?.Show();
                if (advancedVisible) advancedWindow?.Show();
                if (comparisonVisible) comparisonWindow?.Show(); if (attachmentVisible) attachmentWindow?.Show();
                if (extensionsVisible) extensionsWindow?.Show();
                if (recordingWindow is null) ShowWorkbench();
            });
        }
    }
    private void OpenRecording(SnapFusion.Worker.Protocol.RecordingTarget? target)
    {
        if (exiting) return;
        if (recordingWindow is not null) { recordingWindow.Activate(); return; }
        recordingWindow = new RecordingWindow(Path.Combine(dataDirectory, "recordings"), target);
        recordingWindow.Closed += (_, _) => { recordingWindow = null; if (!exiting) ShowWorkbench(); };
        recordingWindow.Show();
    }

    private void ShowPickedColor(BitmapSource pixel)
    {
        byte[] bytes = new byte[4]; pixel.CopyPixels(bytes, 4, 0);
        string hex = $"#{bytes[2]:X2}{bytes[1]:X2}{bytes[0]:X2}";
        string rgb = $"RGB({bytes[2]}, {bytes[1]}, {bytes[0]})";
        var colorWindow = new Window { Title = UiText.T("屏幕取色"), Owner = this, Width = 360, Height = 220,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new Border { Height = 45, Background = new SolidColorBrush(Color.FromRgb(bytes[2], bytes[1], bytes[0])), Margin = new Thickness(0, 0, 0, 12) });
        content.Children.Add(new TextBox { Text = hex + "    " + rgb, IsReadOnly = true, FontSize = 18 });
        var row = new WrapPanel(); content.Children.Add(row);
        async Task CopyText(string text)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { Clipboard.SetText(text); status.Text = "已复制颜色值：" + text; return; }
                catch (System.Runtime.InteropServices.COMException) when (attempt < 4) { await Task.Delay(40 * (attempt + 1), lifetime.Token); }
            }
        }
        AddButton(row, "复制 HEX", () => CopyText(hex)); AddButton(row, "复制 RGB", () => CopyText(rgb));
        colorWindow.Content = content; colorWindow.Show(); status.Text = "已拾取颜色：" + hex + " · " + rgb;
    }

    private PixelRect MonitorUnderPointer()
    {
        var point = geometry.GetCursorPosition();
        var displays = geometry.GetDisplays();
        return displays.FirstOrDefault(x => x.Bounds.Contains(point))?.Bounds ?? displays[0].Bounds;
    }

    private void RefreshMonitors()
    {
        try
        {
            monitors.ItemsSource = geometry.GetDisplays().Select((x, i) => new MonitorChoice($"屏幕 {i + 1} · {x.Bounds.Width} × {x.Bounds.Height}", x.Bounds)).ToArray();
            monitors.SelectedIndex = 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { status.Text = "读取显示器失败，请检查当前桌面会话。"; }
    }

    private void UpdateHotkeyWarning()
    {
        var unavailable = new List<string>();
        void Check(string label, HotkeyService service, bool enabled, uint modifiers, uint key)
        { if (enabled && service.Current != new Hotkey(modifiers, key)) unavailable.Add(label); }
        Check(UiText.T("截图"), hotkeys, settings.CaptureHotkeyEnabled, settings.CaptureModifiers, settings.CaptureKey);
        Check("贴图显隐", pinHotkeys, settings.PinVisibilityHotkeyEnabled, settings.PinVisibilityModifiers, settings.PinVisibilityKey);
        Check("贴图置顶", pinTopmostHotkeys, settings.PinTopmostHotkeyEnabled, settings.PinTopmostModifiers, settings.PinTopmostKey);
        Check(UiText.T("剪贴板贴图"), clipboardPinHotkeys, settings.ClipboardPinHotkeyEnabled, settings.ClipboardPinModifiers, settings.ClipboardPinKey);
        Check(UiText.T("框选提字"), quickTextHotkeys, settings.QuickTextHotkeyEnabled, settings.QuickTextModifiers, settings.QuickTextKey);
        Check(UiText.T("快截复制"), quickCopyHotkeys, settings.QuickCopyHotkeyEnabled, settings.QuickCopyModifiers, settings.QuickCopyKey);
        Check("退出穿透", recoverHotkeys, settings.PinRecoverHotkeyEnabled, settings.PinRecoverModifiers, settings.PinRecoverKey);
        hotkeyWarning.Text = unavailable.Count == 0 ? string.Empty : string.Format(UiText.T("{0}快捷键不可用，可更换组合；界面按钮仍可使用。"),string.Join(UiText.Language=="en-US"?", ":"、",unavailable.Select(UiText.T)));
        hotkeyBanner.Visibility = unavailable.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        string shortcut = settings.CaptureHotkeyEnabled && !CaptureShortcutUnavailable ? $"{UiText.T("截图")} {HotkeyLabel()} · " : "";
        captureHint.Text = shortcut + UiText.T("Ctrl+V 粘贴图片 · Enter 复制 · Esc 取消");
    }

    private bool RegisterConfiguredHotkey() => hotkeys.TrySet(settings.CaptureHotkeyEnabled ? new Hotkey(settings.CaptureModifiers, settings.CaptureKey) : null);
    private static Hotkey? Binding(bool enabled, uint modifiers, uint key) => enabled ? new Hotkey(modifiers, key) : null;
    private string ReadyMessage() => settings.CaptureHotkeyEnabled ? $"{UiText.T("截图快捷键：")}{HotkeyLabel()}" : UiText.T("全局快捷键已禁用");
    private string HotkeyLabel()
    {
        var parts = new List<string>();
        if ((settings.CaptureModifiers & 2) != 0) parts.Add("Ctrl");
        if ((settings.CaptureModifiers & 4) != 0) parts.Add("Shift");
        if ((settings.CaptureModifiers & 1) != 0) parts.Add("Alt");
        if ((settings.CaptureModifiers & 8) != 0) parts.Add("Win");
        parts.Add(KeyInterop.KeyFromVirtualKey((int)settings.CaptureKey).ToString());
        return string.Join("+", parts);
    }

    private void OpenSettings() => OpenSettings(-1);
    private void OpenSettings(int tab)
    {
        if (exiting || settingsPage?.IsSaving == true) return;
        if (settingsPage is null)
        {
            var original = settings;
            var view = new SettingsView(settings, changed => settings == original ? ApplySettingsAsync(changed)
                : Task.FromResult<string?>("其他页面已更改设置。当前输入已保留；请取消后重新打开设置，避免覆盖新配置。"), Math.Max(0, tab), settingsPageActions, dataDirectory);
            settingsPage = view;
            view.CloseRequested += saved =>
            {
                SelectPage(WorkbenchPage.Home); settingsHost.Children.Remove(view); view.DetachToolbar(); settingsPage = null;
                status.Text = saved ? UiText.T("设置已保存。") : UiText.T("已取消设置修改。");
            };
            settingsHost.Children.Add(view);
        }
        else if (tab >= 0) settingsPage.SelectCategory(tab);
        SelectPage(WorkbenchPage.Settings); ShowWorkbench();
    }
    private void UpdatePolicyLabels()
    {
        historyPauseButton.Content = settings.HistoryEnabled ? UiText.T("暂停历史记录") : UiText.T("恢复历史记录");
        UiTheme.SetButtonIcon(historyPauseButton, settings.HistoryEnabled ? "pause" : "play");
        sensitiveButton.Content = settings.SensitiveMode ? UiText.T("敏感模式：开") : UiText.T("敏感模式：关");
        UiTheme.SetButtonIcon(sensitiveButton, "lock");
        sensitiveButton.FontWeight = settings.SensitiveMode ? FontWeights.Bold : FontWeights.Normal;
        historyPauseButton.IsEnabled = !applyingSettings;
        sensitiveButton.IsEnabled = !applyingSettings;
        moreTools.Header = UiText.T("截图选项");
        retainEditable.IsEnabled = persistenceEnabled && settings.HistoryEnabled && !settings.SensitiveMode && !applyingSettings;
        if (!retainEditable.IsEnabled) { retainEditable.IsChecked = false; editablePolicyVersion++; }
    }

    private Task EnsurePersistenceAsync()
    {
        if (!persistenceEnabled) return Task.CompletedTask;
        // A failed attempt is retryable; a running or successful attempt remains shared.
        if (persistenceStartup is null || persistenceStartup.IsFaulted || persistenceStartup.IsCanceled)
            persistenceStartup = InitializePersistenceAsync();
        return persistenceStartup;
    }

    private async Task InitializePersistenceAsync()
    {
        bool unclean = await Task.Run(() =>
        {
            Directory.CreateDirectory(dataDirectory);
            string marker = Path.Combine(dataDirectory, "session.running");
            bool existed = File.Exists(marker); File.WriteAllText(marker, "1");
            diagnostics.Write(DiagnosticEventCode.ApplicationStarted); return existed;
        });
        await history.ConfigureAsync(settings.HistoryEnabled && !settings.SensitiveMode, settings.HistoryMaxMiB * 1024L * 1024, settings.HistoryOcrIndexEnabled);
        await pinSessions.ConfigureAsync(settings.RestorePins && !settings.SensitiveMode, clearExisting: !settingsStore.IsReadOnly && (!settings.RestorePins || settings.SensitiveMode));
        if (settings.RestorePins && !settings.SensitiveMode)
        {
            try
            {
                var savedPins = await pinSessions.LoadAsync();
                // Exit or policy changes may arrive while storage is loading. Defer opening
                // old frames until the new policy is known, or merge them at shutdown.
                if (exiting || applyingSettings) { unrestoredPins = savedPins; return; }
                int restored = 0;
                var pendingRestore = new List<PinRestoreItem>();
                foreach (var saved in savedPins)
                {
                    if (settings.SensitiveMode || !settings.RestorePins) break;
                    if (exiting || applyingSettings) { pendingRestore.Add(saved); continue; }
                    try { PinSessionService.Restore(pins, saved); restored++; }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    { pendingRestore.Add(saved); diagnostics.Write(DiagnosticEventCode.PinRecoveryFailed, error); }
                }
                unrestoredPins = settings.SensitiveMode || !settings.RestorePins ? [] : pendingRestore;
                if (restored > 0) status.Text = $"已恢复 {restored} 张贴图，全部关闭穿透模式。";
                if (unrestoredPins.Count > 0) status.Text += $" {unrestoredPins.Count} 张旧贴图暂未打开，内容已保留；请关闭部分当前贴图后重试退出。";
                if (pinSessions.LastSkippedCount > 0) status.Text += $" {pinSessions.LastSkippedCount} 条快照缺失或损坏，已跳过，其余贴图可继续使用。";
                if (pinSessions.LastDeferredCount > 0) status.Text += $" {pinSessions.LastDeferredCount} 条快照暂时无法读取，原文件已保留；解除占用或访问限制后重试退出，重启后恢复。";
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { await pinSessions.ConfigureAsync(false, clearExisting: false); diagnostics.Write(DiagnosticEventCode.PinRecoveryFailed, error); status.Text = "贴图快照无法读取，已暂停快照写入以保留原文件；当前截图功能可正常使用。"; }
        }
        if (unclean) status.Text += " 上次退出未完成；历史索引将在首次读取时检查，已保存文件仍保留。";
        if (!exiting) checkpointTimer.Start();
    }

    private void RestorePendingPins()
    {
        var pendingRestore = new List<PinRestoreItem>();
        foreach (var item in unrestoredPins)
        {
            try { PinSessionService.Restore(pins, item); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { pendingRestore.Add(item); diagnostics.Write(DiagnosticEventCode.PinRecoveryFailed, error); }
        }
        unrestoredPins = pendingRestore;
    }

    private void RecordOutput(BitmapSource bitmap, Guid id, string kind, EditorView? editable = null)
        => QueueHistoryOutput(bitmap, id, kind,
            id == captureSessionId ? sourceApplication : null, editable?.Original, editable?.Document.ToJson());

    private void QueueHistoryOutput(BitmapSource bitmap, Guid id, string kind, string? sourceApp,
        BitmapSource? original = null, string? annotationsJson = null)
    {
        if (!persistenceEnabled || !settings.HistoryEnabled || settings.SensitiveMode) return;
        try
        {
            history.TryEnqueue(id, bitmap, kind, settings.SourceAppEnabled ? sourceApp : null, original, annotationsJson);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { diagnostics.Write(DiagnosticEventCode.HistoryWriteFailed, error); status.Text = "图片已输出，但历史未更新。请检查本地历史；此前副本可能仍存在。"; }
    }

    private async Task ApplyQuickSettingAsync(AppSettings changed)
    {
        string? error = await ApplySettingsAsync(changed);
        if (error is not null) status.Text = error;
    }

    internal async Task<string?> ApplySettingsAsync(AppSettings changed)
    {
        if (applyingSettings || exiting) return "正在应用设置，请稍后再试。";
        changed.Validate();
        if (changed.SensitiveMode)
        {
            screenshotAi?.Revoke();
            captureCopyNotice?.Close(); pendingClipboard?.Dispose(); pendingClipboard = null;
            if (!settings.SensitiveMode) ClearRegionSession();
        }
        applyingSettings = true; UpdatePolicyLabels();
        AppSettings previousSettings = settings;
        var services = new[] { hotkeys, pinHotkeys, pinTopmostHotkeys, recoverHotkeys, quickCopyHotkeys, clipboardPinHotkeys, quickTextHotkeys };
        var previousBindings = services.Select(x => x.Current).ToArray();
        var nextBindings = new[]
        {
            Binding(changed.CaptureHotkeyEnabled, changed.CaptureModifiers, changed.CaptureKey),
            Binding(changed.PinVisibilityHotkeyEnabled, changed.PinVisibilityModifiers, changed.PinVisibilityKey),
            Binding(changed.PinTopmostHotkeyEnabled, changed.PinTopmostModifiers, changed.PinTopmostKey),
            Binding(changed.PinRecoverHotkeyEnabled, changed.PinRecoverModifiers, changed.PinRecoverKey),
            Binding(changed.QuickCopyHotkeyEnabled, changed.QuickCopyModifiers, changed.QuickCopyKey),
            Binding(changed.ClipboardPinHotkeyEnabled, changed.ClipboardPinModifiers, changed.ClipboardPinKey),
            Binding(changed.QuickTextHotkeyEnabled, changed.QuickTextModifiers, changed.QuickTextKey)
        };
        bool restrictive = changed.SensitiveMode || !changed.HistoryEnabled || previousSettings.RestorePins && !changed.RestorePins || previousSettings.SourceAppEnabled && !changed.SourceAppEnabled ||
            previousSettings.HistoryOcrIndexEnabled && !changed.HistoryOcrIndexEnabled;
        bool startupChanged = changed.StartupEnabled != settings.StartupEnabled;
        bool historyPolicyChanged = previousSettings.HistoryEnabled != changed.HistoryEnabled ||
            previousSettings.SensitiveMode != changed.SensitiveMode || previousSettings.HistoryMaxMiB != changed.HistoryMaxMiB ||
            previousSettings.SourceAppEnabled != changed.SourceAppEnabled || previousSettings.HistoryOcrIndexEnabled != changed.HistoryOcrIndexEnabled;
        bool pinPolicyChanged = previousSettings.RestorePins != changed.RestorePins || previousSettings.SensitiveMode != changed.SensitiveMode;
        string? startupBefore = null;
        bool startupAttempted = false;
        var startup = new StartupRegistration(new WindowsCurrentUserStartupStore());
        try
        {
            try { await EnsurePersistenceAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A marker/storage failure must not prevent saving a stricter privacy policy.
                // Keep the failed startup task so the next explicit operation retries it.
                diagnostics.Write(DiagnosticEventCode.PinRecoveryFailed, error);
            }
            // Unrelated preferences must not cancel already accepted writes.
            if (historyPolicyChanged)
            {
                if (!restrictive) await history.DrainAsync();
                await history.ConfigureAsync(false, changed.HistoryMaxMiB * 1024L * 1024);
            }
            if (previousSettings.HistoryOcrIndexEnabled && !changed.HistoryOcrIndexEnabled)
                await history.ClearTextIndexAsync();
            if (changed.SensitiveMode || !changed.RestorePins) unrestoredPins = [];
            if (pinPolicyChanged) await pinSessions.ConfigureAsync(false, clearExisting: changed.SensitiveMode || !changed.RestorePins);
            // Release only our own bindings needed by another action, allowing an in-app hotkey swap.
            for (int index = 0; index < services.Length; index++)
                if (previousBindings[index] is { } existing && nextBindings.Where((_, target) => target != index).Contains(existing)) services[index].TrySet(null);
            for (int index = 0; index < services.Length; index++)
                if (!services[index].TrySet(nextBindings[index])) throw new InvalidOperationException("热键已占用，请更换组合后重试。");
            await Task.Run(() =>
            {
                if (startupChanged)
                {
                    startupBefore = startup.CaptureState(); startupAttempted = true;
                    startup.SetEnabled(changed.StartupEnabled, Environment.ProcessPath ?? throw new InvalidOperationException("启动文件路径不可用。"));
                }
                settingsStore.Save(changed);
            });
            settings = changed;
            if (previousSettings.QuickAnnotationColor != settings.QuickAnnotationColor) lastQuickAnnotationColor = null;
            if (previousSettings.QuickAnnotationWidth != settings.QuickAnnotationWidth) lastQuickAnnotationWidth = null;
            if (previousSettings.QuickToolbarPinnedTools != settings.QuickToolbarPinnedTools) lastQuickPinnedTools = null;
            if (!string.Equals(previousSettings.Theme, settings.Theme, StringComparison.Ordinal)) UiTheme.Apply(UiTheme.Parse(settings.Theme));
            UpdateThemeLabel();
            if (!settings.SourceAppEnabled || settings.SensitiveMode) ForgetSourceDetails();
            if (historyPolicyChanged) await history.ConfigureAsync(settings.HistoryEnabled && !settings.SensitiveMode, settings.HistoryMaxMiB * 1024L * 1024, settings.HistoryOcrIndexEnabled);
            if (pinPolicyChanged) await pinSessions.ConfigureAsync(settings.RestorePins && !settings.SensitiveMode, clearExisting: false);
            diagnostics.Write(DiagnosticEventCode.ConfigurationSaved);
            status.Text = settings.SensitiveMode ? "敏感模式已生效：停止历史与贴图快照写入，不恢复快照。现有历史未删除。" :
                !settings.HistoryEnabled ? "历史记录已暂停。单独启用的贴图恢复仍会保存快照；使用敏感模式可同时关闭。" : ReadyMessage();
            if (persistenceStartup?.IsFaulted == true)
                status.Text += " 设置已保存，但本地存储初始化仍失败；周期贴图快照仍暂停。修复存储后请再次保存设置或重试退出。";
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            diagnostics.Write(DiagnosticEventCode.ConfigurationFailed, error);
            bool rollback = true;
            foreach (var service in services) rollback &= service.TrySet(null);
            for (int index = 0; index < services.Length; index++) rollback &= services[index].TrySet(previousBindings[index]);
            if (startupAttempted)
            {
                try { await Task.Run(() => startup.RestoreState(startupBefore)); }
                catch (Exception rollbackError) when (rollbackError is not OutOfMemoryException)
                { diagnostics.Write(DiagnosticEventCode.StartupRegistrationFailed, rollbackError); rollback = false; }
            }
            settings = restrictive ? previousSettings with { SensitiveMode = previousSettings.SensitiveMode || changed.SensitiveMode,
                HistoryEnabled = previousSettings.HistoryEnabled && changed.HistoryEnabled, RestorePins = previousSettings.RestorePins && changed.RestorePins,
                SourceAppEnabled = previousSettings.SourceAppEnabled && changed.SourceAppEnabled,
                HistoryOcrIndexEnabled = previousSettings.HistoryOcrIndexEnabled && changed.HistoryOcrIndexEnabled } : previousSettings;
            if (!settings.SourceAppEnabled || settings.SensitiveMode) ForgetSourceDetails();
            // Only policies that remain explicitly allowed may resume; a failed privacy tightening is retained in memory.
            if (historyPolicyChanged) await history.ConfigureAsync(settings.HistoryEnabled && !settings.SensitiveMode, settings.HistoryMaxMiB * 1024L * 1024, settings.HistoryOcrIndexEnabled);
            if (pinPolicyChanged) await pinSessions.ConfigureAsync(settings.RestorePins && !settings.SensitiveMode, clearExisting: false);
            return (restrictive ? "本次会话已采用更严格的隐私设置，但设置未能持久保存。" : "设置未能保存，已保留此前配置。") +
                (rollback ? " 请检查热键占用、配置版本或本地存储权限。" : " 部分热键或启动项未能恢复，请在设置中检查；截图按钮仍可使用。");
        }
        finally
        {
            if (settings.SensitiveMode || !settings.RestorePins) unrestoredPins = [];
            else RestorePendingPins();
            if (desktopChannelEnabled) ReloadAutomation();
            applyingSettings = false; UpdatePolicyLabels(); UpdateHotkeyWarning(); comparisonWindow?.RefreshAiAvailability();
            if (persistenceStartup?.IsCompletedSuccessfully == true && !exiting) checkpointTimer.Start();
        }
    }

    private void OpenHistory()
    {
        if (exiting || settingsPage?.IsSaving == true) return;
        if (historyPage is not null) { SelectPage(WorkbenchPage.History); ShowWorkbench(); _ = historyPage.RefreshPageAsync(); return; }
        historyPage = new HistoryView(history,
            (entry, bitmap) =>
            {
                if (exiting || !ConfirmReplace()) return;
                SetImage(bitmap, kind: "other", sessionId: entry.RemovedAtUtc is null ? entry.Id : null);
                status.Text = entry.RemovedAtUtc is not null ? "已移除的项目作为新副本打开；旧内部副本仍保留。" :
                    captureSessionId!=entry.Id ? "这张历史图片已经在其他标签打开，本页将作为独立副本输出。" :
                    "已打开历史图片，成功复制、保存或贴图后将更新同一条历史。";
                ShowWorkbench();
            },
            bitmap => { if (!exiting) pins.Create(bitmap); }, diagnostics, (entry, original, document) =>
            {
                if (exiting || !ConfirmReplace()) return;
                SetImage(original, kind: "other", sessionId: entry.RemovedAtUtc is null ? entry.Id : null, document: document);
                status.Text = "已恢复原图和标注，可继续选择、修改或删除对象。原图含遮挡前内容；下次输出默认仅保留合成图。" +
                    (entry.RemovedAtUtc is null ? "" : " 此项已移除，将作为新副本打开；旧可编辑原图仍保留，需在历史中永久删除。");
                ShowWorkbench();
            }, historyPageActions);
        historyHost.Children.Add(historyPage); SelectPage(WorkbenchPage.History); ShowWorkbench();
    }
    private async Task ExportDiagnosticsAsync()
    {
        if (MessageBox.Show(this, "导出内容：程序版本、系统版本、已脱敏的诊断事件日志。\n不含截图、贴图快照、历史数据库、OCR、剪贴板、配置文件或文件路径。\n\n只生成本地 ZIP，不会上传。", "确认诊断导出清单", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "ZIP 压缩文件|*.zip", FileName = $"SnapFusion-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        await DiagnosticExport.SaveAsync(Path.Combine(dataDirectory, "logs"), dialog.FileName);
        status.Text = "已按清单导出脱敏诊断到本地，未上传。";
    }

    private Task CopyAsync() => CopyCurrentAsync(async (bitmap, token) =>
    {
        await CopyWithFeedbackAsync(bitmap, token);
        status.Text = UiText.T("合成图片已复制。");
    });

    internal Task CopyCurrentAsync(Func<BitmapSource, CancellationToken, Task> copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return OutputCurrentAsync(async (bitmap, _, token) => { await copy(bitmap, token); return true; });
    }

    internal Task CopyCurrentAsync(Func<BitmapSource, Task> copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return OutputCurrentAsync(async (bitmap, _, _) => { await copy(bitmap); return true; });
    }

    private Task OutputCurrentAsync(Func<BitmapSource, PixelPoint?, CancellationToken, Task<bool>> output, bool acknowledge = true,
        bool requireCurrent = false, CancellationToken cancellationToken = default, bool savedFile = false)
    {
        if (image is null || exiting || IsOutputPending) return Task.CompletedTask;
        return TrackOutputAsync(operation => RunCurrentOutputAsync(output, acknowledge, operation, requireCurrent,savedFile), cancellationToken);
    }

    private async Task TrackOutputAsync(Func<CancellationTokenSource, Task> action, CancellationToken cancellationToken = default)
    {
        if (exiting) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Register before invoking a synchronous picker, which can reenter the exit path.
        pendingOutputs.Add(operation, cleanup);
        try { await action(operation); }
        finally { pendingOutputs.Remove(operation); cleanup.TrySetResult(); }
    }

    private async Task RunCurrentOutputAsync(Func<BitmapSource, PixelPoint?, CancellationToken, Task<bool>> output, bool acknowledge, CancellationTokenSource operation, bool requireCurrent,bool savedFile)
    {
        outputCancellation = operation; UpdateOutputButtons();
        var currentEditor = editor;
        long editablePolicy = editablePolicyVersion;
        bool keepEditable = acknowledge && retainEditable.IsChecked == true && retainEditable.IsEnabled;
        if (acknowledge) retainEditable.IsChecked = false;
        Guid session = captureSessionId;
        string kind = sourceKind;
        try
        {
            status.Text = "正在合成所选版本…可继续编辑、截图或取消输出。";
            Task<BitmapSource> rendering = currentEditor?.ExportAsync(operation.Token) ?? Task.FromResult(image!);
            long revision = editRevision; // ExportAsync commits pending UI fields before yielding.
            PixelPoint? origin = ExportOrigin(imageOrigin, currentEditor?.Document);
            var layout = workbenchCaptureLayout;
            PixelRect? capturedArea = null;
            if (layout is not null && imageOrigin is { } physical && currentEditor?.Document is { } document)
            {
                var crop = document.Presentation.SourceArea(document.ImageWidth, document.ImageHeight);
                // Remember the source pixels, never decorative borders/rotations of the exported bitmap.
                capturedArea = new PixelRect(physical.X + crop.X, physical.Y + crop.Y, crop.Width, crop.Height);
            }
            var bitmap = await rendering;
            operation.Token.ThrowIfCancellationRequested();
            if (exiting) return;
            if (requireCurrent && (!ReferenceEquals(currentEditor, editor) || revision != editRevision || editor?.HasPendingEdits == true))
            {
                status.Text = "合成期间图像已更改，请完成编辑后重试。";
                return;
            }
            if (!await output(bitmap, origin, operation.Token))
            { if (!exiting) status.Text = "已取消输出，当前图片保留。"; return; }
            if (!acknowledge) return;
            if (capturedArea is { } area) RememberSuccessfulCapture(area, layout);
            // A completed side effect cannot be undone by a late cancellation.
            if (ReferenceEquals(editor, currentEditor) && editRevision == revision && editor?.HasPendingEdits != true && !exiting)
            {
                exportedRevision = revision; unsavedCapture = false;
                if(savedFile){savedAt=revision;RefreshTabs();}
                RecordOutput(bitmap, session, kind, keepEditable && editablePolicy == editablePolicyVersion ? currentEditor : null);
            }
            else if (!exiting) status.Text = "所选版本已输出；当前编辑内容已变化，本次未更新历史。请重新输出当前图片以保存新版本。";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { if (!exiting) status.Text = "已取消尚未完成的输出，当前图片保留。"; }
        finally
        {
            outputCancellation = null; UpdateOutputButtons();
        }
    }

    internal static PixelPoint? ExportOrigin(PixelPoint? sourceOrigin, AnnotationDocument? document)
    {
        if (sourceOrigin is not { } origin || document is null) return sourceOrigin;
        var presentation = document.Presentation;
        var crop = presentation.SourceArea(document.ImageWidth, document.ImageHeight);
        // Pin the visible crop at its source position; rotation keeps that top-left anchor.
        // Decorative padding grows outside the image instead of shifting its content.
        int inset = presentation.Padding + presentation.BorderWidth;
        return new PixelPoint(origin.X + crop.X - inset, origin.Y + crop.Y - inset);
    }

    private void UpdateOutputButtons()
    {
        copyButton.IsEnabled = saveButton.IsEnabled = pinButton.IsEnabled = image is not null && !IsOutputPending && !exiting;
        cancelOutputButton.IsEnabled = IsOutputPending && !exiting;
        cancelOutputButton.Visibility = IsOutputPending ? Visibility.Visible : Visibility.Collapsed;
        CommandManager.InvalidateRequerySuggested();
    }

    internal Task CopyPinnedImageAsync(BitmapSource bitmap, Func<BitmapSource, CancellationToken, Task>? copy = null) =>
        RunPinOutputAsync(async token =>
        {
            if (copy is not null) await copy(bitmap,token);
            else await CopyWithFeedbackAsync(bitmap,token);
            if (!exiting) status.Text = "贴图已复制。";
        });

    internal Task SavePinnedImageAsync(BitmapSource bitmap, Func<string?>? chooseFile = null, Func<BitmapSource, string, CancellationToken, Task>? saveImage = null) =>
        RunPinOutputAsync(async token =>
        {
            if (!await SaveImageAsync(bitmap, token, chooseFile, saveImage) && !exiting)
                status.Text = "已取消保存，贴图仍保留。";
        });

    private Task RunPinOutputAsync(Func<CancellationToken, Task> action) => TrackOutputAsync(async operation =>
    {
        try { await action(operation.Token); }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { if (!exiting) status.Text = "已取消尚未完成的输出，贴图仍保留。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (persistenceEnabled) diagnostics.Write(DiagnosticEventCode.ExportFailed, error);
            if (!exiting)
            {
                string message = error is UnauthorizedAccessException
                    ? "无法写入或替换文件，请检查权限、只读属性和文件是否被占用。"
                    : UiErrors.Describe(error);
                status.Text = message + " 贴图仍保留，可重试。";
            }
        }
    });

    internal void SetImage(BitmapSource bitmap, PixelPoint? origin = null, string kind = "capture", Guid? sessionId = null, string? sourceApp = null, AnnotationDocument? document = null,
        CaptureDisplayLayout? captureLayout = null)
    {
        CheckDraftCapacity(bitmap);
        var next = document is null ? new EditorView(bitmap) : new EditorView(bitmap, document);
        if (activeOrder!=0)
        {
            inactiveDrafts.Add(Snapshot());
            // Opening a flattened and an editable view of the same history entry must
            // never let output in one tab overwrite the other tab's record.
            if (sessionId is Guid id && inactiveDrafts.Any(d=>d.Session==id)) sessionId=null;
            activeOrder=++lastOrder;
        }
        currentFile=null;
        savedAt=kind=="file" || (sessionId is not null && document?.HasEdits!=true) ? 0 : null;
        retainEditable.IsChecked = false;
        if (editor is not null) editor.Document.Changed -= OnEditorDocumentChanged;
        image = bitmap; editor = next; imageOrigin = origin; preview.Content = next;
        hasLongImage = LocalRecognitionService.IsLong(bitmap);
        workbenchCaptureLayout = captureLayout;
        captureSessionId = sessionId ?? Guid.NewGuid(); sourceKind = kind;
        sourceApplication = sourceApp;
        editRevision = exportedRevision = 0;
        InvalidateToolImages();
        unsavedCapture = sessionId is null && kind is "capture" or "other";
        next.Document.Changed += OnEditorDocumentChanged;
        RefreshTabs();
        emptyState.Visibility = Visibility.Collapsed;
        SelectPage(WorkbenchPage.Home);
        refreshShell?.Invoke();
        UpdateOutputButtons();
    }

    private void OnEditorDocumentChanged(object? sender, EventArgs e)
    {
        // Replacing the view can leave old focus/style callbacks in the dispatcher.
        // Only the current document may change this session's revision or pending history.
        if (exiting || !ReferenceEquals(sender, editor?.Document)) return;
        editRevision++; history.InvalidatePending(captureSessionId);
        if(activeOrder!=0 && savedAt==editRevision-1) RefreshTabs();
        InvalidateToolImages();
    }

    private void InvalidateToolImages()
    {
        advancedWindow?.InvalidateSource();
        attachmentWindow?.InvalidateSource();
    }

    internal EditorView? Editor => editor;
    internal PinManager Pins => pins;
    internal HistoryService History => history;
    internal AppSettings CurrentSettings => settings;
    internal Task PersistenceReady => persistenceStartup ?? Task.CompletedTask;
    internal Task CloseSessionAsync() => ExitAsync();
    internal Task PinCurrentAsync() => OutputCurrentAsync((bitmap, origin, _) =>
    {
        pins.Create(bitmap, origin);
        status.Text = $"已贴出合成图片，共 {pins.Count} 张。";
        return Task.FromResult(true);
    });

    private void RecoverPins()
    {
        pins.ExitAllPassThrough();
        status.Text = "所有贴图已退出鼠标穿透，可重新拖动或右键关闭。";
    }

    private void RunPinAction(Action action) => _ = GuardAsync(() => { if (!exiting) action(); return Task.CompletedTask; });

    private Task OpenImagesAsPinsAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*", Multiselect = true };
        return PinFilesAsync(() => dialog.ShowDialog(this) == true ? dialog.FileNames : null);
    }

    /// <summary>G12E: batch-pin the selected files. Each file is decoded independently; one bad file is reported
    /// and the rest continue. The sources are opened read-only and never overwritten; cancellation keeps already pinned images.</summary>
    internal async Task PinFilesAsync(Func<IReadOnlyList<string>?> chooseFiles,
        Func<string, CancellationToken, Task<BitmapSource>>? load = null)
    {
        ArgumentNullException.ThrowIfNull(chooseFiles);
        if (exiting || IsImportPending) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        importCancellation = operation; UpdateImportButtons();
        try
        {
            var paths = chooseFiles(); if (paths is null || paths.Count == 0) return;
            int pinned = 0; var failures = new List<string>();
            for (int index = 0; index < paths.Count; index++)
            {
                operation.Token.ThrowIfCancellationRequested();
                string path = paths[index];
                status.Text = $"正在贴出图片 {index + 1}/{paths.Count}…可点击“取消导入”停止。";
                try
                {
                    var bitmap = await (load is null
                        ? ImageTransfer.LoadFileAsync(path, cancellationToken: operation.Token)
                        : load(path, operation.Token));
                    operation.Token.ThrowIfCancellationRequested();
                    if (exiting) return;
                    pins.Create(bitmap); RecordOutput(bitmap, Guid.NewGuid(), "file"); pinned++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidDataException)
                { failures.Add(Path.GetFileName(path)); }
                catch (InvalidOperationException error) when (error.Message.StartsWith("贴图已达到", StringComparison.Ordinal))
                { failures.Add(Path.GetFileName(path) + "（容量不足）"); }
            }
            status.Text = failures.Count == 0
                ? $"已从 {pinned} 张图片创建贴图。"
                : $"已贴出 {pinned} 张，{failures.Count} 张未完成。\n{string.Join(Environment.NewLine, failures)}";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { if (!exiting) status.Text = "已取消导入，已贴出的图片保留。"; }
        finally { importCancellation = null; UpdateImportButtons(); }
    }

    private Task OpenImageAsync(bool asPin = false)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*", Multiselect = false };
        return OpenImageAsync(asPin, () => dialog.ShowDialog(this) == true ? dialog.FileName : null);
    }

    internal Task PasteImageAsync(Func<BitmapSource>? read = null, Func<bool>? confirm = null)
    {
        if (exiting || IsImportPending || IsOutputPending || CurrentPage != WorkbenchPage.Home) return Task.CompletedTask;
        var bitmap = (read ?? ImageTransfer.ReadClipboardImage)();
        if (exiting || !(confirm is null ? ConfirmReplace() : ConfirmReplace(confirm))) return Task.CompletedTask;
        SetImage(bitmap, kind: "clipboard");
        status.Text = $"已粘贴 {bitmap.PixelWidth} × {bitmap.PixelHeight} 像素图片。";
        return Task.CompletedTask;
    }

    internal async Task OpenImageAsync(bool asPin, Func<string?> chooseFile, Func<bool>? confirm = null,
        Func<string, CancellationToken, Task<BitmapSource>>? load = null)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        if (exiting || IsImportPending) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        importCancellation = operation; UpdateImportButtons();
        try
        {
            var path = chooseFile(); if (path is null) return;
            operation.Token.ThrowIfCancellationRequested();
            status.Text = "正在打开图片…可继续编辑、截图或取消导入。";
            var bitmap = await (load is null
                ? ImageTransfer.LoadFileAsync(path, cancellationToken: operation.Token)
                : load(path, operation.Token));
            operation.Token.ThrowIfCancellationRequested();
            // Decoding may take time: confirm against the current editor, not the one present at selection.
            if (exiting) return;
            if (!asPin && !(confirm is null ? ConfirmReplace() : ConfirmReplace(confirm)))
            { status.Text = UiText.T("已取消替换，当前图片和编辑内容保留。"); return; }
            operation.Token.ThrowIfCancellationRequested();
            if (asPin) { pins.Create(bitmap); RecordOutput(bitmap, Guid.NewGuid(), "file"); }
            else
            {
                SetImage(bitmap, kind: "file");
                currentFile=settings.SensitiveMode ? null : Path.GetFileName(path);
                if(activeOrder!=0)RefreshTabs();
            }
            status.Text = $"已打开 {bitmap.PixelWidth} × {bitmap.PixelHeight} 像素图片。";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { if (!exiting) status.Text = "已取消导入，当前图片和贴图保留。"; }
        finally { importCancellation = null; UpdateImportButtons(); }
    }

    private void UpdateImportButtons()
    {
        openImageButton.IsEnabled = filePinButton.IsEnabled = !IsImportPending && !exiting;
        cancelImportButton.IsEnabled = IsImportPending && !exiting;
        cancelImportButton.Visibility = IsImportPending ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool ConfirmReplace(bool updating = false, bool leaving = false) => ConfirmReplace(() =>
    {
        ShowWorkbench();
        string prompt = leaving && activeOrder!=0 ? $"退出会关闭 {DraftCount} 个暂存标签，未保存的编辑不会恢复。确认继续？" : updating ? "重启会结束当前编辑并关闭工具窗口。如需保留当前内容，请取消并先保存。" :
            "当前标注仍在内存中。继续将结束此编辑会话；如需保留，请先保存。";
        return MessageBox.Show(this, prompt, "结束当前编辑？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }, requireConfirmation: (leaving && activeOrder!=0) || updating && (unsavedCapture || advancedWindow is not null || attachmentWindow is not null || comparisonWindow is not null || (pins.Count > 0 && (!settings.RestorePins || settings.SensitiveMode))));

    internal bool ConfirmReplace(Func<bool> confirm, bool requireConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (confirmingReplacement || exiting || lifetime.IsCancellationRequested) return false;
        if (!requireConfirmation && activeOrder!=0) return editor!.TryCommitInteraction();
        if (!requireConfirmation && (editor is null || (!editor.HasPendingEdits && (!editor.HasEdits || editRevision == exportedRevision)))) return true;
        var current = editor; long revision = editRevision;
        confirmingReplacement = true;
        try
        {
            // Modal dialogs pump callbacks. Approval only covers the editor version originally shown.
            return confirm() && !exiting && !lifetime.IsCancellationRequested &&
                ReferenceEquals(editor, current) && editRevision == revision;
        }
        finally { confirmingReplacement = false; }
    }

    private Task SaveAsync() => SaveCurrentAsync(SaveImageAsync);

    internal Task SaveCurrentAsync(Func<BitmapSource, CancellationToken, Task<bool>> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        return OutputCurrentAsync((bitmap, _, token) => save(bitmap, token), savedFile:true);
    }

    internal Task SaveCurrentAsync(Func<BitmapSource, bool> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        return OutputCurrentAsync((bitmap, _, _) => Task.FromResult(save(bitmap)), savedFile:true);
    }

    private Task<bool> SaveImageAsync(BitmapSource bitmap, CancellationToken cancellationToken) =>
        SaveImageAsync(bitmap, cancellationToken, null, null,editor);

    internal string ComposeDefaultSaveFileName()
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return settings.AutoNumberFiles ? $"SnapFusion-{stamp}-{Interlocked.Increment(ref saveSequence):D4}.png" : $"SnapFusion-{stamp}.png";
    }

    private async Task<bool> SaveImageAsync(BitmapSource bitmap, CancellationToken cancellationToken,
        Func<string?>? chooseFile, Func<BitmapSource, string, CancellationToken, Task>? saveImage, EditorView? savingEditor=null)
    {
        string? path = (chooseFile ?? (() =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 图片|*.png|JPEG 图片|*.jpg", FileName = ComposeDefaultSaveFileName(), OverwritePrompt = true, AddExtension = true };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }))();
        cancellationToken.ThrowIfCancellationRequested();
        if (path is null) return false;
        await (saveImage ?? ImageTransfer.SaveAsync)(bitmap, path, cancellationToken);
        if (!exiting && savingEditor is not null && ReferenceEquals(savingEditor,editor) && !settings.SensitiveMode) currentFile=Path.GetFileName(path);
        if (!exiting) status.Text = UiText.T("合成图片已保存。");
        return true;
    }

    public void ShowWorkbench() { if (exiting) return; Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (exitCheckpointPending || exitCleanupPending) { e.Cancel = true; return; }
        if (exitOnClose && !exiting && tray?.IsRegistered == true) { e.Cancel = true; Hide(); }
        else if (persistenceEnabled && !exiting) { e.Cancel = true; Exit(); }
    }
    private void Exit() => _ = GuardAsync(ExitAsync);
    private void RestoreCaptureWindows(Action restore)
    {
        if (exiting) { if (!lifetime.IsCancellationRequested) captureRestore = restore; }
        else restore();
    }
    private void RestoreCancelledCapture()
    {
        var restore = captureRestore; captureRestore = null;
        restore?.Invoke();
    }
    private void FreezeExitInteractions()
    {
        var auxiliary = OwnedWindows.Cast<Window>().Concat(new Window?[]
        { advancedWindow, comparisonWindow, attachmentWindow, recordingWindow, scrollWindow, activeQuickEdit, extensionsWindow }.OfType<Window>());
        exitInteractions ??= new ExitInteractionBarrier(auxiliary, pins.Windows);
        CancelCurrentImport(); CancelCurrentOutput();
        foreach (var output in pendingOutputs.Keys.ToArray()) output.Cancel();
        captureCancellation?.Cancel(); overlay?.Close();
        activeQuickEdit?.CancelSession();
    }
    internal string? UpdateBlocker()
    {
        if (exiting || applyingSettings || settingsPage?.IsSaving == true) return "当前正在保存或退出，请稍后重试更新。";
        if (pinEditor is not null) return "请先完成或关闭贴图编辑。";
        if (recordingWindow?.BlocksUpdate == true) return "请先结束录制或等待编码完成，再点「更新并重启」。";
        if (capturing || activeQuickEdit is not null || scrollWindow is not null) return "请先完成或关闭当前截图，再点「更新并重启」。";
        if (IsImportPending || pendingOutputs.Count > 0 || advancedWindow?.IsProcessing == true ||
            comparisonWindow?.PendingCommand.IsCompleted == false || comparisonWindow?.PendingOperation.IsCompleted == false ||
            attachmentWindow?.PendingOperation.IsCompleted == false || extensionsWindow?.PendingOperation.IsCompleted == false)
            return "当前任务尚未完成，请完成后再点「更新并重启」。";
        return null;
    }

    internal Task<string?> RestartForUpdateAsync(Func<Task> startUpdater) => ExitCoreAsync(startUpdater);
    private Task ExitAsync() => ExitCoreAsync(null);

    private async Task<string?> ExitCoreAsync(Func<Task>? startUpdater)
    {
        if (startUpdater is not null && UpdateBlocker() is { } busy) return busy;
        if (pinEditor is not null) { pinEditor.Activate(); return "请先完成或关闭贴图编辑。"; }
        if (exiting || applyingSettings || !ConfirmReplace(updating: startUpdater is not null, leaving:true))
            return "已暂缓重启，当前编辑已保留。准备好后再点「更新并重启」。";
        if (exitOnClose && historyPage is { HasDrafts: true } drafts && !await drafts.ResolveDraftsAsync())
            return "历史标签尚未保存，已暂缓退出。";
        if (exiting || applyingSettings) return "当前操作正在进行，请稍后重试。";
        // A save/discard prompt may pump the dispatcher and start another task.
        if (startUpdater is not null && UpdateBlocker() is { } newActivity) return newActivity;
        exiting = true; checkpointTimer.Stop();
        status.Text = "正在保存贴图并退出，请稍候…";
        IsEnabled = false;
        FreezeExitInteractions();
        // A failed snapshot must not tear down the only live copy of a pin.
        // Keep lifetime and auxiliary tools usable until this reversible phase succeeds.
        if (persistenceEnabled)
        {
            exitCheckpointPending = true;
            try
            {
                await EnsurePersistenceAsync();
                await pinSessions.CheckpointAsync(pins, force: true, unrestoredPins);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                diagnostics.Write(DiagnosticEventCode.PinSnapshotFailed, error);
                exitInteractions?.Dispose(); exitInteractions = null;
                RestorePendingPins();
                exiting = false; IsEnabled = true; checkpointTimer.Start();
                RestoreCancelledCapture();
                exitSaveFailed = true; exitFailureActions.Visibility = Visibility.Visible;
                UpdateOutputButtons(); UpdateImportButtons(); ShowWorkbench();
                status.Text = "退出已取消：贴图快照未能保存，当前图片和贴图已保留。请检查存储空间、权限、文件占用或快照数量/大小上限后重试退出；也可先另存图片，再在设置中关闭贴图恢复。";
                if (unrestoredPins.Count > 0) status.Text += $" {unrestoredPins.Count} 张旧贴图暂未打开，仍保留在内存中等待重试。";
                return "贴图快照未能保存，请检查存储空间后重试。";
            }
            finally { exitCheckpointPending = false; }
        }
        if (startUpdater is not null)
        {
            // Arm the waiting helper only after the user accepted the restart and the pin
            // checkpoint succeeded. A failed handshake must leave the current app usable.
            exitCheckpointPending = true;
            try { await startUpdater(); }
            catch
            {
                exitInteractions?.Dispose(); exitInteractions = null;
                exiting = false; IsEnabled = true; checkpointTimer.Start();
                RestoreCancelledCapture(); UpdateOutputButtons(); UpdateImportButtons();
                throw;
            }
            finally { exitCheckpointPending = false; }
        }
        await FinishExitAsync(snapshotSaved: true);
        return null;
    }

    internal async Task DiscardFailedExitAsync(Func<bool>? confirm = null)
    {
        if (!exitSaveFailed || exiting || applyingSettings) return;
        checkpointTimer.Stop(); exiting = true; exitCheckpointPending = true; IsEnabled = false;
        FreezeExitInteractions();
        status.Text = "正在停止快照写入，完成后将询问是否放弃保存…";
        bool accepted = false;
        try
        {
            // Stop and drain the current snapshot generation before asking. Canceling the
            // dialog restores the policy; accepting must never issue another checkpoint.
            await pinSessions.ConfigureAsync(false, clearExisting: false);
            accepted = (confirm ?? (() => new DiscardSessionDialog { Owner = this }.ShowDialog() == true))();
            if (accepted)
            {
                exitCheckpointPending = false;
                await FinishExitAsync(snapshotSaved: false);
            }
        }
        finally
        {
            exitCheckpointPending = false;
            if (!accepted)
            {
                try { await pinSessions.ConfigureAsync(settings.RestorePins && !settings.SensitiveMode, clearExisting: false); }
                finally
                {
                    exitInteractions?.Dispose(); exitInteractions = null;
                    exiting = false; IsEnabled = true; checkpointTimer.Start();
                    RestoreCancelledCapture();
                    UpdateOutputButtons(); UpdateImportButtons();
                    status.Text = "已取消放弃保存，当前图片和贴图保留。可先另存图片，修复存储后重试退出。";
                }
            }
        }
    }

    private async Task FinishExitAsync(bool snapshotSaved)
    {
        exitCleanupPending = true;
        status.Text = "正在结束任务并完成本地存储清理，请稍候…";
        try
        {
        lifetime.Cancel(); overlay?.Close(); captureCopyNotice?.Close(); captureRestore = null;
        activeQuickEdit?.CancelSession();
        historyPage?.Close(); pinManagementPage?.Close(); advancedWindow?.Close();
        comparisonWindow?.Close();
        BugAttachmentWindow? activeAttachment=attachmentWindow;
        activeAttachment?.Close();
        DataExtensionsWindow? activeExtensions = extensionsWindow;
        activeExtensions?.Close();
        RecordingWindow? activeRecording = recordingWindow;
        if (activeRecording is not null)
        {
            activeRecording.Close();
            await activeRecording.CleanupTask;
        }
        ScrollCaptureWindow? activeScroll = scrollWindow;
        if (activeScroll is not null)
        {
            activeScroll.Close();
            await activeScroll.CleanupTask;
        }
        await Task.WhenAll(historyPage?.CleanupTask ?? Task.CompletedTask, advancedWindowCleanup, comparisonWindowCleanup,
            quickEditCleanup, activeAttachment?.CleanupTask ?? Task.CompletedTask,
            extensionsCleanup, activeExtensions?.CleanupTask ?? Task.CompletedTask);
        await Task.WhenAll(pendingOutputs.Values.Select(output => output.Task));
        if (persistenceEnabled)
        {
            bool clean = snapshotSaved;
            await SaveQuickAnnotationStyleAsync();
            try { await pinSessions.ConfigureAsync(false, clearExisting: false); }
            catch (Exception error) when (error is not OutOfMemoryException) { clean = false; diagnostics.Write(DiagnosticEventCode.PinSnapshotFailed, error); }
            try { await history.DrainAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException) { clean = false; diagnostics.Write(DiagnosticEventCode.HistoryWriteFailed, error); }
            finally { await history.DisposeAsync(); }
            if (clean) await Task.Run(() => File.Delete(Path.Combine(dataDirectory, "session.running")));
            diagnostics.Write(DiagnosticEventCode.ApplicationStopped);
        }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { diagnostics.Write(DiagnosticEventCode.HistoryCleanupFailed, error); }
        finally
        {
            unrestoredPins = []; exitInteractions?.Complete(); exitInteractions = null;
            exitCleanupPending = false; Close();
        }
    }
    private sealed record MonitorChoice(string Label, PixelRect Bounds);
}




