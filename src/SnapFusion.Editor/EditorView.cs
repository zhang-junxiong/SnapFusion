using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapFusion.Editor;

public sealed class EditorView : UserControl
{
    private readonly AnnotationRenderer renderer;
    private readonly EditorSurface surface;
    private readonly ScrollViewer viewport;
    private readonly TextBlock previewStatus = new()
    {
        Foreground = Brushes.White, Background = Brushes.DarkSlateGray, Padding = new Thickness(12),
        TextWrapping = TextWrapping.Wrap, MaxWidth = 360, FontSize = 14, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    public Task PreviewReady => surface.PreviewReady;
    public double CanvasViewportHeight => viewport.ActualHeight;
    public bool IsPreviewPending => surface.IsPreviewPending;
    public bool HasPreviewError => surface.HasPreviewError;
    internal void SetPreviewStatus(string? message)
    {
        previewStatus.Text = message ?? string.Empty;
        previewStatus.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
    private readonly TextBlock status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 0) };
    private readonly Dictionary<AnnotationKind, Button> tools = [];
    private readonly Button selectTool;
    private readonly TextBox colorBox;
    private readonly ComboBox thicknessBox;
    private readonly ComboBox fontSizeBox;
    private readonly ComboBox fontFamilyBox;
    private readonly ComboBox zoomBox;
    private readonly StackPanel styleRow = new();
    private Border? propertyBorder;
    private bool imageOptionsExpanded;
    private readonly TextBlock thicknessLabel = Label(UiText.T("线宽"));
    private readonly TextBlock propertyHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock sizeText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
    private bool syncingControls = true;
    private bool fitToView = true;
    private double zoom = 1;
    private string currentColor = "#EF4444";
    private double currentThickness = 3;
    private double currentFontSize = 24;
    private string currentFontFamily = "Microsoft YaHei UI";

    public EditorView(BitmapSource original) : this(original, null, null) { }

    public EditorView(BitmapSource original, AnnotationDocument document) : this(original, null, document) { }

    public BitmapSource Original => renderer.Source;

    internal EditorView(BitmapSource original, AnnotationPreviewRenderer? previewRenderer, AnnotationDocument? document = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (document is not null && (document.ImageWidth != original.PixelWidth || document.ImageHeight != original.PixelHeight))
            throw new ArgumentException("Editable history dimensions do not match its source.", nameof(document));
        Document = document ?? new AnnotationDocument(original.PixelWidth, original.PixelHeight);
        renderer = new AnnotationRenderer(original);
        // The annotation chrome follows the application theme; image pixels are never recoloured.
        SetResourceReference(Control.ForegroundProperty, "ForegroundBrush");
        SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        previewStatus.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundBrush");
        previewStatus.SetResourceReference(TextBlock.BackgroundProperty, "SurfaceBrush");
        propertyHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        Focusable = false;
        surface = new EditorSurface(this, renderer, previewRenderer) { Focusable = true };
        AutomationProperties.SetName(surface, "截图标注画布。选择对象后拖动移动，拖右下角缩放，Delete 删除，Ctrl Z 撤销，Ctrl Y 重做。");
        viewport = new ScrollViewer { Content = surface, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        viewport.SetResourceReference(ScrollViewer.BackgroundProperty, "SurfaceAltBrush");
        viewport.ScrollChanged += (_, e) =>
        {
            // SizeChanged can run before ScrollViewer updates its viewport metrics.
            if (fitToView && (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0)) FitImage();
        };

        // Canvas-first layout: a narrow tool column on the left, the image in the middle,
        // contextual properties on the right and one compact command line at the bottom.
        var toolColumn = new StackPanel { Margin = new Thickness(2, 6, 2, 6) };
        var toolGrid = new UniformGrid { Columns = 1 };
        toolColumn.Children.Add(toolGrid);
        selectTool = ColumnButton("选择 / 移动", () => SetTool(null));
        toolGrid.Children.Add(selectTool);
        var definitions = new (AnnotationKind Kind, string Name)[]
        {
            (AnnotationKind.Arrow, "箭头"), (AnnotationKind.Line, "直线"), (AnnotationKind.Rectangle, "矩形"),
            (AnnotationKind.Ellipse, "椭圆"), (AnnotationKind.Pen, "画笔"), (AnnotationKind.Text, "文字"),
            (AnnotationKind.Number, "编号"), (AnnotationKind.Highlighter, "荧光笔"), (AnnotationKind.Mosaic, "马赛克"), (AnnotationKind.Blur, "模糊"),
            (AnnotationKind.Smudge, "涂抹"), (AnnotationKind.Magnify, "局部放大 2×")
        };
        foreach (var (kind, name) in definitions)
        {
            var button = ColumnButton(name, () => SetTool(kind));
            tools[kind] = button;
            toolGrid.Children.Add(button);
        }
        var transformRow = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        transformRow.Children.Add(Button(UiText.T("框选裁剪"), () =>
        {
            if (!PrepareOutputChange()) return;
            SetTool(null); CropMode = true; surface.Cursor = Cursors.Cross;
            ShowMessage("拖出保留区域后松开鼠标完成裁剪；Esc 取消。精确像素可用“裁剪尺寸…”。");
        }));
        transformRow.Children.Add(Button(UiText.T("裁剪尺寸…"), ShowCropDialog));
        transformRow.Children.Add(Button(UiText.T("恢复完整画幅"), () => ChangePresentation(Document.Presentation with { Crop = null })));
        transformRow.Children.Add(Button(UiText.T("顺时针旋转 90°"), RotateClockwise));
        transformRow.Children.Add(Button(UiText.T("背景 / 边框…"), ShowBackgroundDialog));
        // Image transforms live in the property panel; the icon rail stays narrow.
        var auxiliary = new Expander { Header = UiText.T("图像调整"), Content = transformRow, Margin = new Thickness(0, 12, 0, 0) };
        var imageTools = ColumnButton("图像调整", () => auxiliary.IsExpanded = !auxiliary.IsExpanded);
        imageTools.Margin = new Thickness(2, 8, 2, 4);
        toolColumn.Children.Add(imageTools);
        var railContent = new Grid(); railContent.Children.Add(toolColumn);
        var toolScroll = new ScrollViewer
        {
            Content = railContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        // Reserve the vertical scrollbar, including at fractional system scales.
        var toolBorder = new Border { Width = 60, BorderThickness = new Thickness(0, 0, 1, 0) };
        toolBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        toolBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var rail = new DockPanel();
        var allTools = new Button { Content = UiText.T("全部"), FontSize = 12, MinHeight = 28, Margin = new Thickness(4, 4, 4, 3),
            Padding = new Thickness(2), ToolTip = "全部标注工具 · 可固定三个常用工具" };
        AutomationProperties.SetName(allTools, UiText.T("全部标注工具"));
        var pinned = new List<AnnotationKind>();
        allTools.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = allTools, Placement = PlacementMode.Right };
            var move = new MenuItem { Header = UiText.T("选择 / 移动") };
            move.Click += (_, _) => SetTool(null); menu.Items.Add(move);
            var favorites = new MenuItem { Header = UiText.T("固定在上方（最多 3 个）") };
            foreach (var (kind, label) in definitions)
            {
                var entry = new MenuItem { Header = label, IsChecked = Tool == kind };
                entry.Click += (_, _) => SetTool(kind);
                menu.Items.Add(entry);
                var pin = new MenuItem { Header = label, IsCheckable = true, IsChecked = pinned.Contains(kind),
                    IsEnabled = pinned.Count < 3 || pinned.Contains(kind) };
                pin.Click += (_, _) =>
                {
                    if (!pinned.Remove(kind)) pinned.Add(kind);
                    toolGrid.Children.Clear(); toolGrid.Children.Add(selectTool);
                    foreach (var key in pinned.Concat(definitions.Select(item => item.Kind).Except(pinned)))
                        toolGrid.Children.Add(tools[key]);
                    toolScroll.ScrollToTop();
                };
                favorites.Items.Add(pin);
            }
            var adjustments = new MenuItem { Header = UiText.T("图像调整") };
            adjustments.Click += (_, _) => auxiliary.IsExpanded = true;
            menu.Items.Add(adjustments); menu.Items.Add(new Separator()); menu.Items.Add(favorites);
            menu.IsOpen = true;
        };
        DockPanel.SetDock(allTools, Dock.Bottom);
        rail.Children.Add(allTools); rail.Children.Add(toolScroll);
        toolBorder.Child = rail;

        var palette = new ComboBox { Width = 66, Margin = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetName(palette, UiText.T("常用颜色"));
        foreach (var (name, color) in new[] { ("红", "#EF4444"), ("橙", "#F97316"), ("黄", "#EAB308"), ("绿", "#16A34A"), ("蓝", "#2563EB"), ("紫", "#9333EA"), ("黑", "#171717"), ("白", "#FFFFFF") })
            palette.Items.Add(new ComboBoxItem { Content = name, Tag = color });
        palette.SelectedIndex = 0;
        colorBox = new TextBox { Text = currentColor, Width = 96, MaxLength = 7, Margin = new Thickness(0), Padding = new Thickness(5, 3, 5, 3) };
        AutomationProperties.SetName(colorBox, UiText.T("颜色，十六进制 #RRGGBB"));
        thicknessBox = NumberCombo([1, 2, 3, 4, 6, 8, 12, 16, 24, 32], currentThickness, 58);
        fontFamilyBox = new ComboBox { IsEditable = true, Width = 168, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0) };
        foreach (var family in new[] { "Microsoft YaHei UI", "Segoe UI", "Arial", "Consolas", "SimSun" }) fontFamilyBox.Items.Add(family);
        fontFamilyBox.Text = currentFontFamily;
        fontSizeBox = NumberCombo([12, 14, 16, 18, 20, 24, 28, 32, 40, 48, 64, 96], currentFontSize, 62);
        AutomationProperties.SetName(thicknessBox, UiText.T("线宽"));
        AutomationProperties.SetName(fontFamilyBox, UiText.T("字体"));
        AutomationProperties.SetName(fontSizeBox, UiText.T("字号"));
        EnsureEditableCombo(thicknessBox); EnsureEditableCombo(fontSizeBox); EnsureEditableCombo(fontFamilyBox);

        var colorRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        colorRow.Children.Add(Label(UiText.T("颜色")));
        var colorInputs = new StackPanel { Orientation = Orientation.Horizontal };
        colorInputs.Children.Add(palette); colorInputs.Children.Add(colorBox); colorRow.Children.Add(colorInputs);
        var thicknessRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        thicknessRow.Children.Add(thicknessLabel);
        thicknessRow.Children.Add(thicknessBox);
        var fontRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        fontRow.Children.Add(Label(UiText.T("字体")));
        fontRow.Children.Add(fontFamilyBox);
        var fontSizeRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        fontSizeRow.Children.Add(Label(UiText.T("字号")));
        fontSizeRow.Children.Add(fontSizeBox);
        styleRow = new StackPanel();
        styleRow.Children.Add(colorRow);
        styleRow.Children.Add(thicknessRow);
        styleRow.Children.Add(fontRow);
        styleRow.Children.Add(fontSizeRow);
        styleRow.Children.Add(propertyHint);
        // Contextual properties only appear for the active tool or selected object.
        styleRow.Visibility = Visibility.Collapsed;
        var propertyContent = new StackPanel(); propertyContent.Children.Add(styleRow); propertyContent.Children.Add(auxiliary);
        var propertyScroll = new ScrollViewer { Content = propertyContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var propertyBorder = new Border { Width = 220, Padding = new Thickness(12, 12, 12, 8), Child = propertyScroll, BorderThickness = new Thickness(1, 0, 0, 0) };
        this.propertyBorder = propertyBorder;
        auxiliary.Expanded += (_, _) => { imageOptionsExpanded = true; propertyBorder.Visibility = Visibility.Visible; };
        auxiliary.Collapsed += (_, _) => { imageOptionsExpanded = false; if (styleRow.Visibility != Visibility.Visible) propertyBorder.Visibility = Visibility.Collapsed; };
        propertyBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        propertyBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var commandRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
        commandRow.Children.Add(CompactCommandButton(UiText.T("撤销  Ctrl+Z"), ApplicationCommands.Undo));
        commandRow.Children.Add(CompactCommandButton(UiText.T("重做  Ctrl+Y"), ApplicationCommands.Redo));
        commandRow.Children.Add(CompactCommandButton(UiText.T("删除对象  Del"), ApplicationCommands.Delete));
        commandRow.Children.Add(CompactButton(UiText.T("取消当前操作  Esc"), CancelCurrentOperation));
        var zoomRow = new StackPanel { Orientation = Orientation.Horizontal };
        zoomRow.Children.Add(Label(UiText.T("视图")));
        zoomBox = new ComboBox { Width = 80, Margin = new Thickness(2, 0, 8, 0) };
        foreach (var value in new[] { UiText.T("适应"), "25%", "50%", "75%", "100%", "150%", "200%", "400%" }) zoomBox.Items.Add(value);
        zoomBox.SelectedIndex = 0;
        AutomationProperties.SetName(zoomBox, UiText.T("画布缩放"));
        zoomRow.Children.Add(zoomBox); commandRow.Children.Add(zoomRow);
        sizeText.MaxWidth = 230;
        sizeText.TextTrimming = TextTrimming.CharacterEllipsis;
        sizeText.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = sizeText });
        commandRow.Children.Add(sizeText);
        status.MaxWidth = 320; status.VerticalAlignment = VerticalAlignment.Center;
        status.TextTrimming = TextTrimming.CharacterEllipsis; status.TextWrapping = TextWrapping.NoWrap;
        status.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = status });
        commandRow.Children.Add(status);
        var bottomBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0) };
        bottomBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        bottomBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        bottomBorder.Child = commandRow;

        var previewLayout = new Grid();
        previewLayout.Children.Add(viewport); previewLayout.Children.Add(previewStatus);
        AutomationProperties.SetLiveSetting(previewStatus, AutomationLiveSetting.Polite);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(toolBorder, 0); Grid.SetColumn(toolBorder, 0); layout.Children.Add(toolBorder);
        Grid.SetRow(previewLayout, 0); Grid.SetColumn(previewLayout, 1); layout.Children.Add(previewLayout);
        Grid.SetRow(propertyBorder, 0); Grid.SetColumn(propertyBorder, 2); layout.Children.Add(propertyBorder);
        Grid.SetRow(bottomBorder, 1); Grid.SetColumnSpan(bottomBorder, 3); layout.Children.Add(bottomBorder);
        Content = layout;

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (_, _) => { surface.CancelInteraction(); Document.Undo(); }, (_, e) => e.CanExecute = Document.CanUndo && !TypingInControl));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, (_, _) => { surface.CancelInteraction(); Document.Redo(); }, (_, e) => e.CanExecute = Document.CanRedo && !TypingInControl));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, (_, _) => DeleteSelected(), (_, e) => e.CanExecute = surface.SelectedId is not null && !TypingInControl));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Undo, Key.Z, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Redo, Key.Y, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Delete, Key.Delete, ModifierKeys.None));

        palette.SelectionChanged += (_, _) =>
        {
            if (palette.SelectedItem is not ComboBoxItem { Tag: string color }) return;
            colorBox.Text = color;
            ApplyStyle();
        };
        colorBox.LostKeyboardFocus += (_, _) => ApplyStyle();
        colorBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyStyle(); surface.Focus(); e.Handled = true; } };
        thicknessBox.SelectionChanged += (_, _) => QueueStyleChange();
        fontSizeBox.SelectionChanged += (_, _) => QueueStyleChange();
        fontFamilyBox.SelectionChanged += (_, _) => QueueStyleChange();
        thicknessBox.LostKeyboardFocus += (_, _) => ApplyStyle();
        fontSizeBox.LostKeyboardFocus += (_, _) => ApplyStyle();
        fontFamilyBox.LostKeyboardFocus += (_, _) => ApplyStyle();
        zoomBox.SelectionChanged += (_, _) =>
        {
            if (syncingControls) return;
            var value = zoomBox.SelectedItem as string;
            fitToView = value == UiText.T("适应");
            if (fitToView) FitImage();
            else if (double.TryParse(value?.TrimEnd('%'), out var percent)) SetZoom(percent / 100);
        };
        Document.Changed += (_, _) =>
        {
            surface.ReconcileSelection();
            Selected(surface.SelectedAnnotation);
            surface.Width = Document.OutputWidth * zoom;
            surface.Height = Document.OutputHeight * zoom;
            surface.InvalidateVisual();
            UpdateStatus();
            CommandManager.InvalidateRequerySuggested();
        };
        Loaded += (_, _) => { FitImage(); surface.InvalidateVisual(); };
        Unloaded += (_, _) => surface.CancelPreview();
        syncingControls = false;
        SetTool(null);
        UpdateStatus();
    }

    public AnnotationDocument Document { get; }
    public bool HasPendingEdits => surface.HasPendingEdits || HasPendingObjectStyle;
    public bool HasEdits => Document.HasEdits || HasPendingEdits;
    private bool HasPendingObjectStyle
    {
        get
        {
            if (surface.EditingAnnotation is not { } item) return false;
            // Inspect without committing: a hotkey may ask to replace the image before
            // a focused property field receives LostKeyboardFocus.
            return !string.Equals(colorBox.Text, item.Color, StringComparison.OrdinalIgnoreCase) ||
                !double.TryParse(thicknessBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) || width != item.StrokeWidth ||
                !double.TryParse(fontSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) || size != item.FontSize ||
                !string.Equals(fontFamilyBox.Text.Trim(), item.FontFamily, StringComparison.Ordinal);
        }
    }
    public bool ContainsPrivacyMask => Document.ContainsPrivacyMask ||
        (surface.HasPendingEdits && surface.EditingAnnotation?.Kind is AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Smudge);
    internal AnnotationKind? Tool { get; private set; }
    internal bool CropMode { get; set; }
    internal double Zoom => zoom;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        // Let ComboBox close its popup before canceling an editor operation.
        if (thicknessBox.IsDropDownOpen || fontSizeBox.IsDropDownOpen ||
            fontFamilyBox.IsDropDownOpen || zoomBox.IsDropDownOpen) return;
        if (Tool is null && !CropMode && surface.SelectedId is null && !HasPendingEdits &&
            !surface.IsMouseCaptured && !HasUncommittedToolStyle) return;
        CancelCurrentOperation();
        e.Handled = true;
    }

    private bool HasUncommittedToolStyle =>
        !string.Equals(colorBox.Text, currentColor, StringComparison.OrdinalIgnoreCase) ||
        !double.TryParse(thicknessBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) || width != currentThickness ||
        !double.TryParse(fontSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) || size != currentFontSize ||
        !string.Equals(fontFamilyBox.Text.Trim(), currentFontFamily, StringComparison.Ordinal);

    internal void CancelCurrentOperation()
    {
        surface.CancelInteraction(discardUncommitted: true);
        CropMode = false;
        // Restore committed object properties (or the last valid tool defaults) before
        // moving focus, so LostKeyboardFocus cannot commit abandoned input.
        if (surface.SelectedAnnotation is { } selected) Selected(selected);
        syncingControls = true;
        try
        {
            colorBox.Text = currentColor;
            thicknessBox.Text = currentThickness.ToString("G", CultureInfo.InvariantCulture);
            fontSizeBox.Text = currentFontSize.ToString("G", CultureInfo.InvariantCulture);
            fontFamilyBox.Text = currentFontFamily;
        }
        finally { syncingControls = false; }
        SetTool(null);
    }

    public BitmapSource Export()
    {
        PrepareExport();
        return renderer.Render(Document);
    }

    public Task<BitmapSource> ExportAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PrepareExport();
        // Commit UI fields before returning the task, so callers can capture the
        // corresponding revision before yielding to further input.
        return surface.ExportAsync(cancellationToken);
    }

    private void PrepareExport()
    {
        Dispatcher.VerifyAccess();
        if (!ApplyStyle() || !surface.CompleteInteraction())
            throw new InvalidOperationException("当前标注或属性尚未成功提交，已停止导出。请修正错误，或按 Esc 明确放弃未提交的标注。");
    }

    public bool CropImage(ImageCrop crop) => ChangePresentation(Document.Presentation with { Crop = crop });
    public void RotateClockwise() => ChangePresentation(Document.Presentation with { QuarterTurns = (Document.Presentation.QuarterTurns + 1) % 4 });
    public bool SetBackground(int padding, string? color, int borderWidth, string borderColor) =>
        ChangePresentation(Document.Presentation with { Padding = padding, BackgroundColor = color, BorderWidth = borderWidth, BorderColor = borderColor });

    public bool TryCommitInteraction() => PrepareOutputChange();

    private bool PrepareOutputChange()
    {
        if (ApplyStyle() && surface.CompleteInteraction()) return true;
        ShowMessage("请先修正未提交的标注或属性，或按 Esc 明确放弃，再修改画幅。");
        return false;
    }

    private bool ChangePresentation(ImagePresentation value)
    {
        if (!PrepareOutputChange()) return false;
        if (!ChangeDocument(() => Document.SetPresentation(value))) return false;
        CropMode = false;
        surface.Select(null);
        if (fitToView) FitImage();
        surface.Focus();
        return true;
    }

    private void ShowCropDialog()
    {
        if (!PrepareOutputChange()) return;
        var crop = Document.Presentation.SourceArea(Document.ImageWidth, Document.ImageHeight);
        ShowOptions("裁剪尺寸（原图像素坐标）", ["左 X", "上 Y", UiText.T("宽"), UiText.T("高")],
            [crop.X.ToString(), crop.Y.ToString(), crop.Width.ToString(), crop.Height.ToString()], values =>
            CropImage(new ImageCrop(ParsePixel(values[0]), ParsePixel(values[1]), ParsePixel(values[2]), ParsePixel(values[3]))));
    }

    private void ShowBackgroundDialog()
    {
        if (!PrepareOutputChange()) return;
        var value = Document.Presentation;
        ShowOptions("背景与边框（颜色留空保留透明）", ["四周留白 0–512", "背景 #RRGGBB，可空", "边框宽度 0–128", "边框 #RRGGBB"],
            [value.Padding.ToString(), value.BackgroundColor ?? "", value.BorderWidth.ToString(), value.BorderColor], values =>
                SetBackground(ParsePixel(values[0]), string.IsNullOrWhiteSpace(values[1]) ? null : values[1].Trim(), ParsePixel(values[2]), values[3].Trim()));
    }

    private void ShowOptions(string title, string[] labels, string[] values, Func<string[], bool> apply)
    {
        var dialog = new Window { Title = title, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var fields = new List<TextBox>();
        for (var i = 0; i < labels.Length; i++)
        {
            panel.Children.Add(Label(labels[i]));
            var field = new TextBox { Text = values[i], MaxLength = 16, Margin = new Thickness(4), Padding = new Thickness(6) };
            AutomationProperties.SetName(field, labels[i]);
            fields.Add(field); panel.Children.Add(field);
        }
        var errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        errorText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        panel.Children.Add(errorText);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var accept = Button(UiText.T("应用"), () =>
        {
            try { if (apply(fields.Select(x => x.Text).ToArray())) dialog.DialogResult = true; else errorText.Text = status.Text; }
            catch (ArgumentException error) { errorText.Text = error.Message; }
        });
        accept.IsDefault = true;
        var cancel = Button(UiText.T("取消"), () => dialog.DialogResult = false); cancel.IsCancel = true;
        buttons.Children.Add(accept); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        dialog.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        dialog.SetResourceReference(Control.ForegroundProperty, "ForegroundBrush");
        dialog.Content = panel;
        dialog.Loaded += (_, _) => { fields[0].Focus(); fields[0].SelectAll(); };
        dialog.ShowDialog();
    }

    private static int ParsePixel(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number : throw new ArgumentException("请输入非负整数像素值。");

    internal AnnotationObject NewAnnotation(AnnotationKind kind, AnnotationRect bounds) => new()
    {
        Kind = kind, Bounds = bounds, Color = currentColor, StrokeWidth = currentThickness,
        FontFamily = currentFontFamily, FontSize = currentFontSize
    };

    internal string? LastEditError { get; private set; }

    internal bool ChangeDocument(Action action)
    {
        try { action(); LastEditError = null; return true; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        { LastEditError = error.Message; status.Text = error.Message; return false; }
    }

    internal void Selected(AnnotationObject? annotation)
    {
        if (annotation is null) { UpdatePropertyVisibility(Tool); UpdateStatus(); return; }
        syncingControls = true;
        currentColor = annotation.Color;
        currentThickness = annotation.StrokeWidth;
        currentFontSize = annotation.FontSize;
        currentFontFamily = annotation.FontFamily;
        colorBox.Text = currentColor;
        thicknessBox.Text = currentThickness.ToString("G", CultureInfo.InvariantCulture);
        fontSizeBox.Text = currentFontSize.ToString("G", CultureInfo.InvariantCulture);
        fontFamilyBox.Text = currentFontFamily;
        syncingControls = false;
        UpdatePropertyVisibility(annotation.Kind);
        status.Text = "拖动对象移动；拖选框小方块缩放；双击文字编辑；Delete 删除。";
        CommandManager.InvalidateRequerySuggested();
    }

    internal string? PromptText(string initial)
    {
        var input = new TextBox { Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 4096, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(8) };
        var dialog = new Window
        {
            Title = "输入标注文字", Width = 440, Height = 260, MinWidth = 320, MinHeight = 200,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var accept = Button(UiText.T("确定"), () => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; });
        accept.IsDefault = true;
        var cancel = Button(UiText.T("取消"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(accept); actions.Children.Add(cancel);
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions); panel.Children.Add(input);
        dialog.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        dialog.SetResourceReference(Control.ForegroundProperty, "ForegroundBrush");
        dialog.Content = panel;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    internal void ShowMessage(string message) => status.Text = message;

    private void SetTool(AnnotationKind? kind)
    {
        if (!surface.CancelInteraction())
        {
            ShowMessage("当前标注未提交；请撤销以腾出空间后重试导出，或按 Esc 明确放弃当前标注。");
            return;
        }
        Tool = kind;
        CropMode = false;
        surface.Select(null);
        UpdatePropertyVisibility(kind);
        SetToolAppearance(selectTool, kind is null);
        foreach (var (tool, button) in tools) SetToolAppearance(button, kind == tool);
        surface.Cursor = kind == AnnotationKind.Text ? Cursors.IBeam : kind is null ? Cursors.Arrow : Cursors.Cross;
        surface.Focus();
        UpdateStatus();
    }

    /// <summary>Shows only the properties the active tool or selected object can use.</summary>
    private void UpdatePropertyVisibility(AnnotationKind? kind)
    {
        bool visible = kind is not null;
        styleRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (propertyBorder is not null) propertyBorder.Visibility = visible || imageOptionsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        bool text = kind is AnnotationKind.Text or AnnotationKind.Number;
        bool colour = kind is not (AnnotationKind.Mosaic or AnnotationKind.Blur or AnnotationKind.Magnify);
        bool strength = kind is AnnotationKind.Mosaic or AnnotationKind.Blur;
        thicknessLabel.Text = strength ? "遮挡强度" : kind == AnnotationKind.Smudge ? "涂抹粗细" : "线宽";
        AutomationProperties.SetName(thicknessBox, thicknessLabel.Text);
        if (styleRow.Children[0] is FrameworkElement colourRow) colourRow.Visibility = colour ? Visibility.Visible : Visibility.Collapsed;
        if (styleRow.Children[1] is FrameworkElement thicknessRow) thicknessRow.Visibility = text || kind == AnnotationKind.Magnify ? Visibility.Collapsed : Visibility.Visible;
        if (styleRow.Children[2] is FrameworkElement fontRow) fontRow.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        if (styleRow.Children[3] is FrameworkElement fontSizeRow) fontSizeRow.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        propertyHint.Text = kind == AnnotationKind.Magnify ? "拖出放大区域，固定放大 2 倍。已添加的遮挡会保留。" :
            strength ? "导出使用已合成的遮挡像素。请检查预览，确保敏感内容不可辨认。" : string.Empty;
        propertyHint.Visibility = propertyHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void QueueStyleChange()
    {
        if (syncingControls) return;
        Dispatcher.BeginInvoke(new Action(() => ApplyStyle()), DispatcherPriority.Background);
    }

    private bool ApplyStyle()
    {
        if (syncingControls) return true;
        if (!AnnotationDocument.IsValidColor(colorBox.Text)) { status.Text = "颜色格式为 #RRGGBB，例如 #EF4444。"; return false; }
        if (!double.TryParse(thicknessBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) || !double.IsFinite(width) || width is < 1 or > 64)
        { status.Text = "线宽 / 遮挡强度应为 1 到 64。"; return false; }
        if (!double.TryParse(fontSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) || !double.IsFinite(size) || size is < 6 or > 200)
        { status.Text = "字号应为 6 到 200。"; return false; }
        var family = fontFamilyBox.Text.Trim();
        if (!AnnotationDocument.IsValidFontFamily(family)) { status.Text = "请输入本机字体名称，不能使用路径或网址。"; return false; }
        currentColor = colorBox.Text.ToUpperInvariant(); currentThickness = width; currentFontSize = size; currentFontFamily = family;
        if (surface.EditingAnnotation is { } selected)
        {
            var styled = selected with { Color = currentColor, StrokeWidth = width, FontSize = size, FontFamily = family };
            if (styled == selected) return true;
            if (surface.UpdatePreviewStyle(styled)) return true;
            return ChangeDocument(() => Document.Replace(AnnotationLayout.FitText(styled, Document.ImageWidth, Document.ImageHeight, Document.Presentation.Crop)));
        }
        return true;
    }

    private void DeleteSelected()
    {
        surface.CancelInteraction();
        if (surface.SelectedId is { } id) Document.Delete(id);
    }

    private void FitImage()
    {
        var width = viewport.ViewportWidth > 0 ? viewport.ViewportWidth : viewport.ActualWidth;
        var height = viewport.ViewportHeight > 0 ? viewport.ViewportHeight : viewport.ActualHeight;
        if (width <= 0 || height <= 0) return;
        SetZoom(Math.Min(1, Math.Min(Math.Max(1, width - 12) / Document.OutputWidth, Math.Max(1, height - 12) / Document.OutputHeight)));
    }

    private void SetZoom(double value)
    {
        surface.CancelInteraction();
        zoom = Math.Clamp(value, Math.Min(.02, 1d / Math.Max(Document.OutputWidth, Document.OutputHeight)), 4);
        surface.Width = Document.OutputWidth * zoom;
        surface.Height = Document.OutputHeight * zoom;
        surface.InvalidateVisual();
    }

    private void UpdateStatus()
    {
        sizeText.Text = string.Format(UiText.T("输出 {0} × {1} 像素 · {2} 个标注"),Document.OutputWidth,Document.OutputHeight,Document.Items.Count);
        if (Document.ContainsPrivacyMask) sizeText.Text += " · 遮挡将保存到导出图片";
        status.Text = UiText.T("原图保留，可撤销");
    }

    private static bool TypingInControl => Keyboard.FocusedElement is TextBoxBase;
    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 6, 4), FontSize = 12 };
    /// <summary>Full-width button for the narrow tool column.</summary>
    private static Button ColumnButton(string text, Action action)
    {
        var button = new Button { Content = UiText.T(text), ContentTemplate = ToolContentTemplate(text), MinHeight = 34,
            Padding = new Thickness(0), Margin = new Thickness(2, 0, 2, 2), FontSize = 11,
            ToolTip = UiText.T(text), HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTipService.SetInitialShowDelay(button, 350);
        if (Application.Current?.TryFindResource("GhostButton") is Style style) button.Style = style;
        AutomationProperties.SetName(button, UiText.T(text));
        button.Click += (_, _) => action();
        return button;
    }

    private static void SetToolAppearance(Button button, bool selected)
    {
        button.SetResourceReference(Control.BackgroundProperty, selected ? "SelectionBrush" : "SurfaceBrush");
        button.BorderBrush = Brushes.Transparent;
        button.SetResourceReference(Control.ForegroundProperty, selected ? "PrimaryBrush" : "ForegroundBrush");
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        AutomationProperties.SetItemStatus(button, selected ? "已选择" : string.Empty);
    }

    private static DataTemplate ToolContentTemplate(string text)
    {
        string? icon = text switch
        {
            "选择 / 移动" => "cursor", "箭头" => "arrow", "直线" => "line", "矩形" => "rectangle",
            "椭圆" => "ellipse", "画笔" => "pen", "文字" => "text", "编号" => "number",
            "荧光笔" => "highlighter", "局部放大 2×" => "zoom", "马赛克" => "mosaic",
            "模糊" => "blur", "涂抹" => "palette", "图像调整" => "crop", _ => null
        };
        if (icon is null || Application.Current?.TryFindResource("Icon." + icon) is not Geometry geometry) return WrappingTextTemplate();
        var glyph = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        glyph.SetValue(System.Windows.Shapes.Path.DataProperty, geometry);
        glyph.SetValue(FrameworkElement.WidthProperty, 17d); glyph.SetValue(FrameworkElement.HeightProperty, 17d);
        glyph.SetValue(System.Windows.Shapes.Path.StretchProperty, Stretch.Uniform);
        glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground))
            { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return new DataTemplate { VisualTree = glyph };
    }

    private static DataTemplate WrappingTextTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }
    /// <summary>Compact button for the single command line at the bottom of the editor.</summary>
    private static Button CompactButton(string text, Action action)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 6, 0), FontSize = 12.5 };
        SetCompactCaption(button, text);
        button.Click += (_, _) => action();
        return button;
    }
    private static Button CompactCommandButton(string text, ICommand command)
    {
        var button = new Button { Content = text, Command = command, MinHeight = 28, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 6, 0), FontSize = 12.5 };
        SetCompactCaption(button, text);
        return button;
    }

    private static void SetCompactCaption(Button button, string text)
    {
        string caption = text.StartsWith(UiText.T("取消"), StringComparison.Ordinal) ? UiText.T("取消") :
            text.StartsWith(UiText.T("删除"), StringComparison.Ordinal) ? UiText.T("删除") : text.Split(' ')[0];
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextProperty, caption);
        button.ContentTemplate = new DataTemplate { VisualTree = label };
        button.ToolTip = text;
        AutomationProperties.SetName(button, text);
        if (Application.Current?.TryFindResource("GhostButton") is Style style) button.Style = style;
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Content = text, MinHeight = 30, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(2, 2, 4, 2), FontSize = 13 };
        button.Click += (_, _) => action();
        return button;
    }
    private static Button CommandButton(string text, ICommand command) => new() { Content = text, Command = command, MinHeight = 34, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(2, 3, 4, 3), FontSize = 13 };

    /// <summary>Routes keyboard focus into the editable part so typed values are visible and committed.</summary>
    private static void EnsureEditableCombo(ComboBox box)
    {
        void Wire()
        {
            if (box.Template.FindName("PART_EditableTextBox", box) is not TextBox editor) return;
            box.GotKeyboardFocus += (_, _) =>
            {
                if (!box.IsEditable) return;
                editor.Focus();
                editor.SelectAll();
            };
        }
        box.Loaded += (_, _) => { box.ApplyTemplate(); Wire(); };
    }
    private static ComboBox NumberCombo(double[] values, double value, double width)
    {
        var combo = new ComboBox { IsEditable = true, Width = Math.Max(76, width), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 0) };
        foreach (var number in values) combo.Items.Add(number.ToString(CultureInfo.InvariantCulture));
        combo.Text = value.ToString(CultureInfo.InvariantCulture);
        return combo;
    }
}









