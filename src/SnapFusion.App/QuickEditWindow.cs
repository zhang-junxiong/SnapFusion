using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.App;

public enum InlineEditOutcomeKind { Cancelled, Advanced, Copied, Pinned, Saved, Workflow }

public sealed record InlineEditOutcome(InlineEditOutcomeKind Kind, BitmapSource? Composed, string Message, PixelPoint? Origin = null,
    BitmapSource? Original = null, AnnotationDocument? Document = null, Guid? SessionId = null);

/// <summary>Output services shared with the workbench so quick editing reuses the same snapshot rules.</summary>
public sealed class QuickEditServices
{
    internal Func<ScreenshotAiWorkspace>? AiWorkspace { get; init; }
    public required Func<BitmapSource, CancellationToken, Task> CopyAsync { get; init; }
    public required Func<BitmapSource, PixelPoint, CancellationToken, Task> PinAsync { get; init; }
    /// <summary>Returns null on success or an error message when the session must stay open.</summary>
    public required Func<BitmapSource, CancellationToken, Task<string?>> SaveAsync { get; init; }
    public Func<CancellationToken, Task<bool>>? ConfirmAdvancedAsync { get; init; }
    public Action? RestoreFocusAfterCopy { get; init; }
    public string? InitialAnnotationColor { get; init; }
    public double? InitialAnnotationWidth { get; init; }
    internal string? InitialPinnedTools { get; init; }
    internal Action<string>? RememberPinnedTools { get; init; }
    public Action<string>? RememberAnnotationColor { get; init; }
    public Action<double>? RememberAnnotationWidth { get; init; }
}

/// <summary>Tools available in the inline quick editor.</summary>
public enum InlineTool { Select, Rectangle, Ellipse, Arrow, Pen, Text, Mosaic, Range, Number, Highlighter }

internal readonly record struct QuickStartupStamp(long Qpc, long ThreadAllocatedBytes, int Gen0, int Gen1, int Gen2)
{
    public static QuickStartupStamp Capture() => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread(),
        GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
}

/// <summary>
/// Inline editing host shown right after the selection is released.
/// The frozen region stays on screen with a compact toolbar; copying, pinning and saving are explicit actions.
/// </summary>
public sealed partial class QuickEditWindow : Window
{
    private const double ToolbarWidth = 620;
    private const double ToolButtonSize = 32;
    private const double ToolbarGap = 8;
    private const double HandleSize = 9;
    private const double MinimumCrop = 4;
    private const string DefaultColor = "#EF4444";
    private const double DefaultThickness = 3;
    private const double MosaicThickness = 8;
    private const double DefaultFontSize = 24;
    private const string DefaultFontFamily = "Microsoft YaHei UI";
    private static readonly (string Name, string Color)[] Palette =
    [
        ("红", "#EF4444"), ("橙", "#F97316"), ("黄", "#EAB308"), ("绿", "#16A34A"),
        ("蓝", "#2563EB"), ("紫", "#9333EA"), ("黑", "#171717"), ("白", "#FFFFFF")
    ];

    private readonly QuickStartupStamp fieldsStarted = QuickStartupStamp.Capture();
    private QuickStartupStamp bodyEntered, bitmapReady, chromeReady, sourceEntered, sourceReturned,
        loadedEntered, loadedReturned, showEntered, showReturned, activated, handleReady, visibleReturned, focusReturned;
    private bool keyboardFocusSetOnLoaded, surfaceCloaked;
    private CaptureSession session;
    private QuickEditServices services;
    private BitmapSource sourceBitmap;
    private Guid? previewExcluded;
    private DispatcherTimer? previewStatusDelay;
    private AnnotationRenderService rendering;
    private readonly DisplayGeometryService geometry = new();
    private readonly Image preview = new() { Stretch = Stretch.Fill };
    private readonly Rectangle inputBridge = new() { IsHitTestVisible = true };
    private readonly Rectangle toolbarBackdrop = new() { IsHitTestVisible = false };
    private PixelPoint? toolbarPosition;
    private PixelRect? toolbarAnchorSelection;
    private bool toolbarGrowsUp;
    private readonly Grid commandRow = new();
    private readonly StackPanel primaryActions = new() { Orientation = Orientation.Horizontal };
    private readonly Thumb toolbarGrip = new() { Width = 16, Height = ToolButtonSize, Cursor = Cursors.SizeAll, Margin = new Thickness(0, 0, 4, 0) };
    private readonly Rectangle previewWait = new() { Fill = Brushes.DarkSlateGray, Visibility = Visibility.Collapsed };
    private readonly TextBlock previewWaitLabel = new()
    {
        Text = "正在生成遮挡预览\n复制 / 保存会等待完成", Foreground = Brushes.White,
        FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private readonly TextBlock previewStatus = new()
    {
        Text = "正在生成遮挡预览，复制 / 保存会等待完成。", FontSize = 12,
        TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0)
    };
    private readonly Rectangle outline = new() { Stroke = new SolidColorBrush(Color.FromRgb(45, 212, 191)), StrokeThickness = 1, Fill = null };
    private readonly GestureSurface gestureSurface = new() { IsHitTestVisible = false };
    private AnnotationObject? drawingPreview;
    private int resizeCorner = -1;
    private Point moveStartImage;
    internal AnnotationObject? GesturePreview => movingPreview ?? drawingPreview;
    private readonly Rectangle hoverBox = new()
    {
        Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1, StrokeDashArray = [2, 2], Fill = null,
        Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private Guid? hoverId;
    private readonly Rectangle selectionBox = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(45, 212, 191)), StrokeThickness = 1.5,
        StrokeDashArray = [3, 2], Fill = null, Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private readonly Rectangle cropBox = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(45, 212, 191)), StrokeThickness = 1.5,
        StrokeDashArray = [4, 3], Fill = null, Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private readonly Canvas imageLayer = new();
    private readonly RectangleGeometry imageClip = new();
    private readonly RangeDamageSurface rangeDamage = new() { IsHitTestVisible = false };
    private readonly FrozenRangePreview rangeExpansion = new();
    private readonly Rectangle[] cropHandles = new Rectangle[8];
    private readonly Rectangle[] selectionHandles = new Rectangle[4];
    private readonly TextBlock message = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private string StatusMessage
    {
        set
        {
            message.Text = value;
            message.Visibility = Visibility.Collapsed;
        }
    }
    private void ShowNotice(string value)
    {
        message.Text = value;
        message.Visibility = Visibility.Visible;
    }
    private readonly Button undoButton;
    private readonly Button redoButton;
    private readonly Button deleteButton;
    private readonly WrapPanel propertyStrip;
    private readonly Border propertyBand;
    private readonly TextBlock colorLabel = new() { Text = UiText.T("颜色"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
    private readonly StackPanel palettePanel = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<string, (Button Button, Border Ring)> colorSwatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button customColorButton;
    private readonly ComboBox thicknessBox;
    private readonly ComboBox fontSizeBox;
    private readonly ComboBox fontFamilyBox;
    private readonly TextBox colorBox = new()
    {
        // The template applies Padding twice (PART_ContentHost Margin and the
        // ScrollViewer's own Padding), so the old 6 px left only ~50 px of text area
        // for a 46 px #RRGGBB and the caret ran past the scroll viewport. 4 px keeps
        // the full value inside the text area while the field stays 84 px wide so
        // opening it never reflows the property strip.
        Width = 84, MinHeight = 28, Height = 28, Padding = new Thickness(4, 0, 4, 0), FontFamily = new FontFamily("Consolas"),
        Text = DefaultColor, MaxLength = 7, Margin = new Thickness(4, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock fontSizeLabel = new() { Text = UiText.T("字号"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
    private readonly TextBlock fontFamilyLabel = new() { Text = UiText.T("字体"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
    private readonly TextBlock rangeLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock thicknessLabel = new() { Text = UiText.T("线宽"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0) };
    private readonly Dictionary<InlineTool, Button> toolButtons = [];
    private readonly Border toolbar;
    private readonly double preferredToolbarWidth;
    private readonly List<Button> outputButtons = [];
    private readonly TaskCompletionSource<InlineEditOutcome> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private InlineEditOutcome? result;
    private nint handle;
    private uint dpi = 96;
    private double scale = 1;
    private PixelRect windowBounds;
    private PixelRect toolbarBounds;
    private PixelRect toolbarWorkArea;
    private Point dragStart;
    private readonly List<Point> stroke = [];
    private InlineTool tool = InlineTool.Select;
    private bool dragging;
    private TextBox? textEditor;
    private bool textEditing;
    private AnnotationObject? editingExisting;
    private Guid? selectedId;
    private AnnotationObject? movingOriginal;
    private AnnotationObject? movingPreview;
    private ImageCrop? pendingCrop;
    private ImageCrop? cropAtDragStart;
    private int pendingCropHandle = -1;
    private Point pendingCropStart;
    private bool cropDragPanning;
    private Vector cropResumeOffset;
    private bool suppressDeactivate;
    private bool suspended;
    private bool syncingStyle;
    private bool customColorOpen;
    private bool finished;
    private bool surfaceReleased;
    private bool started;
    private bool placing;
    private bool cancelAfterOutput;
    private bool textComposing;
    private Point textOrigin;
    private CancellationToken sessionToken;
    private CancellationTokenRegistration sessionCancellation;
    private CancellationTokenSource? outputCancellation;
    private Task outputTask = Task.CompletedTask;
    private Task previewTask = Task.CompletedTask;
    private Task retiredPreviewTasks = Task.CompletedTask;
    private DispatcherOperation? documentRenderOperation;
    private bool changingRangeBacking;
    private long previewGeneration;
    private string currentColor = DefaultColor;
    private double currentThickness = DefaultThickness;
    private double currentFontSize = DefaultFontSize;
    private string currentFontFamily = DefaultFontFamily;
    private double annotationWidth = DefaultThickness;
    private double mosaicWidth = MosaicThickness;
    private bool nativeBoundsInitialized;
    private bool toolStylesInitialized;
    internal int NativePlacementCount { get; private set; }
    internal int LayoutPassCount { get; private set; }
    internal bool LoadedLayoutReused { get; private set; }
    internal int SizeChangedLayoutPasses { get; private set; }
    internal int DpiChangedLayoutPasses { get; private set; }
    internal int DpiChangedLayoutSkipped { get; private set; }
    internal double SourceVisualScale { get; private set; }
    internal object? LoadedLayoutState { get; private set; }
    internal object StartupDiagnostics => new { fieldsStarted, bodyEntered, bitmapReady, chromeReady,
        sourceEntered, sourceReturned, loadedEntered, loadedReturned, showEntered, showReturned, activated,
        handleReady, visibleReturned, focusReturned, keyboardFocusSetOnLoaded };

    public QuickEditWindow(CaptureSession captureSession, QuickEditServices editServices)
    {
        bodyEntered = QuickStartupStamp.Capture();
        session = captureSession ?? throw new ArgumentNullException(nameof(captureSession));
        services = editServices ?? throw new ArgumentNullException(nameof(editServices));
        if (services.InitialAnnotationColor is { } initialColor && AnnotationDocument.IsValidColor(initialColor))
            colorBox.Text = currentColor = initialColor.ToUpperInvariant();
        ordinaryColor = currentColor;
        if (services.InitialAnnotationWidth is { } width && double.IsFinite(width) && width is >= 1 and <= 64)
            currentThickness = annotationWidth = width;
        sourceBitmap = ImageTransfer.ToBitmap(session.Region);
        rendering = new AnnotationRenderService(sourceBitmap);
        bitmapReady = QuickStartupStamp.Capture();
        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetBitmapScalingMode(previewWait, BitmapScalingMode.NearestNeighbor);

        Title = "SnapFusion · 快捷标注";
        WindowStyle = WindowStyle.None;
        // Commit pixels, clipping, borders and hit testing as one transparent frame.
        // A separately updated native window region can otherwise expose a different frame.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        UseLayoutRounding = true;

        var tools = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var gripVisual = new FrameworkElementFactory(typeof(Path));
        gripVisual.SetValue(Path.DataProperty, Geometry.Parse("M 3,7 A 1,1 0 1 1 3,9 A 1,1 0 1 1 3,7 M 9,7 A 1,1 0 1 1 9,9 A 1,1 0 1 1 9,7 M 3,15 A 1,1 0 1 1 3,17 A 1,1 0 1 1 3,15 M 9,15 A 1,1 0 1 1 9,17 A 1,1 0 1 1 9,15 M 3,23 A 1,1 0 1 1 3,25 A 1,1 0 1 1 3,23 M 9,23 A 1,1 0 1 1 9,25 A 1,1 0 1 1 9,23"));
        gripVisual.SetResourceReference(Shape.FillProperty, "MutedForegroundBrush");
        var gripBorder = new FrameworkElementFactory(typeof(Border));
        gripBorder.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        gripBorder.AppendChild(gripVisual);
        toolbarGrip.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = gripBorder };
        toolbarGrip.ToolTip = UiText.T("拖动工具栏，移开遮挡内容");
        AutomationProperties.SetName(toolbarGrip, UiText.T("移动快捷工具栏"));
        toolbarGrip.DragDelta += (_, args) =>
        {
            if (IsOutputPending || finished) return;
            toolbarPosition = new(toolbarBounds.X + (int)Math.Round(args.HorizontalChange * scale),
                (toolbarGrowsUp ? toolbarBounds.Bottom : toolbarBounds.Y) + (int)Math.Round(args.VerticalChange * scale));
            RefreshLayout();
        };
        tools.Children.Add(toolbarGrip);
        StackPanel AddGroup()
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal };
            var line = new Border { Width = 1, Height = 16, Margin = new Thickness(6, 0, 6, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
            group.Children.Add(line);
            tools.Children.Add(group);
            return group;
        }
        foreach (var (kind, name, icon) in DrawingTools)
        {
            var toolButton = ToolbarButton(UiText.T(name), icon, () => SelectTool(kind));
            if (kind == InlineTool.Select)
            {
                string help = UiText.T("移动（V）：拖动空白处移动选区，拖动标注移动对象");
                toolButton.ToolTip = help;
                AutomationProperties.SetHelpText(toolButton, help);
            }
            toolButtons[kind] = toolButton;
            tools.Children.Add(toolButton);
        }
        moreToolsButton = ToolbarButton(UiText.T("更多标注工具"), "settings", ToggleToolMenu);
        moreToolsButton.ToolTip = UiText.T("选择工具或固定到工具栏");
        tools.Children.Add(moreToolsButton);
        outputButtons.Add(moreToolsButton);
        LoadPinnedTools(services.InitialPinnedTools);
        var historyTools = AddGroup();
        var rangeButton = ToolbarButton(UiText.T("调整范围"), "crop", () => SelectTool(InlineTool.Range));
        toolButtons.Add(InlineTool.Range, rangeButton);
        historyTools.Children.Add(rangeButton);
        undoButton = ToolbarButton(UiText.T("撤销"), "undo", Undo);
        redoButton = ToolbarButton(UiText.T("重做"), "redo", Redo);
        historyTools.Children.Add(undoButton);
        historyTools.Children.Add(redoButton);
        deleteButton = ToolbarButton(UiText.T("删除对象"), "trash", () => DeleteSelected());
        deleteButton.ToolTip = UiText.T("删除选中的标注（Delete）");
        UiTheme.SetThemeBrush(deleteButton, Control.ForegroundProperty, "DangerBrush", Colors.Firebrick);
        var pinButton = ToolbarButton(UiText.T("贴图"), "pin", () => _ = PinAsync());
        var copyButton = ToolbarButton(UiText.T("复制"), "copy", () => _ = CopyAsync());
        UiTheme.SetThemeBrush(copyButton, Control.ForegroundProperty, "PrimaryBrush", Colors.DodgerBlue);
        var saveButton = ToolbarButton(UiText.T("保存…"), "save", () => _ = SaveAsync());
        var advancedButton = ToolbarButton(UiText.T("高级编辑"), "edit", () => _ = OpenAdvancedAsync());
        var closeButton = ToolbarButton(UiText.T("关闭"), "close", CancelSession);
        closeButton.ToolTip = UiText.T("放弃并关闭截图");
        var primaryDivider = new Border { Width = 1, Height = 16, Margin = new Thickness(6, 0, 6, 0) };
        primaryDivider.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        primaryActions.Children.Add(primaryDivider);
        foreach (var button in new[] { copyButton, pinButton, saveButton })
        {
            button.Width = 34;
            primaryActions.Children.Add(button);
        }
        outputButtons.AddRange([pinButton, copyButton, saveButton, advancedButton]);
        var utility = AddGroup();
        utility.Children.Add(advancedButton);
        var recognitionEntry = ToolbarButton(UiText.T("识别"), "scan", () => { CloseToolMenu(); EnterRecognition(); });
        recognitionEntry.Content = new TextBlock { Text = UiText.T("识别"), FontSize = 11 };
        recognitionEntry.ToolTip = UiText.T("从当前选区提取文字或识别二维码");
        utility.Children.Add(recognitionEntry); outputButtons.Add(recognitionEntry);
        pinButton.ToolTip = UiText.T("贴图（Ctrl+T）");
        copyButton.ToolTip = UiText.T("复制（Enter / Ctrl+C）");
        saveButton.ToolTip = UiText.T("保存（Ctrl+S）");
        undoButton.ToolTip = UiText.T("撤销（Ctrl+Z）");
        redoButton.ToolTip = UiText.T("重做（Ctrl+Y）");
        advancedButton.ToolTip = UiText.T("高级编辑 · 裁剪、旋转与更多工具");
        toolButtons[InlineTool.Range].ToolTip = UiText.T("调整选区（R）· 输入精确尺寸（Ctrl+R）· 保留冻结画面和标注");

        foreach (var (name, color) in Palette)
        {
            var ring = new Border
            {
                Width = 21, Height = 21, CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1), Padding = new Thickness(2),
                Child = new Border
                {
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color))
                }
            };
            ((Border)ring.Child).SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
            var swatch = ToolbarButton($"颜色 {name} {color}", "palette", () => ApplyColor(color));
            swatch.Content = ring;
            swatch.Width = 24;
            swatch.Height = 26;
            swatch.ToolTip = $"{name}（{color}）";
            colorSwatches[color] = (swatch, ring);
            palettePanel.Children.Add(swatch);
        }
        UpdateColorSwatches();
        customColorButton = ToolbarButton(UiText.T("自定义颜色"), "palette", () =>
        {
            SetCustomColorOpen(!customColorOpen);
            if (customColorOpen) { colorBox.Focus(); colorBox.SelectAll(); }
        });
        customColorButton.Width = 28;
        customColorButton.Height = 28;
        customColorButton.Margin = new Thickness(6, 0, 1, 0);
        customColorButton.ToolTip = UiText.T("自定义颜色（十六进制）");
        thicknessBox = NumberCombo([1, 2, 3, 4, 6, 8, 12, 16, 24, 32], currentThickness, 62);
        AutomationProperties.SetName(thicknessBox, UiText.T("线宽"));
        fontSizeBox = NumberCombo([12, 14, 16, 18, 20, 24, 28, 32, 40, 48, 64, 96], currentFontSize, 62);
        AutomationProperties.SetName(fontSizeBox, UiText.T("字号"));
        fontFamilyBox = PropertyCombo(150);
        foreach (var family in new[] { DefaultFontFamily, "Segoe UI", "Arial", "Consolas", "SimSun" }) fontFamilyBox.Items.Add(family);
        fontFamilyBox.Text = currentFontFamily;
        AutomationProperties.SetName(fontFamilyBox, UiText.T("字体"));
        EnsureEditableCombo(thicknessBox);
        EnsureEditableCombo(fontSizeBox);
        EnsureEditableCombo(fontFamilyBox);
        propertyStrip = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        propertyStrip.Children.Add(colorLabel);
        propertyStrip.Children.Add(palettePanel);
        AutomationProperties.SetName(colorBox, UiText.T("颜色值"));
        colorBox.ToolTip = "输入 #RRGGBB，Enter 应用，Esc 取消";
        propertyStrip.Children.Add(thicknessLabel);
        propertyStrip.Children.Add(thicknessBox);
        propertyStrip.Children.Add(fontSizeLabel);
        propertyStrip.Children.Add(fontSizeBox);
        propertyStrip.Children.Add(fontFamilyLabel);
        propertyStrip.Children.Add(fontFamilyBox);
        var customColorControls = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        customColorControls.Children.Add(customColorButton);
        customColorControls.Children.Add(colorBox);
        propertyStrip.Children.Add(customColorControls);
        propertyStrip.Children.Add(deleteButton);

        commandRow.ColumnDefinitions.Add(new ColumnDefinition());
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        commandRow.Children.Add(tools);
        Grid.SetColumn(primaryActions, 1);
        commandRow.Children.Add(primaryActions);
        var toolPanel = new StackPanel();
        toolPanel.Children.Add(toolMenu);
        recognitionToolPanel = toolPanel; recognitionMainTools = commandRow;
        propertyBand = new Border
        {
            Child = propertyStrip, Margin = new Thickness(3, 4, 3, 0), Padding = new Thickness(1, 4, 1, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        propertyBand.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        toolPanel.Children.Add(propertyBand);
        toolPanel.Children.Add(message);
        toolPanel.Children.Add(previewStatus);
        AutomationProperties.SetName(previewStatus, "预览生成状态");
        AutomationProperties.SetName(previewWaitLabel, "预览保护占位提示");
        UiTheme.SetThemeBrush(previewStatus, TextBlock.ForegroundProperty, "ForegroundBrush", Colors.White);
        var generalWarnings = session.Source.Warnings.Where(item => item.Code is
            CaptureWarningCode.ColorFidelityLimited or CaptureWarningCode.ProtectedContentMayBeMissing).ToArray();
        if (generalWarnings.Length > 0)
        {
            string description = string.Join(" ", generalWarnings.Select(item => item.Message));
            var details = new TextBlock
            {
                Text = description, Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0)
            };
            UiTheme.SetThemeBrush(details, TextBlock.ForegroundProperty, "MutedForegroundBrush", Colors.Gray);
            var captureInfo = ToolbarButton(UiText.T("截图说明"), "info", () =>
            {
                details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                RefreshLayout();
            });
            captureInfo.ToolTip = description;
            AutomationProperties.SetHelpText(captureInfo, description);
            utility.Children.Add(captureInfo);
            toolPanel.Children.Add(details);
        }
        utility.Children.Add(closeButton);
        preferredToolbarWidth = ToolbarWidth + 44 + 3 * (ToolButtonSize + 2) - (generalWarnings.Length > 0 ? 0 : ToolButtonSize + 2);
        string warnings = string.Join(" ", session.Source.Warnings.Where(item => item.Code is not
            (CaptureWarningCode.ColorFidelityLimited or CaptureWarningCode.ProtectedContentMayBeMissing)).Select(item => item.Message));
        if (warnings.Length > 0)
        {
            var warning = new TextBlock { Text = warnings, TextWrapping = TextWrapping.Wrap,
                FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            UiTheme.SetThemeBrush(warning, TextBlock.ForegroundProperty, "WarningBrush", Color.FromRgb(180, 83, 9));
            AutomationProperties.SetName(warning, UiText.T("截图限制提示"));
            toolPanel.Children.Add(warning);
        }
        var toolbarContent = new DockPanel();
        DockPanel.SetDock(commandRow, Dock.Top);
        toolbarContent.Children.Add(commandRow);
        toolbarContent.Children.Add(new ScrollViewer { Content = toolPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        toolbar = new Border
        {
            Child = toolbarContent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(7, 5, 7, 5), Width = preferredToolbarWidth
        };
        UiTheme.SetThemeBrush(toolbar, Border.BackgroundProperty, "SurfaceBrush", Color.FromRgb(38, 40, 47));
        UiTheme.SetThemeBrush(toolbar, Border.BorderBrushProperty, "BorderStrongBrush", Color.FromRgb(71, 85, 105));
        UiTheme.SetThemeBrush(message, TextBlock.ForegroundProperty, "ForegroundBrush", Colors.White);
        foreach (var label in new[] { colorLabel, thicknessLabel, fontSizeLabel, fontFamilyLabel, rangeLabel })
            UiTheme.SetThemeBrush(label, TextBlock.ForegroundProperty, "MutedForegroundBrush", Colors.LightGray);
        message.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = message });

        for (int index = 0; index < cropHandles.Length; index++)
        {
            var handle = new Rectangle
            {
                Width = HandleSize, Height = HandleSize, Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(45, 212, 191)), StrokeThickness = 1.5,
                Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };
            cropHandles[index] = handle;
        }
        for (int index = 0; index < selectionHandles.Length; index++)
            selectionHandles[index] = new Rectangle
            {
                Width = 6, Height = 6, Fill = Brushes.White,
                Stroke = outline.Stroke, StrokeThickness = 1,
                Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };

        var root = new Canvas();
        UiTheme.SetThemeBrush(inputBridge, Shape.FillProperty, "SurfaceBrush", Color.FromRgb(38, 40, 47));
        imageLayer.Clip = imageClip;
        root.Children.Add(rangeDamage);
        root.Children.Add(imageLayer);
        root.Children.Add(inputBridge);
        imageLayer.Children.Add(rangeExpansion);
        imageLayer.Children.Add(preview);
        imageLayer.Children.Add(previewWait);
        imageLayer.Children.Add(previewWaitLabel);
        imageLayer.Children.Add(outline);
        imageLayer.Children.Add(gestureSurface);
        imageLayer.Children.Add(hoverBox);
        imageLayer.Children.Add(selectionBox);
        root.Children.Add(cropBox);
        foreach (var cropHandle in cropHandles) root.Children.Add(cropHandle);
        foreach (var selectionHandle in selectionHandles) root.Children.Add(selectionHandle);
        UiTheme.SetThemeBrush(toolbarBackdrop, Shape.FillProperty, "SurfaceBrush", Color.FromRgb(38, 40, 47));
        root.Children.Add(toolbarBackdrop);
        root.Children.Add(toolbar);
        Content = root;

        SourceInitialized += (_, _) =>
        {
            sourceEntered = QuickStartupStamp.Capture();
            handle = new WindowInteropHelper(this).Handle;
            // This transient surface replaces the frozen selection immediately.
            // A compositor opening transition only delays its first usable frame.
            int disableTransitions = 1;
            _ = DwmSetWindowAttribute(handle, 3, ref disableTransitions, sizeof(int));
            HwndSource.FromHwnd(handle)?.AddHook(WindowHook);
            // Use the HWND's actual DPI for its first measure and native placement.
            dpi = geometry.GetDpiForWindow(handle);
            scale = dpi / 96d;
            SourceVisualScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            RefreshLayout();
            sourceReturned = QuickStartupStamp.Capture();
        };
        toolbar.SizeChanged += (_, args) =>
        {
            if (!placing && !finished &&
                (ArrangedPixels(args.NewSize.Width, scale) != toolbarBounds.Width ||
                 ArrangedPixels(args.NewSize.Height, scale) != toolbarBounds.Height))
            {
                SizeChangedLayoutPasses++;
                RefreshLayout();
            }
        };
        Loaded += (_, _) =>
        {
            if (finished) return;
            loadedEntered = QuickStartupStamp.Capture();
            uint actualDpi = geometry.GetDpiForWindow(handle);
            LoadedLayoutState = new { actualDpi, dpi, visualScale = VisualTreeHelper.GetDpi(this).DpiScaleX,
                toolbar.ActualWidth, toolbar.ActualHeight, toolbar.DesiredSize, toolbarBounds,
                toolbar.IsMeasureValid, toolbar.IsArrangeValid, nativeBoundsMatch = NativeBoundsMatch() };
            // SourceInitialized already measured and placed this surface. Avoid repeating
            // display enumeration and a complete toolbar measure for an unchanged layout.
            // Native bounds and actual toolbar size also catch changes made by WPF on Show.
            LoadedLayoutReused = actualDpi == dpi && NativeBoundsMatch() &&
                ArrangedPixels(toolbar.ActualWidth, scale) == toolbarBounds.Width &&
                ArrangedPixels(toolbar.ActualHeight, scale) == toolbarBounds.Height;
            dpi = actualDpi;
            scale = actualDpi / 96d;
            if (!LoadedLayoutReused) RefreshLayout();
            keyboardFocusSetOnLoaded = started && IsVisible && ReferenceEquals(Keyboard.Focus(this), this);
            loadedReturned = QuickStartupStamp.Capture();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (finished) return;
            uint actualDpi = geometry.GetDpiForWindow(handle);
            // SourceInitialized may have already placed and measured at this DPI
            // before WPF dispatches its initial DPI notification. Do not invalidate
            // a complete layout again; genuine DPI/size/bounds changes still reflow.
            if (actualDpi == dpi && VisualTreeHelper.GetDpi(this).DpiScaleX == scale &&
                NativeBoundsMatch() && toolbar.IsMeasureValid && toolbar.IsArrangeValid &&
                ArrangedPixels(toolbar.ActualWidth, scale) == toolbarBounds.Width &&
                ArrangedPixels(toolbar.ActualHeight, scale) == toolbarBounds.Height)
            {
                DpiChangedLayoutSkipped++;
                return;
            }
            dpi = actualDpi; scale = dpi / 96d;
            DpiChangedLayoutPasses++;
            RefreshLayout();
        }));
        Activated += (_, _) =>
        {
            activated = QuickStartupStamp.Capture();
            if (suspended)
            {
                suspended = false;
                Topmost = true;
            }
        };
        Deactivated += (_, _) => HandleDeactivation();
        Closing += (_, e) =>
        {
            if (!finished && IsOutputPending) { e.Cancel = true; CancelSession(); }
        };
        Closed += (_, _) => ReleaseSurface();
        PreviewMouseLeftButtonDown += OnMouseDown;
        PreviewMouseMove += OnMouseMove;
        MouseLeave += (_, _) => SetHover(null);
        PreviewMouseLeftButtonUp += OnMouseUp;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key == Key.Space && cropDragPanning && pendingCrop is not null && pendingCropHandle >= 0)
            {
                SetRangePan(false, Mouse.GetPosition(this));
                e.Handled = true;
            }
        };
        LostMouseCapture += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, this) && readDragging) EndRecognitionDrag();
            if (ReferenceEquals(args.OriginalSource, this) && (dragging || pendingCrop is not null)) CancelGesture();
        };
        colorBox.LostKeyboardFocus += (_, _) => ApplyColor(colorBox.Text);
        WirePropertyCombo(thicknessBox, ApplyThickness);
        WirePropertyCombo(fontSizeBox, ApplyFontSize);
        WirePropertyCombo(fontFamilyBox, ApplyFontFamily);
        session.Document.Changed += OnDocumentChanged;
        // Initialize context visibility before the first HWND measure. Otherwise every font,
        // range and object control is measured once, then removed and measured again on Loaded.
        RenderPreview();
        SelectTool(InlineTool.Select);
        chromeReady = QuickStartupStamp.Capture();
    }

    internal bool PreparedBeforeSelection { get; private set; }

    internal bool CanBindPlaceholder(CaptureFrame frame, string? color, double? width, string? pinnedTools) =>
        PreparedBeforeSelection && !started && !finished && !IsVisible &&
        session.Source.Origin == frame.Origin && session.Source.Warnings.SequenceEqual(frame.Warnings) &&
        services.InitialAnnotationColor == color && services.InitialAnnotationWidth == width &&
        services.InitialPinnedTools == pinnedTools;

    internal void PrepareNativeSurface()
    {
        Dispatcher.VerifyAccess();
        if (started || finished) throw new InvalidOperationException("Only an unused quick editor can be prepared.");
        nint preparedHandle = new WindowInteropHelper(this).EnsureHandle();
        Visibility = Visibility.Hidden;
        // Realize and measure the controls while the native window is still hidden.
        // EnsureHandle alone leaves WPF's visual attachment until Show.
        if (HwndSource.FromHwnd(preparedHandle) is { } source) source.RootVisual = this;
        UpdateLayout();
        // Allow DWM to allocate the native layer while the WPF visual is still
        // hidden. If cloaking is unavailable keep the ordinary hidden-HWND path.
        const uint showWithoutActivation = 0x0040 | 0x0010 | 0x0004 | 0x0002 | 0x0001;
        int cloak = 1;
        if (DwmSetWindowAttribute(preparedHandle, DwmCloak, ref cloak, sizeof(int)) == 0)
        {
            surfaceCloaked = SetWindowPos(preparedHandle, 0, 0, 0, 0, 0, showWithoutActivation);
            if (!surfaceCloaked)
            {
                cloak = 0;
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(preparedHandle, DwmCloak, ref cloak, sizeof(int)));
            }
        }
        PreparedBeforeSelection = true;
    }

    internal void BindPreparedSession(CaptureSession selectedSession, QuickEditServices selectedServices)
    {
        Dispatcher.VerifyAccess();
        if (!PreparedBeforeSelection || started || finished || IsVisible)
            throw new InvalidOperationException("The prepared editor has already been used.");
        ArgumentNullException.ThrowIfNull(selectedSession);
        ArgumentNullException.ThrowIfNull(selectedServices);
        var selectedBitmap = ImageTransfer.ToBitmap(selectedSession.Region);
        var selectedRendering = new AnnotationRenderService(selectedBitmap);
        session.Document.Changed -= OnDocumentChanged;
        rendering.CancelPreview();
        session.Close();
        bool freshSelection = session.Revision == 0 && selectedSession.Revision == 0 && tool == InlineTool.Select &&
            !IsPreviewPending && documentRenderOperation is null;
        if (services.InitialPinnedTools != selectedServices.InitialPinnedTools)
            LoadPinnedTools(selectedServices.InitialPinnedTools);
        session = selectedSession; services = selectedServices;
        sourceBitmap = selectedBitmap; rendering = selectedRendering;
        session.Document.Changed += OnDocumentChanged;
        if (freshSelection)
        {
            // The hidden shell already measured the default controls. Bind only the
            // actual region and lay it out once, without entering the annotation path.
            preview.Source = sourceBitmap;
            RefreshLayout();
        }
        else Render();
    }

    public Task<InlineEditOutcome> RunAsync(CancellationToken cancellationToken = default)
    {
        if (started) return completion.Task;
        started = true;
        sessionToken = cancellationToken;
        if (cancellationToken.IsCancellationRequested)
        {
            Finish(InlineEditOutcomeKind.Cancelled, "已取消截图，未产生输出。");
            return completion.Task;
        }
        sessionCancellation = cancellationToken.Register(() =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(CancelSession));
        });
        showEntered = QuickStartupStamp.Capture();
        try
        {
            // Initialize placement and visual clipping while the HWND is hidden.
            // The selection flow may have prepared this hidden HWND already. Show
            // only attaches the selected pixels after the final bounds are installed.
            new WindowInteropHelper(this).EnsureHandle();
            handleReady = QuickStartupStamp.Capture();
            PresentationTiming.Begin(this);
            Show();
            visibleReturned = QuickStartupStamp.Capture();
            if (surfaceCloaked)
            {
                int cloak = 0;
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(handle, DwmCloak, ref cloak, sizeof(int)));
                surfaceCloaked = false;
                if (!IsActive) Activate();
            }
            if (PreparedBeforeSelection && !finished)
                keyboardFocusSetOnLoaded = ReferenceEquals(Keyboard.Focus(this), this);
            focusReturned = QuickStartupStamp.Capture();
        }
        catch
        {
            finished = true;
            result = new(InlineEditOutcomeKind.Cancelled, null, "快捷编辑窗口无法显示，未产生输出。");
            try { Close(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // SourceInitialized can fail while WPF is still constructing the
                // surface. Dispose that partially constructed HWND if Close cannot.
                if (handle != 0) HwndSource.FromHwnd(handle)?.Dispose();
            }
            finally { ReleaseSurface(); }
            throw;
        }
        showReturned = QuickStartupStamp.Capture();
        return completion.Task;
    }

    private void ReleaseSurface()
    {
        if (surfaceReleased) return;
        surfaceReleased = true;
        ExitRecognition(false);
        session.Document.Changed -= OnDocumentChanged;
        documentRenderOperation?.Abort();
        documentRenderOperation = null;
        previewStatusDelay?.Stop();
        sessionCancellation.Dispose();
        ++previewGeneration;
        rendering.CancelPreview();
        if (handle != 0 && HwndSource.FromHwnd(handle) is { IsDisposed: false } source) source.RemoveHook(WindowHook);
        rangeExpansion.ClearRange();
        session.Close();
        completion.TrySetResult(result ?? new InlineEditOutcome(InlineEditOutcomeKind.Cancelled, null, "已取消截图，未产生输出。"));
    }

    public Task CleanupTask => Task.WhenAll(outputTask, previewTask, retiredPreviewTasks, recognitionCleanup);
    internal Task PreviewReady => previewTask;
    internal bool IsPreviewPending => previewWait.Visibility == Visibility.Visible;

    internal bool IsOutputPending => outputCancellation is not null;

    internal bool CanResumeEditing => suspended && !finished;

    internal void ResumeEditing()
    {
        if (!CanResumeEditing || !Activate()) return;
        suspended = false;
        Topmost = true;
    }

    internal void HandleDeactivation()
    {
        if (!started || finished || suppressDeactivate || suspended) return;
        if (!recognitionOpen && !IsOutputPending && !textEditing && !session.Document.HasEdits && !session.Document.CanRedo &&
            session.OutputBounds == session.InitialSelection)
        {
            CancelSession();
            return;
        }

        suspended = true;
        Topmost = false;
        CancelGesture();
    }

    public void CancelSession()
    {
        if (finished) return;
        if (IsOutputPending)
        {
            cancelAfterOutput = true;
            outputCancellation!.Cancel();
            ShowNotice("正在取消输出并等待清理…");
            return;
        }
        CancelGesture();
        CancelText();
        Finish(InlineEditOutcomeKind.Cancelled, "已取消截图，未产生输出。");
    }

    internal CaptureSession Session => session;

    internal PixelRect WindowBounds => windowBounds;
    internal PixelRect ToolbarBounds => toolbarBounds;
    private PixelRect VisibleRange => pendingCrop is { } pending ? GlobalRange(pending) : session.OutputBounds;
    internal bool IsToolbarWidthConstrained => toolbar.Width + 0.5 < preferredToolbarWidth;

    // Protect the short adjacent image-to-toolbar corridor, not the entire desktop.
    // Deliberately moving the bar far away leaves normal app switching available.
    internal PixelRect InputBridgeBounds
    {
        get
        {
            if (pendingCrop is not null) return default; // Pointer capture already owns the drag.
            var image = VisibleRange;
            int left = Math.Max(image.X, toolbarBounds.X), right = Math.Min(image.Right, toolbarBounds.Right);
            int top = toolbarBounds.Y >= image.Bottom ? image.Bottom : toolbarBounds.Bottom;
            int bottom = toolbarBounds.Y >= image.Bottom ? toolbarBounds.Y : image.Y;
            double maxGap = Math.Ceiling(16 * scale);
            if (right > left && bottom > top && bottom - top <= maxGap)
                return new(left, top, right - left, bottom - top);
            top = Math.Max(image.Y, toolbarBounds.Y);
            bottom = Math.Min(image.Bottom, toolbarBounds.Bottom);
            left = toolbarBounds.X >= image.Right ? image.Right : toolbarBounds.Right;
            right = toolbarBounds.X >= image.Right ? toolbarBounds.X : image.X;
            if (bottom > top && right > left && right - left <= maxGap)
                return new(left, top, right - left, bottom - top);
            return new(0, 0, 0, 0);
        }
    }

    internal double Scale => scale;

    /// <summary>Exported pixels honour the current range; the frozen region is never re-captured.</summary>
    internal BitmapSource Compose() => new AnnotationRenderer(sourceBitmap).Render(session.Document);

    /// <summary>Preview of the whole frozen region, independent of the export range.</summary>
    internal BitmapSource PreviewSource() => new AnnotationRenderer(sourceBitmap).RenderSource(session.Document, movingPreview, movingOriginal?.Id);

    internal AnnotationObject? Selected => selectedId is null ? null : session.Document.Items.FirstOrDefault(x => x.Id == selectedId);

    private Button ToolbarButton(string text, string icon, Action action)
    {
        var button = new Button
        {
            Width = ToolButtonSize, Height = ToolButtonSize, Padding = new Thickness(0), Margin = new Thickness(1, 0, 1, 0),
            ToolTip = text, Style = UiTheme.Style("QuickToolbarButton"), Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent
        };
        var glyph = new Path { Data = UiTheme.GeometryFor(icon), Width = 17, Height = 17, Stretch = Stretch.Uniform };
        glyph.SetBinding(Shape.FillProperty, new Binding(nameof(Foreground)) { Source = button });
        UiTheme.SetThemeBrush(button, Control.ForegroundProperty, "ForegroundBrush", Colors.White);
        button.Content = glyph;
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        ToolTipService.SetInitialShowDelay(button, 350);
        return button;
    }

    private void SelectTool(InlineTool kind)
    {
        if (IsOutputPending || finished) return;
        CancelGesture();
        if (textEditor is { } activeText) CommitText(activeText);
        InlineTool previousTool = tool;
        tool = kind;
        CloseToolMenu();
        if (previousTool != kind) customColorOpen = false;
        Cursor = kind == InlineTool.Select ? Cursors.Arrow : Cursors.Cross;
        stroke.Clear();
        movingOriginal = null;
        movingPreview = null;
        pendingCrop = null;
        pendingCropHandle = -1;
        if (kind == InlineTool.Select && previousTool == InlineTool.Highlighter) selectedHighlightStyle = true;
        if (kind != InlineTool.Select) selectedId = null;
        if (kind != InlineTool.Select)
        {
            if (kind == InlineTool.Highlighter || previousTool == InlineTool.Highlighter || selectedHighlightStyle)
            {
                currentColor = kind == InlineTool.Highlighter ? highlighterColor : ordinaryColor;
                colorBox.Text = currentColor;
                UpdateColorSwatches();
            }
            selectedHighlightStyle = false;
            currentThickness = kind switch
            {
                InlineTool.Mosaic => mosaicWidth,
                InlineTool.Highlighter => highlighterWidth,
                _ => annotationWidth
            };
            SetThicknessControl(currentThickness);
        }
        foreach (var (candidate, button) in toolButtons)
        {
            AutomationProperties.SetItemStatus(button, candidate == kind ? "已选择" : string.Empty);
            if (toolStylesInitialized && (previousTool == kind || (candidate != previousTool && candidate != kind))) continue;
            if (candidate == kind)
            {
                UiTheme.SetThemeBrush(button, Control.BackgroundProperty, "SelectionBrush", Color.FromRgb(41, 62, 93));
                UiTheme.SetThemeBrush(button, Control.BorderBrushProperty, "PrimaryBrush", Colors.DodgerBlue);
                UiTheme.SetThemeBrush(button, Control.ForegroundProperty, "PrimaryBrush", Colors.LightSkyBlue);
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.BorderBrush = Brushes.Transparent;
                UiTheme.SetThemeBrush(button, Control.ForegroundProperty, "ForegroundBrush", Colors.White);
            }
        }
        toolStylesInitialized = true;
        StatusMessage = kind switch
        {
            InlineTool.Select => "移动：拖动空白处移动选区，拖动标注移动对象，拖动边框控制点调整大小。",
            InlineTool.Ellipse => "椭圆工具：在选区内拖动即可画出椭圆。",
            InlineTool.Arrow => "箭头工具：从起点拖到终点画出箭头。",
            InlineTool.Pen => "画笔工具：在选区内自由绘制。",
            InlineTool.Highlighter => "荧光笔：拖过需要强调的内容，底下的文字仍然可见。",
            InlineTool.Number => "连续编号：点击放置下一个编号，Ctrl+Z 撤销。",
            InlineTool.Text => "文字工具：在选区内点击即可直接输入文字。",
            InlineTool.Mosaic => "马赛克工具：拖动选择要遮挡的区域。",
            InlineTool.Range => "调整范围：拖动边缘、角点或内部，可在冻结屏幕内扩大或移动范围。",
            _ => "矩形工具：在选区内拖动即可画出矩形。"
        };
        // CancelGesture and CommitText render only when they actually change the image.
        RefreshEditorControls();
    }

    /// <summary>Re-measures the toolbar and re-places the window when the contextual property row changes size.</summary>
    private void RefreshLayout()
    {
        // Native placement can synchronously raise Loaded/DPI/size notifications.
        // The outer pass owns the complete placement/layout/region transaction.
        if (handle == 0 || placing) return;
        LayoutPassCount++;
        Place();
        LayoutContent();
    }

    private bool NativeBoundsMatch() => nativeBoundsInitialized && GetWindowRect(handle, out var actual) &&
        actual.Left == windowBounds.X && actual.Top == windowBounds.Y &&
        actual.Right == windowBounds.Right && actual.Bottom == windowBounds.Bottom;

    // UseLayoutRounding has already aligned arranged sizes to device pixels. Applying
    // Ceiling again turns floating-point round-off above an integer into a false resize.
    private static int ArrangedPixels(double dips, double dpiScale) => (int)Math.Round(dips * dpiScale);

    private void Place()
    {
        if (handle == 0 || placing) return;
        placing = true;
        try
        {
            PixelRect proposed = VisibleRange;
            if (pendingCrop is null || toolbarBounds.IsEmpty)
            {
                var monitor = geometry.GetDisplays().MaxBy(display =>
                {
                    var intersection = proposed.Intersect(display.Bounds);
                    return (long)intersection.Width * intersection.Height;
                })!;
                toolbarWorkArea = monitor.WorkingArea;
                int margin = Math.Min((int)Math.Round(8 * scale), Math.Min(monitor.WorkingArea.Width, monitor.WorkingArea.Height) / 4);
                toolbar.Width = Math.Max(1, Math.Min(preferredToolbarWidth, (monitor.WorkingArea.Width - margin * 2) / scale));
                rangeLabel.MaxWidth = Math.Max(1, toolbar.Width - 36);
                toolbar.MaxHeight = Math.Max(1, (monitor.WorkingArea.Height - margin * 2) / scale);
                toolbar.Measure(new Size(toolbar.Width, toolbar.MaxHeight));
                toolbarBounds = CalculateToolbarBounds(proposed, toolbarWorkArea,
                    (int)Math.Ceiling(toolbar.Width * scale), (int)Math.Ceiling(toolbar.DesiredSize.Height * scale),
                    (int)Math.Round(ToolbarGap * scale), margin, toolbarAnchorSelection == proposed && toolbarGrowsUp);
                if (toolbarPosition is { } position)
                {
                    toolbarBounds = new PixelRect(position.X, toolbarGrowsUp ? position.Y - toolbarBounds.Height : position.Y,
                        toolbarBounds.Width, toolbarBounds.Height).ClampInside(ToolbarAvailableArea(toolbarWorkArea, margin));
                    toolbarPosition = new(toolbarBounds.X, toolbarGrowsUp ? toolbarBounds.Bottom : toolbarBounds.Y);
                }
                else
                {
                    toolbarGrowsUp = toolbarBounds.Bottom <= proposed.Y;
                    toolbarAnchorSelection = proposed;
                }
                DockPanel.SetDock(commandRow, toolbarGrowsUp ? Dock.Bottom : Dock.Top);
                primaryActions.VerticalAlignment = toolbarGrowsUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            }
            if (!nativeBoundsInitialized || !windowBounds.Contains(session.Source.Bounds))
            {
                // Choose the coordinate space before Show and keep it for the edit session.
                // Range and toolbar changes are composed inside this stationary surface.
                var desktop = geometry.GetVirtualBounds();
                var source = session.Source.Bounds;
                windowBounds = PixelRect.FromEdges(Math.Min(desktop.X, source.X), Math.Min(desktop.Y, source.Y),
                    Math.Max(desktop.Right, source.Right), Math.Max(desktop.Bottom, source.Bottom));
            }
            if (!NativeBoundsMatch())
            {
                if (!SetWindowPos(handle, Topmost ? new nint(-1) : 0, windowBounds.X, windowBounds.Y, windowBounds.Width,
                        windowBounds.Height, Topmost ? 0x0010u : 0x0014u))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法定位快捷编辑窗口。");
                nativeBoundsInitialized = true;
                NativePlacementCount++;
            }
        }
        finally { placing = false; }
    }

    private void LayoutContent()
    {
        imageLayer.Width = windowBounds.Width / scale;
        imageLayer.Height = windowBounds.Height / scale;
        PixelRect selection = session.Selection;
        double left = (selection.X - windowBounds.X) / scale;
        double top = (selection.Y - windowBounds.Y) / scale;
        double width = selection.Width / scale;
        double height = selection.Height / scale;
        Canvas.SetLeft(preview, left);
        Canvas.SetTop(preview, top);
        preview.Width = width;
        preview.Height = height;
        Canvas.SetLeft(previewWait, left);
        Canvas.SetTop(previewWait, top);
        previewWait.Width = width;
        previewWait.Height = height;
        Canvas.SetLeft(outline, left);
        Canvas.SetTop(outline, top);
        outline.Width = width;
        outline.Height = height;
        LayoutRecognitionOverlay();
        Canvas.SetLeft(toolbar, (toolbarBounds.X - windowBounds.X) / scale);
        Canvas.SetTop(toolbar, (toolbarBounds.Y - windowBounds.Y) / scale);
        Canvas.SetLeft(toolbarBackdrop, Canvas.GetLeft(toolbar));
        Canvas.SetTop(toolbarBackdrop, Canvas.GetTop(toolbar));
        // ToolbarBounds already rounds out to physical pixels. Extending the backdrop by
        // another pixel intercepts desktop clicks below (or to the right of) an upper bar.
        toolbarBackdrop.Width = toolbarBounds.Width / scale;
        toolbarBackdrop.Height = toolbarBounds.Height / scale;
        UpdateGestureVisual();
        UpdateSelectionVisuals();
        UpdateCropVisuals();
    }

    private void SetPreviewPending(bool pending, DrawingGroup? protectedLayers = null)
    {
        // Retain the whole-screen cover only as a fail-closed fallback. A normal
        // pending composition contains opaque patches exactly over the new masks.
        if (protectedLayers is not null)
        {
            var brush = new DrawingBrush(protectedLayers) { Stretch = Stretch.Fill };
            brush.Freeze();
            previewWait.Fill = brush;
        }
        else previewWait.Fill = Brushes.DarkSlateGray;
        previewWait.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        if (!pending || protectedLayers is null)
        {
            previewStatusDelay?.Stop();
            previewStatus.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (previewStatus.Visibility != Visibility.Visible)
        {
            // A transient status row would resize the native toolbar twice on every stroke.
            if (previewStatusDelay is null)
            {
                previewStatusDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                previewStatusDelay.Tick += (_, _) =>
                {
                    previewStatusDelay.Stop();
                    if (finished || !IsPreviewPending || IsOutputPending) return;
                    previewStatus.Visibility = Visibility.Visible;
                    RefreshLayout();
                };
            }
            previewStatusDelay.Start();
        }
        if (pending)
        {
            previewWaitLabel.Text = "正在生成遮挡预览\n复制 / 保存会等待完成";
            previewStatus.Text = "正在生成遮挡预览，复制 / 保存会等待完成。";
        }
        previewWaitLabel.Visibility = pending && protectedLayers is null && imageClip.Rect.Width >= 240 && imageClip.Rect.Height >= 70
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Render()
    {
        RenderPreview();
        RefreshEditorControls();
    }

    private void RenderPreview(bool documentChanged = false)
    {
        Guid? excluded = dragging && movingOriginal is { Kind: not (AnnotationKind.Mosaic or AnnotationKind.Blur) }
            ? movingOriginal.Id : null;
        bool alreadyRendered = documentRenderOperation is not null && !documentChanged && excluded == previewExcluded;
        documentRenderOperation?.Abort();
        documentRenderOperation = null;
        if (alreadyRendered) return;

        previewExcluded = excluded;
        long generation = ++previewGeneration;
        rendering.CancelPreview();
        if (!previewTask.IsCompleted)
            retiredPreviewTasks = retiredPreviewTasks.IsCompleted ? previewTask : Task.WhenAll(retiredPreviewTasks, previewTask);
        previewTask = Task.CompletedTask;
        if (session.Document.Items.Count == 0)
        {
            PresentPreview(sourceBitmap);
            return;
        }

        try
        {
            var layers = rendering.ImmediateSource(session.Document, excluded, out bool needsRaster);
            if (!needsRaster)
            {
                var image = new DrawingImage(layers);
                image.Freeze();
                PresentPreview(image);
                return;
            }
            preview.Source = null;
            SetPreviewPending(true, layers);
            if (!IsOutputPending) previewTask = PreparePreviewAsync(generation, session.Revision, excluded);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            preview.Source = null;
            SetPreviewPending(true);
            previewStatus.Text = "预览暂时无法显示，保护占位继续隐藏原始画面。";
            previewWaitLabel.Text = "预览暂时无法显示\n保护占位继续隐藏原始画面";
            ShowNotice("预览暂时无法显示，已隐藏原图：" + UiErrors.Describe(error));
        }
    }

    private void RefreshEditorControls()
    {
        undoButton.IsEnabled = !IsOutputPending && session.Document.CanUndo;
        redoButton.IsEnabled = !IsOutputPending && session.Document.CanRedo;
        UpdatePropertyStrip();
        if (handle == 0 || placing)
        {
            UpdateSelectionVisuals();
            UpdateCropVisuals();
        }
        else RefreshLayout(); // LayoutContent updates both visuals using the new bounds.
    }

    private void OnDocumentChanged(object? sender, EventArgs args)
    {
        if (recognitionOpen) ExitRecognition(true);
        if (finished || changingRangeBacking) return;
        // Install the current protected drawing synchronously, even on direct document edits.
        RenderPreview(documentChanged: true);
        if (!IsOutputPending)
            documentRenderOperation = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                documentRenderOperation = null;
                if (!finished && !IsOutputPending) RefreshEditorControls();
            }));
    }

    private void PresentPreview(ImageSource image)
    {
        preview.Source = image;
        if (IsPreviewPending) SetPreviewPending(false);
    }

    private async Task PreparePreviewAsync(long generation, int revision, Guid? excluded)
    {
        try
        {
            var drawing = await rendering.PreviewSourceAsync(session.Document, null, excluded);
            if (finished || generation != previewGeneration || revision != session.Revision) return;
            var image = new DrawingImage(drawing);
            image.Freeze();
            bool statusVisible = previewStatus.Visibility == Visibility.Visible;
            PresentPreview(image);
            if (statusVisible) RefreshLayout();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (finished || generation != previewGeneration) return;
            ShowNotice("预览暂时无法生成，请撤销最近修改后重试：" + UiErrors.Describe(error));
            if (!IsPreviewPending) return;
            previewStatusDelay?.Stop();
            previewStatus.Visibility = Visibility.Visible;
            previewStatus.Text = "遮挡预览生成失败，当前保护占位继续隐藏原始画面。";
            previewWaitLabel.Text = "遮挡预览生成失败\n保护占位继续隐藏原始画面";
            // The opaque placeholder remains: a stale image must never reveal a new privacy mask.
        }
    }

    private void UpdateSelectionVisuals()
    {
        SetHover(null);
        if ((movingPreview ?? Selected) is { } selected && tool == InlineTool.Select)
        {
            selectionBox.Visibility = Visibility.Visible;
            selectionBox.Width = selected.Bounds.Width / scale;
            selectionBox.Height = selected.Bounds.Height / scale;
            Canvas.SetLeft(selectionBox, PreviewOrigin.X + selected.Bounds.X / scale);
            Canvas.SetTop(selectionBox, PreviewOrigin.Y + selected.Bounds.Y / scale);
            var crop = pendingCrop ?? session.Crop;
            for (int index = 0; index < selectionHandles.Length; index++)
            {
                var corner = selectionHandles[index];
                var x = index is 1 or 2 ? selected.Bounds.Right : selected.Bounds.X;
                var y = index >= 2 ? selected.Bounds.Bottom : selected.Bounds.Y;
                corner.Visibility = x >= crop.X && x <= crop.X + crop.Width && y >= crop.Y && y <= crop.Y + crop.Height
                    ? Visibility.Visible : Visibility.Collapsed;
                Canvas.SetLeft(corner, PreviewOrigin.X + x / scale - corner.Width / 2);
                Canvas.SetTop(corner, PreviewOrigin.Y + y / scale - corner.Height / 2);
            }
        }
        else
        {
            selectionBox.Visibility = Visibility.Collapsed;
            foreach (var corner in selectionHandles) corner.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateCropVisuals()
    {
        ImageCrop crop = pendingCrop ?? session.Crop;
        bool cropped = crop.X != 0 || crop.Y != 0 || crop.Width != session.Region.Width || crop.Height != session.Region.Height;
        double left = PreviewOrigin.X + crop.X / scale;
        double top = PreviewOrigin.Y + crop.Y / scale;
        double width = crop.Width / scale;
        double height = crop.Height / scale;
        // Keep frozen pixels at their screen coordinates. Only the clip and controls move,
        // in the same rendered frame, without resampling the source during a drag.
        var pixels = session.Source.Bounds;
        imageClip.Rect = new Rect(left, top, width, height);
        rangeDamage.SetRange(imageClip.Rect, pendingCrop is not null);
        previewWaitLabel.Width = Math.Max(1, width - 24);
        Canvas.SetLeft(previewWaitLabel, left + 12);
        Canvas.SetTop(previewWaitLabel, top + Math.Max(8, (height - 44) / 2));
        previewWaitLabel.Visibility = IsPreviewPending && previewWait.Fill == Brushes.DarkSlateGray && width >= 240 && height >= 70 ? Visibility.Visible : Visibility.Collapsed;
        outline.Visibility = cropped || pendingCrop is not null ? Visibility.Collapsed : Visibility.Visible;
        PixelRect bridge = InputBridgeBounds;
        inputBridge.Visibility = bridge.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetLeft(inputBridge, (bridge.X - windowBounds.X) / scale);
        Canvas.SetTop(inputBridge, (bridge.Y - windowBounds.Y) / scale);
        inputBridge.Width = bridge.Width / scale;
        inputBridge.Height = bridge.Height / scale;
        // Initially the annotation bitmap covers every visible pixel. Once a range
        // gesture begins, keep the whole frozen background in one retained drawing:
        // swapping tiles during fast reversals can briefly leave part of the clip blank.
        bool expanding = !session.Selection.Contains(pixels);
        if (expanding && (pendingCrop is not null || rangeExpansion.Visibility == Visibility.Visible ||
            !session.Selection.Contains(VisibleRange)))
            rangeExpansion.ShowRange(session.Source, pixels, session.Selection, windowBounds.Origin, scale, fullResolution: true);
        else rangeExpansion.ClearRange();
        if (cropped || tool == InlineTool.Range || pendingCrop is not null)
        {
            cropBox.Visibility = Visibility.Visible;
            Canvas.SetLeft(cropBox, left);
            Canvas.SetTop(cropBox, top);
            cropBox.Width = width;
            cropBox.Height = height;
        }
        else cropBox.Visibility = Visibility.Collapsed;
        bool handles = tool == InlineTool.Range || pendingCrop is not null ||
            (width >= 4 * HandleSize && height >= 4 * HandleSize);
        if (!handles)
        {
            foreach (var handle in cropHandles) handle.Visibility = Visibility.Collapsed;
            return;
        }
        double[] handleX = [left, left + width / 2, left + width, left + width, left + width, left + width / 2, left, left];
        double[] handleY = [top, top, top, top + height / 2, top + height, top + height, top + height, top + height / 2];
        for (int index = 0; index < cropHandles.Length; index++)
        {
            cropHandles[index].Visibility = Visibility.Visible;
            Canvas.SetLeft(cropHandles[index], handleX[index] - HandleSize / 2);
            Canvas.SetTop(cropHandles[index], handleY[index] - HandleSize / 2);
        }
    }

    // Keep the vacated and newly exposed strips in one WPF dirty region. On a
    // layered window a partial present can otherwise stop at the old handle edge.
    private sealed class RangeDamageSurface : FrameworkElement
    {
        private Rect presented = Rect.Empty, pending = Rect.Empty;
        private bool dragging;
        internal void SetRange(Rect value, bool active)
        {
            if (pending == value && dragging == active) return;
            pending = value;
            dragging = active;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext context)
        {
            if (dragging)
            {
                var area = Rect.Union(presented, pending);
                // Windows can present the previous damage before processing the next
                // strip. Cover two more steps on either side, including reversals.
                // Bound the extra work even if the pointer jumps across monitors.
                double dx = presented.IsEmpty ? 0 : Math.Max(Math.Abs(pending.Left - presented.Left), Math.Abs(pending.Right - presented.Right));
                double dy = presented.IsEmpty ? 0 : Math.Max(Math.Abs(pending.Top - presented.Top), Math.Abs(pending.Bottom - presented.Bottom));
                area.Inflate(Math.Clamp(2 * dx, 96, 256), Math.Clamp(2 * dy, 96, 256));
                context.DrawRectangle(Brushes.Transparent, null, area);
            }
            presented = pending;
        }
    }

    private Point PreviewOrigin => new((session.Selection.X - windowBounds.X) / scale, (session.Selection.Y - windowBounds.Y) / scale);

    private void UpdateGestureVisual()
    {
        Canvas.SetLeft(gestureSurface, PreviewOrigin.X);
        Canvas.SetTop(gestureSurface, PreviewOrigin.Y);
        gestureSurface.Width = session.Region.Width / scale;
        gestureSurface.Height = session.Region.Height / scale;
        if (gestureSurface.Scale == scale && ReferenceEquals(gestureSurface.Draft, GesturePreview)) return;
        gestureSurface.Scale = scale;
        gestureSurface.Draft = GesturePreview;
        gestureSurface.InvalidateVisual();
    }

    private sealed class GestureSurface : FrameworkElement
    {
        internal AnnotationObject? Draft;
        internal double Scale = 1;
        protected override void OnRender(DrawingContext context)
        {
            if (Draft is null) return;
            context.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
            context.PushTransform(new ScaleTransform(1 / Scale, 1 / Scale));
            AnnotationRenderer.DrawGesture(context, Draft);
            context.Pop(); context.Pop();
        }
    }

    private int HitResizeCorner(Point imagePoint)
    {
        if (Selected is not { } selected) return -1;
        double radius = 7 * scale;
        for (int corner = 0; corner < 4; corner++)
        {
            double x = corner is 1 or 2 ? selected.Bounds.Right : selected.Bounds.X;
            double y = corner >= 2 ? selected.Bounds.Bottom : selected.Bounds.Y;
            if (Math.Abs(imagePoint.X - x) <= radius && Math.Abs(imagePoint.Y - y) <= radius) return corner;
        }
        return -1;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        SetHover(null);
        if (IsWithinToolbar(e.OriginalSource as DependencyObject) || HasOpenPropertyPopup) return;
        if (recognitionOpen) { RecognitionMouseDown(e); return; }
        if (IsOutputPending || finished) { e.Handled = true; return; }
        Point point = e.GetPosition(this);
        if (toolMenu.Visibility == Visibility.Visible) { CloseToolMenu(); RefreshLayout(); e.Handled = true; return; }
        if (textEditing) return;
        if (tool == InlineTool.Range || HitCropHandle(point) >= 0)
        {
            BeginCropDrag(point);
            e.Handled = pendingCrop is not null;
            return;
        }
        if (ReferenceEquals(e.OriginalSource, inputBridge)) { e.Handled = true; return; }
        if (!IsInsideImage(point) && !(tool == InlineTool.Select && HitResizeCorner(ToImage(point)) >= 0))
        {
            if (tool == InlineTool.Select) SelectObject(null);
            return;
        }
        if (tool == InlineTool.Select)
        {
            BeginMove(point, e.ClickCount, capturePointer: true);
            e.Handled = true;
            return;
        }
        if (tool == InlineTool.Number) { CommitNumber(point); e.Handled = true; return; }
        if (tool == InlineTool.Text) { StartText(point); e.Handled = true; return; }
        dragStart = point;
        stroke.Clear();
        stroke.Add(point);
        dragging = true;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (IsOutputPending || finished) return;
        // A queued button-free move can arrive after a newer, captured move at a new coordinate.
        // Only WM_LBUTTONUP commits the final position. A lost capture cancels the gesture.
        if ((pendingCrop is not null || dragging || readDragging) && IsMouseCaptured &&
            e.LeftButton != MouseButtonState.Pressed && e.StylusDevice is null)
        {
            e.Handled = true;
            return;
        }
        if (recognitionOpen) { RecognitionMouseMove(e); return; }
        Point point = e.GetPosition(this);
        if (pendingCrop is not null || (dragging && tool == InlineTool.Select))
        {
            ContinueMove(point);
            e.Handled = true;
            return;
        }
        if (!dragging)
        {
            bool onToolbar = IsWithinToolbar(e.OriginalSource as DependencyObject);
            int handleIndex = HitCropHandle(point);
            bool canHover = tool == InlineTool.Select && !onToolbar && !textEditing && !HasOpenPropertyPopup &&
                !ReferenceEquals(e.OriginalSource, inputBridge) && handleIndex < 0;
            int corner = canHover ? HitResizeCorner(ToImage(point)) : -1;
            var hit = canHover && corner < 0 && IsInsideImage(point) ? HitTest(ToImage(point)) : null;
            SetHover(hit);
            Cursor = handleIndex switch
            {
                0 or 4 => Cursors.SizeNWSE,
                2 or 6 => Cursors.SizeNESW,
                1 or 5 => Cursors.SizeNS,
                3 or 7 => Cursors.SizeWE,
                _ when onToolbar => Cursors.Arrow,
                _ when tool == InlineTool.Select => corner switch
                {
                    0 or 2 => Cursors.SizeNWSE,
                    1 or 3 => Cursors.SizeNESW,
                    _ when hit is not null || IsInsideOutput(point) => Cursors.SizeAll,
                    _ => Cursors.Arrow
                },
                _ => Cursors.Cross
            };
            return;
        }
        if (tool is InlineTool.Pen or InlineTool.Highlighter)
        {
            if (stroke.Count < AnnotationDocument.MaximumPointsPerObject && (stroke.Count == 0 || (point - stroke[^1]).Length >= 1))
            {
                stroke.Add(point);
            }
        }
        drawingPreview = BuildGesture(dragStart, point);
        UpdateGestureVisual();
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (recognitionOpen) { RecognitionMouseUp(e); return; }
        if (pendingCrop is not null || (dragging && tool == InlineTool.Select))
        {
            ContinueMove(e.GetPosition(this));
            EndMove();
            if (IsMouseCaptured) ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (!dragging) return;
        dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        drawingPreview = null;
        UpdateGestureVisual();
        Point point = e.GetPosition(this);
        if (tool is InlineTool.Pen or InlineTool.Highlighter && stroke.Count < AnnotationDocument.MaximumPointsPerObject &&
            (stroke.Count == 0 || (point - stroke[^1]).Length >= 1)) stroke.Add(point);
        CommitGesture(dragStart, point);
        e.Handled = true;
    }

    private bool IsInsideImage(Point point)
    {
        PixelRect selection = session.Selection;
        double left = (selection.X - windowBounds.X) / scale;
        double top = (selection.Y - windowBounds.Y) / scale;
        return point.X >= left && point.Y >= top && point.X <= left + selection.Width / scale && point.Y <= top + selection.Height / scale;
    }

    private bool IsWithinToolbar(DependencyObject? source)
    {
        for (DependencyObject? current = source; current is not null; current = ParentOf(current))
            if (ReferenceEquals(current, toolbar)) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject current) => current is Visual
        ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);

    private static bool IsTextInput(DependencyObject? source)
    {
        for (DependencyObject? current = source; current is not null; current = ParentOf(current))
            if (current is TextBoxBase or ComboBox or PasswordBox) return true;
        return false;
    }

    private bool HasOpenPropertyPopup => thicknessBox.IsDropDownOpen || fontSizeBox.IsDropDownOpen || fontFamilyBox.IsDropDownOpen;

    private bool CancelGesture()
    {
        bool hadGesture = dragging || pendingCrop is not null;
        dragging = false;
        movingOriginal = movingPreview = null;
        pendingCrop = cropAtDragStart = null;
        pendingCropHandle = -1;
        stroke.Clear();
        drawingPreview = null;
        resizeCorner = -1;
        UpdateGestureVisual();
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (hadGesture) Render();
        return hadGesture;
    }

    internal void CommitRectangle(Point start, Point end)
    {
        if (tool is InlineTool.Select or InlineTool.Range) return;
        CommitGesture(start, end);
    }

    private void CommitGesture(Point start, Point end)
    {
        if (IsOutputPending || finished) return;
        if (tool is InlineTool.Select or InlineTool.Range) return;
        if (tool == InlineTool.Text) { StatusMessage = "文字工具：请点击要输入文字的位置。"; return; }
        if (tool == InlineTool.Number) { CommitNumber(start); return; }
        AddGesture(BuildGesture(start, end));
    }

    private void AddGesture(AnnotationObject annotation)
    {
        try
        {
            session.Document.Add(annotation);
            session.MarkChanged();
            Render();
            StatusMessage = $"已添加{ToolLabel(tool)}标注（{session.Document.Items.Count} 个）。可直接贴图、复制或保存。";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            ShowNotice("标注未添加：" + error.Message);
        }
    }

    private AnnotationObject BuildGesture(Point start, Point end)
    {
        Point imageStart = ToImage(start);
        Point imageEnd = ToImage(end);
        IReadOnlyList<Point> points = tool is InlineTool.Pen or InlineTool.Highlighter && stroke.Count >= 2 ? stroke.Select(ToImage).ToArray() : [imageStart, imageEnd];
        double left = Math.Clamp(Math.Min(points.Min(x => x.X), session.Region.Width - 1), 0, session.Region.Width - 1);
        double top = Math.Clamp(Math.Min(points.Min(x => x.Y), session.Region.Height - 1), 0, session.Region.Height - 1);
        double right = Math.Clamp(Math.Max(points.Max(x => x.X), left + 1), left + 1, session.Region.Width);
        double bottom = Math.Clamp(Math.Max(points.Max(x => x.Y), top + 1), top + 1, session.Region.Height);
        var bounds = new AnnotationRect(left, top, right - left, bottom - top);
        var annotation = new AnnotationObject
        {
            Kind = AnnotationKindFor(tool), Bounds = bounds, Color = currentColor,
            StrokeWidth = currentThickness,
            FontFamily = currentFontFamily, FontSize = currentFontSize
        };
        if (tool is InlineTool.Arrow or InlineTool.Pen or InlineTool.Highlighter)
            annotation = annotation with
            {
                Points = points.Select(x => new AnnotationPoint(
                    Math.Clamp((x.X - left) / bounds.Width, 0, 1), Math.Clamp((x.Y - top) / bounds.Height, 0, 1))).ToArray()
            };
        return annotation;
    }

    private static string ToolLabel(InlineTool kind) => kind switch
    {
        InlineTool.Ellipse => UiText.T("椭圆"), InlineTool.Arrow => UiText.T("箭头"), InlineTool.Pen => UiText.T("画笔"),
        InlineTool.Number => UiText.T("编号"), InlineTool.Highlighter => UiText.T("荧光笔"),
        InlineTool.Text => UiText.T("文字"), InlineTool.Mosaic => UiText.T("马赛克"), _ => UiText.T("矩形")
    };

    private static AnnotationKind AnnotationKindFor(InlineTool tool) => tool switch
    {
        InlineTool.Ellipse => AnnotationKind.Ellipse,
        InlineTool.Arrow => AnnotationKind.Arrow,
        InlineTool.Pen => AnnotationKind.Pen,
        InlineTool.Highlighter => AnnotationKind.Highlighter,
        InlineTool.Text => AnnotationKind.Text,
        InlineTool.Mosaic => AnnotationKind.Mosaic,
        _ => AnnotationKind.Rectangle
    };

    private Point ToImage(Point point)
    {
        double left = (session.Selection.X - windowBounds.X) / scale;
        double top = (session.Selection.Y - windowBounds.Y) / scale;
        return new Point(
            Math.Clamp((point.X - left) * scale, 0, session.Region.Width),
            Math.Clamp((point.Y - top) * scale, 0, session.Region.Height));
    }

    internal void StartText(Point point)
    {
        if (IsOutputPending || finished) return;
        textEditing = true;
        textOrigin = ToImage(point);
        var editor = new TextBox
        {
            Background = Brushes.Transparent, Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(currentColor)),
            BorderThickness = new Thickness(0), FontSize = currentFontSize / scale,
            FontFamily = new FontFamily(currentFontFamily), Padding = new Thickness(0), MinHeight = 0,
            AcceptsReturn = false, MaxLength = 4096
        };
        Canvas.SetLeft(editor, point.X);
        Canvas.SetTop(editor, point.Y);
        editor.KeyDown += (_, e) =>
        {
            if (textComposing || e.Key == Key.ImeProcessed) return;
            if (e.Key == Key.Enter) { CommitText(editor); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
        };
        editor.LostKeyboardFocus += (_, _) => CommitText(editor);
        ((Canvas)Content).Children.Add(editor);
        textEditor = editor;
        TrackTextComposition(editor);
        editor.Focus();
        StatusMessage = "文字工具：直接输入（支持中文输入法），Enter 确认，Esc 取消。";
    }

    internal void StartTextEdit(AnnotationObject existing)
    {
        if (IsOutputPending || finished) return;
        textEditing = true;
        editingExisting = existing;
        var editor = new TextBox
        {
            Background = Brushes.Transparent, Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(existing.Color)),
            BorderThickness = new Thickness(0), FontSize = existing.FontSize / scale,
            FontFamily = new FontFamily(existing.FontFamily), Padding = new Thickness(0), MinHeight = 0,
            AcceptsReturn = false, MaxLength = 4096, Text = existing.Text
        };
        Canvas.SetLeft(editor, PreviewOrigin.X + existing.Bounds.X / scale);
        Canvas.SetTop(editor, PreviewOrigin.Y + existing.Bounds.Y / scale);
        editor.KeyDown += (_, e) =>
        {
            if (textComposing || e.Key == Key.ImeProcessed) return;
            if (e.Key == Key.Enter) { CommitText(editor); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
        };
        editor.LostKeyboardFocus += (_, _) => CommitText(editor);
        ((Canvas)Content).Children.Add(editor);
        textEditor = editor;
        TrackTextComposition(editor);
        editor.Focus();
        editor.SelectAll();
        StatusMessage = "编辑文字：Enter 确认，Esc 取消。";
    }

    private void CommitText(TextBox editor)
    {
        if (!textEditing) return;
        textEditing = false;
        textComposing = false;
        string text = editor.Text;
        ((Canvas)Content).Children.Remove(editor);
        if (textEditor == editor) textEditor = null;
        Keyboard.Focus(this);
        if (editingExisting is { } existing)
        {
            editingExisting = null;
            if (string.IsNullOrWhiteSpace(text)) { StatusMessage = "文字编辑已取消。"; Render(); return; }
            try
            {
                // Text stays anchored to the frozen frame; the export range only decides what is exported.
                session.Document.Replace(AnnotationLayout.FitText(existing with { Text = text }, session.Region.Width, session.Region.Height));
                session.MarkChanged();
                Render();
                StatusMessage = "文字已更新。";
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
            { ShowNotice("文字未更新：" + error.Message); }
            return;
        }
        if (string.IsNullOrWhiteSpace(text)) { StatusMessage = "文字已取消。"; return; }
        double left = Math.Clamp(textOrigin.X, 0, Math.Max(0, session.Region.Width - 1));
        double top = Math.Clamp(textOrigin.Y, 0, Math.Max(0, session.Region.Height - 1));
        var annotation = new AnnotationObject
        {
            Kind = AnnotationKind.Text, Bounds = new AnnotationRect(left, top, 1, 1), Color = currentColor,
            StrokeWidth = currentThickness, FontSize = currentFontSize, FontFamily = currentFontFamily, Text = text
        };
        try
        {
            session.Document.Add(AnnotationLayout.FitText(annotation, session.Region.Width, session.Region.Height));
            session.MarkChanged();
            Render();
            StatusMessage = $"已添加文字标注（{session.Document.Items.Count} 个）。";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
        { ShowNotice("文字未添加：" + error.Message); }
    }

    private void CancelText()
    {
        if (!textEditing) return;
        textEditing = false;
        textComposing = false;
        editingExisting = null;
        if (textEditor is not null)
        {
            ((Canvas)Content).Children.Remove(textEditor);
            textEditor = null;
        }
        StatusMessage = "文字已取消。";
    }

    private void TrackTextComposition(TextBox editor)
    {
        TextCompositionManager.AddPreviewTextInputStartHandler(editor, (_, _) => textComposing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(editor, (_, _) => textComposing = true);
        TextCompositionManager.AddPreviewTextInputHandler(editor, (_, _) => textComposing = false);
    }

    internal void Undo()
    {
        if (IsOutputPending || finished) return;
        CancelGesture();
        if (!session.Document.CanUndo) return;
        session.Document.Undo();
        session.MarkChanged();
        if (selectedId is not null && session.Document.Items.All(x => x.Id != selectedId)) selectedId = null;
        Render();
        StatusMessage = "已撤销上一步。";
    }

    internal void Redo()
    {
        if (IsOutputPending || finished) return;
        CancelGesture();
        if (!session.Document.CanRedo) return;
        session.Document.Redo();
        session.MarkChanged();
        if (selectedId is not null && session.Document.Items.All(x => x.Id != selectedId)) selectedId = null;
        Render();
        StatusMessage = "已重做。";
    }

    private void DeleteSelected()
    {
        if (IsOutputPending || finished) return;
        if (selectedId is not { } id) return;
        if (session.Document.Items.All(x => x.Id != id)) { selectedId = null; Render(); return; }
        session.Document.Delete(id);
        session.MarkChanged();
        selectedId = null;
        Render();
        StatusMessage = "已删除选中的标注（可撤销）。";
    }

    internal void SelectObject(Guid? id)
    {
        if (IsOutputPending || finished) return;
        selectedId = id;
        if (id is not null && Selected is { } selected) LoadSelectionStyle(selected);
        UpdatePropertyStrip();
        UpdateSelectionVisuals();
        RefreshLayout();
    }

    internal void SelectAt(Point imagePoint)
    {
        var hit = HitTest(imagePoint);
        SelectObject(hit?.Id);
    }

    /// <summary>Drives the same selection-and-move gesture as a real drag over the frozen region.</summary>
    internal void BeginMove(Point windowPoint) => BeginMove(windowPoint, 1, capturePointer: false);

    private void BeginMove(Point point, int clickCount, bool capturePointer)
    {
        if (tool != InlineTool.Select || IsOutputPending || finished) return;
        Point imagePoint = ToImage(point);
        int corner = HitResizeCorner(imagePoint);
        var hit = corner >= 0 ? Selected : HitTest(imagePoint);
        if (hit is null)
        {
            // Save the pointer anchor before clearing selection can change the toolbar height and window position.
            BeginCropDrag(point, capturePointer);
            if (selectedId is not null) SelectObject(null);
            return;
        }
        SelectObject(hit.Id);
        if (clickCount >= 2 && hit.Kind == AnnotationKind.Text)
        {
            StartTextEdit(hit);
            return;
        }
        movingOriginal = movingPreview = hit;
        moveStartImage = imagePoint;
        resizeCorner = corner;
        dragStart = point;
        dragging = true;
        if (capturePointer && !CaptureMouse()) { CancelGesture(); return; }
        Render();
        UpdateGestureVisual();
    }

    internal void ContinueMove(Point windowPoint)
    {
        if (pendingCrop is not null) { UpdateCropDrag(windowPoint); return; }
        if (!dragging || movingOriginal is not { } original) return;
        Point imageEnd = ToImage(windowPoint);
        double dx = imageEnd.X - moveStartImage.X;
        double dy = imageEnd.Y - moveStartImage.Y;
        var bounds = original.Bounds;
        if (resizeCorner >= 0)
        {
            bool left = resizeCorner is 0 or 3, top = resizeCorner < 2;
            double x1 = left ? Math.Clamp(bounds.X + dx, 0, bounds.Right - 1) : bounds.X;
            double y1 = top ? Math.Clamp(bounds.Y + dy, 0, bounds.Bottom - 1) : bounds.Y;
            double x2 = left ? bounds.Right : Math.Clamp(bounds.Right + dx, bounds.X + 1, session.Region.Width);
            double y2 = top ? bounds.Bottom : Math.Clamp(bounds.Bottom + dy, bounds.Y + 1, session.Region.Height);
            movingPreview = original with { Bounds = new(x1, y1, x2 - x1, y2 - y1) };
        }
        else
        {
            double x = Math.Clamp(bounds.X + dx, 0, session.Region.Width - bounds.Width);
            double y = Math.Clamp(bounds.Y + dy, 0, session.Region.Height - bounds.Height);
            movingPreview = original with { Bounds = bounds with { X = x, Y = y } };
        }
        UpdateGestureVisual();
        UpdateSelectionVisuals();
    }

    internal void EndMove()
    {
        if (pendingCrop is not null) { CommitCrop(); return; }
        if (!dragging) return;
        dragging = false;
        // Moving changes only Bounds; normalized path Points stay untouched. A click or
        // a drag clamped to the same bounds must not be reported as an edit.
        if (movingPreview is { } moved && movingOriginal is { } original && moved.Bounds != original.Bounds)
        {
            try
            {
                session.Document.Replace(AnnotationLayout.FitText(moved, session.Region.Width, session.Region.Height));
                session.MarkChanged();
                StatusMessage = resizeCorner >= 0 ? "已调整标注大小（可撤销）。" : "已移动标注（可撤销）。";
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
            { ShowNotice("移动未提交：" + error.Message); }
        }
        else if (movingOriginal is not null) StatusMessage = "已选中标注，可拖动移动或修改属性。";
        movingOriginal = null;
        movingPreview = null;
        resizeCorner = -1;
        Render();
    }

    /// <summary>Drives the range handles exactly like a real drag on the selection border.</summary>
    internal void BeginRangeDrag(Point windowPoint) => BeginCropDrag(windowPoint, capturePointer: false);

    internal void ContinueRangeDrag(Point windowPoint) => UpdateCropDrag(windowPoint);

    internal void EndRangeDrag() => CommitCrop();

    internal string StatusText => message.Text;

    internal double CurrentThickness => currentThickness;

    internal double CurrentFontSize => currentFontSize;

    internal string CurrentColor => currentColor;

    private AnnotationObject? HitTest(Point imagePoint) => session.Document.HitTest(imagePoint, 4 * scale);

    private void SetHover(AnnotationObject? item)
    {
        if (item?.Id == selectedId) item = null; // Selected objects already have their own outline.
        if (item?.Id == hoverId) return;
        hoverId = item?.Id;
        if (item is null) { hoverBox.Visibility = Visibility.Collapsed; return; }
        const double margin = 2;
        hoverBox.Width = item.Bounds.Width / scale + margin * 2;
        hoverBox.Height = item.Bounds.Height / scale + margin * 2;
        Canvas.SetLeft(hoverBox, PreviewOrigin.X + item.Bounds.X / scale - margin);
        Canvas.SetTop(hoverBox, PreviewOrigin.Y + item.Bounds.Y / scale - margin);
        hoverBox.Visibility = Visibility.Visible;
    }

    private void NudgeSelected(double dx, double dy)
    {
        if (IsOutputPending || finished) return;
        if (Selected is not { } selected) return;
        var bounds = selected.Bounds;
        double x = Math.Clamp(bounds.X + dx, 0, session.Region.Width - bounds.Width);
        double y = Math.Clamp(bounds.Y + dy, 0, session.Region.Height - bounds.Height);
        if (x == bounds.X && y == bounds.Y) return;
        try
        {
            session.Document.Replace(AnnotationLayout.FitText(selected with { Bounds = bounds with { X = x, Y = y } }, session.Region.Width, session.Region.Height));
            session.MarkChanged();
            Render();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
        { ShowNotice("移动未提交：" + error.Message); }
    }

    private void ApplyColor(string color)
    {
        if (syncingStyle || IsOutputPending || finished) return;
        if (!AnnotationDocument.IsValidColor(color))
        {
            ShowNotice("颜色格式为 #RRGGBB，例如 #EF4444。");
            colorBox.Text = currentColor;
            return;
        }
        string previous = currentColor;
        currentColor = color.ToUpperInvariant();
        colorBox.Text = currentColor;
        UpdateColorSwatches();
        if (tool == InlineTool.Highlighter || Selected?.Kind == AnnotationKind.Highlighter)
            highlighterColor = currentColor;
        else
        {
            ordinaryColor = currentColor;
            if (!string.Equals(previous, currentColor, StringComparison.OrdinalIgnoreCase))
                services.RememberAnnotationColor?.Invoke(currentColor);
        }
        ApplyToSelection(item => item with { Color = currentColor });
    }

    private void UpdateColorSwatches()
    {
        foreach (var (color, (swatch, ring)) in colorSwatches)
        {
            bool selected = color.Equals(currentColor, StringComparison.OrdinalIgnoreCase);
            if (selected) UiTheme.SetThemeBrush(ring, Border.BorderBrushProperty, "ForegroundBrush", Colors.White);
            else ring.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetItemStatus(swatch, selected ? "当前颜色" : string.Empty);
        }
    }

    private void SetCustomColorOpen(bool open)
    {
        customColorOpen = open;
        UpdatePropertyStrip();
        RefreshLayout();
    }

    private void ApplyThickness(string text)
    {
        if (syncingStyle || IsOutputPending || finished) return;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double width) || !double.IsFinite(width) || width is < 1 or > 64)
        {
            ShowNotice("线宽 / 遮挡强度应为 1 到 64。");
            SetThicknessControl(currentThickness);
            return;
        }
        currentThickness = width;
        if (tool == InlineTool.Mosaic || Selected?.Kind == AnnotationKind.Mosaic)
            mosaicWidth = width;
        else if (tool == InlineTool.Highlighter || Selected?.Kind == AnnotationKind.Highlighter)
            highlighterWidth = width;
        else if (width != annotationWidth)
        {
            annotationWidth = width;
            services.RememberAnnotationWidth?.Invoke(width);
        }
        ApplyToSelection(item => item with { StrokeWidth = width });
    }

    private void ApplyFontSize(string text)
    {
        if (syncingStyle || IsOutputPending || finished) return;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) || !double.IsFinite(size) || size is < 6 or > 200)
        {
            ShowNotice("字号应为 6 到 200。");
            fontSizeBox.Text = currentFontSize.ToString("G", CultureInfo.InvariantCulture);
            return;
        }
        currentFontSize = size;
        ApplyToSelection(item => item with { FontSize = size });
    }

    private void ApplyFontFamily(string text)
    {
        if (syncingStyle || IsOutputPending || finished) return;
        string family = text.Trim();
        if (!AnnotationDocument.IsValidFontFamily(family))
        {
            ShowNotice("请输入本机字体名称，不能使用路径或网址。");
            fontFamilyBox.Text = currentFontFamily;
            return;
        }
        currentFontFamily = family;
        ApplyToSelection(item => item with { FontFamily = family });
    }

    private void ApplyToSelection(Func<AnnotationObject, AnnotationObject> transform)
    {
        if (IsOutputPending || finished) return;
        if (Selected is not { } selected) return;
        var updated = transform(selected);
        if (updated == selected) return;
        try
        {
            session.Document.Replace(AnnotationLayout.FitText(updated, session.Region.Width, session.Region.Height));
            session.MarkChanged();
            Render();
            StatusMessage = "已更新选中对象的属性（可撤销）。";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ArgumentOutOfRangeException)
        { ShowNotice("属性未更新：" + error.Message); }
    }

    private void LoadSelectionStyle(AnnotationObject selected)
    {
        selectedHighlightStyle = selected.Kind == AnnotationKind.Highlighter;
        currentColor = selected.Color;
        UpdateColorSwatches();
        currentThickness = selected.StrokeWidth;
        currentFontSize = selected.FontSize;
        currentFontFamily = selected.FontFamily;
        syncingStyle = true;
        try
        {
            SetThicknessControl(selected.StrokeWidth);
            colorBox.Text = selected.Color;
            fontSizeBox.Text = selected.FontSize.ToString("G", CultureInfo.InvariantCulture);
            fontFamilyBox.Text = selected.FontFamily;
        }
        finally { syncingStyle = false; }
    }

    private void SetThicknessControl(double value)
    {
        bool previous = syncingStyle;
        syncingStyle = true;
        try { thicknessBox.Text = value.ToString("G", CultureInfo.InvariantCulture); }
        finally { syncingStyle = previous; }
    }

    private void UpdatePropertyStrip()
    {
        bool palette = false, thickness = false, font = false, delete = false;
        string thicknessName = UiText.T("线宽");
        switch (tool)
        {
            case InlineTool.Rectangle:
            case InlineTool.Ellipse:
            case InlineTool.Arrow:
            case InlineTool.Pen:
            case InlineTool.Highlighter:
                palette = true; thickness = true; break;
            case InlineTool.Text:
            case InlineTool.Number:
                palette = true; font = true; break;
            case InlineTool.Mosaic:
                thickness = true; thicknessName = UiText.T("遮挡强度"); break;
            case InlineTool.Select:
                if (Selected is { } selected)
                {
                    switch (selected.Kind)
                    {
                        case AnnotationKind.Text:
                        case AnnotationKind.Number: palette = true; font = true; break;
                        case AnnotationKind.Mosaic: thickness = true; thicknessName = UiText.T("遮挡强度"); break;
                        default: palette = true; thickness = true; break;
                    }
                    delete = true;
                }
                break;
        }
        palettePanel.Visibility = palette ? Visibility.Visible : Visibility.Collapsed;
        colorLabel.Visibility = palette ? Visibility.Visible : Visibility.Collapsed;
        customColorButton.Visibility = palette ? Visibility.Visible : Visibility.Collapsed;
        colorBox.Visibility = palette && customColorOpen ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(customColorButton, customColorOpen ? "已展开" : string.Empty);
        thicknessBox.Visibility = thickness ? Visibility.Visible : Visibility.Collapsed;
        thicknessLabel.Visibility = thickness ? Visibility.Visible : Visibility.Collapsed;
        thicknessLabel.Text = thicknessName;
        fontSizeBox.Visibility = font ? Visibility.Visible : Visibility.Collapsed;
        fontFamilyBox.Visibility = font ? Visibility.Visible : Visibility.Collapsed;
        fontSizeLabel.Visibility = fontFamilyLabel.Visibility = font ? Visibility.Visible : Visibility.Collapsed;
        deleteButton.Visibility = delete ? Visibility.Visible : Visibility.Collapsed;
        if (tool == InlineTool.Range && sizeAction is null) CreateSizeAction();
        if (sizeAction is not null) sizeAction.Visibility = tool == InlineTool.Range ? Visibility.Visible : Visibility.Collapsed;
        UpdateRangeLabel();
        propertyBand.Visibility = toolMenu.Visibility != Visibility.Visible &&
            (palette || thickness || font || delete || tool == InlineTool.Range) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRangeLabel()
    {
        if (tool != InlineTool.Range) return;
        ImageCrop shownRange = pendingCrop ?? session.Crop;
        rangeLabel.Text = $"选区 {shownRange.Width} × {shownRange.Height} 像素 · 输入尺寸…";
    }

    private int HitCropHandle(Point point)
    {
        if (tool == InlineTool.Select && HitResizeCorner(ToImage(point)) >= 0) return -1;
        double radius = tool == InlineTool.Range ? HandleSize : HandleSize / 2;
        for (int index = 0; index < cropHandles.Length; index++)
        {
            var handle = cropHandles[index];
            if (handle.Visibility == Visibility.Visible &&
                Math.Abs(point.X - Canvas.GetLeft(handle) - HandleSize / 2) <= radius &&
                Math.Abs(point.Y - Canvas.GetTop(handle) - HandleSize / 2) <= radius)
                return index;
        }
        return -1;
    }

    private void BeginCropDrag(Point point, bool capturePointer = true)
    {
        if (IsOutputPending || finished) return;
        ImageCrop crop = session.Crop;
        cropAtDragStart = crop;
        int hit = HitCropHandle(point);
        cropDragPanning = capturePointer && hit >= 0 && Keyboard.IsKeyDown(Key.Space);
        cropResumeOffset = default;
        if (hit < 0 && tool is (InlineTool.Range or InlineTool.Select) && IsInsideOutput(point)) hit = -2;
        pendingCropHandle = hit;
        if (hit != -1)
        {
            pendingCropStart = ToImageUnclamped(point);
            pendingCrop = crop;
            if (capturePointer && !CaptureMouse()) CancelGesture();
            if (pendingCrop is not null) RefreshLayout();
        }
    }

    internal bool SetRangePan(bool enabled, Point windowPoint)
    {
        if (pendingCropHandle < 0 || pendingCrop is null) return false;
        if (cropDragPanning == enabled) return true;
        // Updating the preview can reposition the HWND. Preserve the physical pointer in image coordinates first.
        Point pointer = ToImageUnclamped(windowPoint);
        UpdateCropDrag(windowPoint);
        var crop = pendingCrop.Value;
        cropAtDragStart = crop;
        pendingCropStart = pointer;
        cropDragPanning = enabled;
        if (!enabled)
        {
            int x = pendingCropHandle is 0 or 6 or 7 ? crop.X : crop.X + crop.Width;
            int y = pendingCropHandle is 0 or 1 or 2 ? crop.Y : crop.Y + crop.Height;
            cropResumeOffset = new Vector(x - pointer.X, y - pointer.Y);
        }
        RefreshLayout();
        return true;
    }

    private void UpdateCropDrag(Point point)
    {
        if (cropAtDragStart is not { } crop || pendingCrop is not { } previous || pendingCropHandle == -1) return;
        Point image = ToImageUnclamped(point);
        Point start = pendingCropStart;
        int minX = session.Source.Bounds.X - session.Selection.X;
        int minY = session.Source.Bounds.Y - session.Selection.Y;
        int maxX = session.Source.Bounds.Right - session.Selection.X;
        int maxY = session.Source.Bounds.Bottom - session.Selection.Y;
        int left = crop.X, top = crop.Y, right = crop.X + crop.Width, bottom = crop.Y + crop.Height;
        if (image == start)
        {
            pendingCrop = crop;
        }
        else if (pendingCropHandle == -2 || cropDragPanning)
        {
            double dx = image.X - start.X;
            double dy = image.Y - start.Y;
            int x = (int)Math.Round(Math.Clamp(crop.X + dx, minX, maxX - crop.Width));
            int y = (int)Math.Round(Math.Clamp(crop.Y + dy, minY, maxY - crop.Height));
            pendingCrop = new ImageCrop(x, y, crop.Width, crop.Height);
        }
        else
        {
            int handle = pendingCropHandle;
            image += cropResumeOffset;
            double minimumWidth = Math.Min(MinimumCrop, crop.Width);
            double minimumHeight = Math.Min(MinimumCrop, crop.Height);
            if (handle is 0 or 1 or 2) top = (int)Math.Round(Math.Clamp(image.Y, minY, bottom - minimumHeight));
            if (handle is 2 or 3 or 4) right = (int)Math.Round(Math.Clamp(image.X, left + minimumWidth, maxX));
            if (handle is 4 or 5 or 6) bottom = (int)Math.Round(Math.Clamp(image.Y, top + minimumHeight, maxY));
            if (handle is 6 or 7 or 0) left = (int)Math.Round(Math.Clamp(image.X, minX, right - minimumWidth));
            pendingCrop = new ImageCrop(left, top, right - left, bottom - top);
        }
        if (pendingCrop == previous) return;
        if (pendingCrop.Value.Width != previous.Width || pendingCrop.Value.Height != previous.Height) UpdateRangeLabel();
        UpdateSelectionVisuals();
        UpdateCropVisuals();
    }

    private void CommitCrop()
    {
        if (pendingCrop is not { } crop || pendingCropHandle == -1)
        {
            pendingCrop = cropAtDragStart = null;
            pendingCropHandle = -1;
            if (IsMouseCaptured) ReleaseMouseCapture();
            return;
        }
        pendingCrop = cropAtDragStart = null;
        pendingCropHandle = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ImageCrop current = session.Crop;
        if (Math.Abs(crop.X - current.X) < .5 && Math.Abs(crop.Y - current.Y) < .5 &&
            Math.Abs(crop.Width - current.Width) < .5 && Math.Abs(crop.Height - current.Height) < .5)
        {
            UpdatePropertyStrip();
            RefreshLayout();
            return;
        }
        ApplyRange(GlobalRange(crop));
    }

    private Point ToImageUnclamped(Point point) => new(
        point.X * scale + windowBounds.X - session.Selection.X,
        point.Y * scale + windowBounds.Y - session.Selection.Y);

    private bool IsInsideOutput(Point point)
    {
        Point image = ToImageUnclamped(point);
        ImageCrop crop = session.Crop;
        return image.X >= crop.X && image.X <= crop.X + crop.Width && image.Y >= crop.Y && image.Y <= crop.Y + crop.Height;
    }

    private PixelRect GlobalRange(ImageCrop crop) => new(
        checked(session.Selection.X + crop.X), checked(session.Selection.Y + crop.Y), crop.Width, crop.Height);

    private void ApplyRange(PixelRect outputBounds)
    {
        if (IsOutputPending || finished || outputBounds == session.OutputBounds) return;
        bool committed = false;
        try
        {
            var plan = session.PrepareOutputBounds(outputBounds);
            BitmapSource nextBitmap = plan.BackingChanged ? ImageTransfer.ToBitmap(plan.Region) : sourceBitmap;
            var nextRendering = plan.BackingChanged ? new AnnotationRenderService(nextBitmap) : rendering;
            changingRangeBacking = true;
            try
            {
                // Prepare all fallible allocations before publishing the new coordinate space.
                // Apply validates the plan version, keeps the Document identity and rebases history.
                session.ApplyOutputBounds(plan);
                var previousRendering = rendering;
                sourceBitmap = nextBitmap;
                rendering = nextRendering;
                committed = true;
                ++previewGeneration;
                previousRendering.CancelPreview();
            }
            finally { changingRangeBacking = false; }
            Render();
            StatusMessage = $"导出范围已调整为 {outputBounds.Width} × {outputBounds.Height} 像素（可撤销）。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (committed)
            {
                ++previewGeneration;
                rendering.CancelPreview();
                preview.Source = null;
                SetPreviewPending(true);
                previewStatus.Text = "范围已调整，预览暂时无法显示；保护占位继续隐藏原始画面。";
                previewWaitLabel.Text = "预览暂时无法显示\n保护占位继续隐藏原始画面";
                ShowNotice("范围已调整并可撤销，但预览暂时无法显示：" + UiErrors.Describe(error));
            }
            else
            {
                ShowNotice("范围未调整，原编辑已保留：" + UiErrors.Describe(error));
                UpdatePropertyStrip();
                try { RefreshLayout(); }
                catch (Win32Exception) { /* Keep the unchanged session available for cancel/retry. */ }
            }
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (recognitionOpen) { RecognitionKey(e); return; }
        if (toolMenu.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseToolMenu(); RefreshLayout(); moreToolsButton.Focus(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.ImeProcessed) return;
        if (textEditing)
        {
            if (e.Key == Key.Escape && !textComposing) { CancelText(); e.Handled = true; }
            return;
        }
        if (HasOpenPropertyPopup)
        {
            if (e.Key == Key.Escape)
            {
                thicknessBox.IsDropDownOpen = fontSizeBox.IsDropDownOpen = fontFamilyBox.IsDropDownOpen = false;
                e.Handled = true;
            }
            return;
        }
        if (IsOutputPending)
        {
            if (e.Key == Key.Escape && !cancelAfterOutput)
            {
                ShowNotice("正在取消本次输出，截图和标注会保留。");
                outputCancellation!.Cancel();
            }
            e.Handled = true;
            return;
        }
        if (IsTextInput(Keyboard.FocusedElement as DependencyObject) || IsTextInput(e.OriginalSource as DependencyObject))
        {
            bool editingHex = customColorOpen && (colorBox.IsKeyboardFocusWithin || ReferenceEquals(e.OriginalSource, colorBox));
            if (e.Key == Key.Enter)
            {
                if (editingHex)
                {
                    bool valid = AnnotationDocument.IsValidColor(colorBox.Text);
                    ApplyColor(colorBox.Text);
                    if (valid)
                    {
                        SetCustomColorOpen(false);
                        Keyboard.Focus(this);
                    }
                    else colorBox.SelectAll();
                }
                else CommitPropertyInputs();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                thicknessBox.IsDropDownOpen = fontSizeBox.IsDropDownOpen = fontFamilyBox.IsDropDownOpen = false;
                colorBox.Text = currentColor;
                SetThicknessControl(currentThickness);
                fontSizeBox.Text = currentFontSize.ToString("G", CultureInfo.InvariantCulture);
                fontFamilyBox.Text = currentFontFamily;
                if (editingHex) SetCustomColorOpen(false);
                Keyboard.Focus(this);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (CancelGesture()) { StatusMessage = "已取消当前手势，已提交的标注保留。"; return; }
            if (selectedId is not null) { SelectObject(null); StatusMessage = "已退出对象选择。"; return; }
            CancelSession();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { e.Handled = true; Undo(); return; }
        if (e.Key == Key.Space && pendingCropHandle >= 0 && pendingCrop is not null)
        {
            if (!e.IsRepeat) SetRangePan(true, Mouse.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { e.Handled = true; Redo(); return; }
        if (e.Key == Key.Delete && selectedId is not null)
        {
            e.Handled = true;
            CancelGesture();
            DeleteSelected();
            return;
        }
        if (dragging || pendingCrop is not null) return;
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.None)
        { e.Handled = true; SelectTool(InlineTool.Select); return; }
        if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
        { e.Handled = true; if (!e.IsRepeat) EditDimensions(); return; }
        if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None)
        { e.Handled = true; SelectTool(InlineTool.Range); return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { e.Handled = true; _ = CopyAsync(); return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { e.Handled = true; _ = SaveAsync(); return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.T) { e.Handled = true; _ = PinAsync(); return; }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; _ = CopyAsync(); return; }
        if (tool is InlineTool.Select or InlineTool.Range)
        {
            (double dx, double dy) = e.Key switch
            {
                Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
            };
            if (dx != 0 || dy != 0)
            {
                e.Handled = true;
                if (tool == InlineTool.Range) NudgeRange((int)dx, (int)dy, Keyboard.Modifiers == ModifierKeys.Shift);
                else if (Selected is null) NudgeRange((int)dx, (int)dy, false);
                else NudgeSelected(dx, dy);
            }
        }
    }

    private void CommitPropertyInputs()
    {
        if (colorBox.Visibility == Visibility.Visible) ApplyColor(colorBox.Text);
        if (thicknessBox.Visibility == Visibility.Visible) ApplyThickness(thicknessBox.Text);
        if (fontSizeBox.Visibility == Visibility.Visible) ApplyFontSize(fontSizeBox.Text);
        if (fontFamilyBox.Visibility == Visibility.Visible) ApplyFontFamily(fontFamilyBox.Text);
    }

    private void NudgeRange(int dx, int dy, bool resize)
    {
        var crop = session.OutputBounds;
        var bounds = session.Source.Bounds;
        var next = resize
            ? new PixelRect(crop.X, crop.Y, Math.Clamp(crop.Width + dx, 1, bounds.Right - crop.X),
                Math.Clamp(crop.Height + dy, 1, bounds.Bottom - crop.Y))
            : new PixelRect(Math.Clamp(crop.X + dx, bounds.X, bounds.Right - crop.Width),
                Math.Clamp(crop.Y + dy, bounds.Y, bounds.Bottom - crop.Height), crop.Width, crop.Height);
        if (next == crop) return;
        ApplyRange(next);
    }

    private Task CopyAsync() => BeginOperation(InlineEditOutcomeKind.Copied);
    private Task PinAsync() => BeginOperation(InlineEditOutcomeKind.Pinned);
    private Task SaveAsync() => BeginOperation(InlineEditOutcomeKind.Saved);
    private Task OpenAdvancedAsync() => BeginOperation(InlineEditOutcomeKind.Advanced);

    private Task BeginOperation(InlineEditOutcomeKind kind)
    {
        if (finished || IsOutputPending) return outputTask;
        if (textEditor is { } activeText) CommitText(activeText);
        CancelGesture();
        CommitPropertyInputs();
        session.BeginOutput();
        outputCancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        cancelAfterOutput = false;
        ++previewGeneration;
        rendering.CancelPreview();
        SetOutputControlsEnabled(false);
        outputTask = RunOperationAsync(kind, session.Revision, outputCancellation);
        return outputTask;
    }

    private async Task RunOperationAsync(InlineEditOutcomeKind kind, int revision, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        suppressDeactivate = kind is InlineEditOutcomeKind.Saved or InlineEditOutcomeKind.Advanced or InlineEditOutcomeKind.Workflow;
        try
        {
            token.ThrowIfCancellationRequested();
            if (kind == InlineEditOutcomeKind.Advanced)
            {
                bool accepted = services.ConfirmAdvancedAsync is null || await services.ConfirmAdvancedAsync(token);
                token.ThrowIfCancellationRequested();
                if (!accepted)
                {
                    ShowNotice("已取消替换，当前截图和标注保留。");
                    Activate();
                    return;
                }
            }
            else
            {
                PixelPoint origin = session.OutputOrigin;
                ShowNotice("正在合成当前版本…按 Esc 取消本次输出。");
                BitmapSource bitmap = await rendering.ExportAsync(session.Document, token);
                token.ThrowIfCancellationRequested();
                if (session.Revision != revision)
                {
                    ShowNotice("编辑内容已变化，尚未输出；当前版本已保留，请重试。");
                    return;
                }
                if (kind == InlineEditOutcomeKind.Workflow)
                {
                    var workflow = WorkflowWindow.Open(this,bitmap,token);
                    if (workflow.Completed is { } done) { Finish(kind,done); return; }
                    token.ThrowIfCancellationRequested();
                    if (!workflow.CopyOriginal || session.Revision!=revision)
                    {
                        Activate(); ShowNotice("已返回，截图和标注保留。"); return;
                    }
                    kind = InlineEditOutcomeKind.Copied;
                }
                if (kind == InlineEditOutcomeKind.Copied) await services.CopyAsync(bitmap, token);
                else if (kind == InlineEditOutcomeKind.Pinned) await services.PinAsync(bitmap, origin, token);
                else
                {
                    string? error = await services.SaveAsync(bitmap, token);
                    if (error is not null)
                    {
                        token.ThrowIfCancellationRequested();
                        ShowNotice(error);
                        Activate();
                        return;
                    }
                }
            }
            if (session.Revision != revision && !cancelAfterOutput && !sessionToken.IsCancellationRequested)
            {
                ShowNotice("所选版本已处理；当前编辑已变化并保留，请重新输出当前版本。");
                return;
            }
            // A completed commit takes precedence over a late cancellation request: never claim it produced no output.
            Finish(kind, kind switch
            {
                InlineEditOutcomeKind.Copied => UiText.T("已复制合成后的 PNG 与位图。"),
                InlineEditOutcomeKind.Pinned => UiText.T("已贴出合成图片。"),
                InlineEditOutcomeKind.Advanced => UiText.T("已送入完整编辑器，可继续修改标注。"),
                _ => UiText.T("合成图片已保存。")
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (cancelAfterOutput || sessionToken.IsCancellationRequested)
                Finish(InlineEditOutcomeKind.Cancelled, "已取消截图，未完成的输出已清理。");
            else ShowNotice("已取消输出，当前截图和标注保留。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (cancelAfterOutput || sessionToken.IsCancellationRequested)
                Finish(InlineEditOutcomeKind.Cancelled, "已结束截图，输出失败：" + UiErrors.Describe(error));
            else ShowNotice("操作失败，当前编辑已保留，可重试：" + UiErrors.Describe(error));
        }
        finally
        {
            suppressDeactivate = false;
            outputCancellation = null;
            cancellation.Dispose();
            session.EndOutput();
            if (!finished) { Render(); SetOutputControlsEnabled(true); }
        }
    }

    private void SetOutputControlsEnabled(bool enabled)
    {
        foreach (var button in toolButtons.Values.Concat(outputButtons)) button.IsEnabled = enabled;
        propertyStrip.IsEnabled = toolMenu.IsEnabled = enabled;
        undoButton.IsEnabled = enabled && session.Document.CanUndo;
        redoButton.IsEnabled = enabled && session.Document.CanRedo;
    }

    private void Finish(InlineEditOutcomeKind kind, string text)
    {
        if (finished) return;
        var outcome = kind == InlineEditOutcomeKind.Advanced
            ? new InlineEditOutcome(kind, null, text, session.Selection.Origin,
                ImageTransfer.ToBitmap(session.Region), session.Document, session.Id)
            : new InlineEditOutcome(kind, null, text, session.OutputOrigin);
        finished = true;
        result = outcome;
        try
        {
            if (kind == InlineEditOutcomeKind.Copied && IsActive) services.RestoreFocusAfterCopy?.Invoke();
        }
        finally
        {
            session.Close();
            Close();
        }
    }

    /// <summary>Routes keyboard focus into the editable part so typed values are visible and committed.</summary>
    private static void EnsureEditableCombo(ComboBox box)
    {
        void Wire()
        {
            if (box.Template.FindName("PART_EditableTextBox", box) is not TextBox editor) return;
            box.GotKeyboardFocus += (_, args) =>
            {
                if (!box.IsEditable || !ReferenceEquals(args.OriginalSource, box)) return;
                editor.Focus();
                editor.SelectAll();
            };
        }
        box.Loaded += (_, _) => { box.ApplyTemplate(); Wire(); };
    }

    private static ComboBox NumberCombo(double[] values, double value, double width)
    {
        var combo = PropertyCombo(width);
        foreach (var number in values) combo.Items.Add(number.ToString(CultureInfo.InvariantCulture));
        combo.Text = value.ToString(CultureInfo.InvariantCulture);
        return combo;
    }

    private static ComboBox PropertyCombo(double width) => new()
    {
        IsEditable = true, IsTextSearchEnabled = false, Width = width, Height = 28, MinHeight = 28, Margin = new Thickness(2, 0, 2, 0),
        ItemContainerStyle = UiTheme.Style("QuickPropertyChoice")
    };

    private void WirePropertyCombo(ComboBox box, Action<string> apply)
    {
        box.Loaded += (_, _) => ConfigurePropertyPopup(box);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is string preset) apply(preset);
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (!box.IsKeyboardFocusWithin && !box.IsDropDownOpen) apply(box.Text);
        };
    }

    private nint WindowHook(nint hwnd, int messageId, nint wParam, nint lParam, ref bool handled)
    {
        if (messageId == 0x007E && !finished) // WM_DISPLAYCHANGE invalidates frozen desktop geometry.
            Dispatcher.BeginInvoke(new Action(CancelSession));
        return 0;
    }

    private const int DwmCloak = 13;
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRectangle rectangle);

}
