using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Globalization;
using System.Windows.Interop;
using System.IO;
using System.Windows.Automation;
using System.Windows.Media;
using SnapFusion.Infrastructure;
using SnapFusion.App.Services;

namespace SnapFusion.App;

public sealed partial class SettingsView : UserControl
{
    public event Action<bool>? CloseRequested;
    public bool IsSaving { get; private set; }
    public void Cancel() { if (!IsSaving) CloseRequested?.Invoke(false); }
    private TabControl? categories;
    private Expander? maintenance;
    internal void DetachToolbar() { if (maintenance is not null) maintenance.Content = null; }
    public void SelectCategory(int index) { if (categories is not null) categories.SelectedIndex = Math.Clamp(index, 0, categories.Items.Count - 1); }
    public SettingsView(AppSettings current, Func<AppSettings, Task<string?>> apply, int initialTab = 0, FrameworkElement? toolbar = null, string? dataDirectory = null)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;

        var layout = new DockPanel { Margin = new Thickness(24) };
        var heading = UiLayout.PageTitle(UiText.T("偏好设置"));
        heading.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom); layout.Children.Add(bottom);
        var message = Help(UiText.T("保存后生效 · Ctrl+Tab 切换分类"));
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var feedback = new ScrollViewer { Content = message, MaxHeight = 52, VerticalAlignment = VerticalAlignment.Center,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = UiText.T("保存设置"), IsDefault = true, Style = UiTheme.Style("PrimaryButton") };
        var cancel = new Button { Content = UiText.T("取消") };
        buttons.Children.Add(save); buttons.Children.Add(cancel);
        cancel.Click += (_, _) => { if (!IsSaving) CloseRequested?.Invoke(false); };
        DockPanel.SetDock(buttons, Dock.Right); bottom.Children.Add(buttons); bottom.Children.Add(feedback);
        var tabs = new TabControl { Style = UiTheme.Style("SettingsTabs") }; categories = tabs; layout.Children.Add(tabs);

        StackPanel Page(string title)
        {
            var content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
            // TabItem selection styles must not leak into the page through the
            // logical inheritance tree (the visual ContentPresenter is insufficient).
            content.SetValue(System.Windows.Documents.TextElement.FontWeightProperty, FontWeights.Normal);
            content.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "ForegroundBrush");
            var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            scroll.ScrollChanged += (_, _) => content.Width = Math.Max(0, Math.Min(860, scroll.ViewportWidth - content.Margin.Right));
            tabs.Items.Add(new TabItem { Header = title, Content = scroll });
            return content;
        }
        var capture = Page(UiText.T("截图"));
        var border = Check(UiText.T("窗口选择包含系统调整边框"), current.IncludeWindowBorders);
        border.ToolTip = UiText.T("关闭时按可见边缘选择；开启时包含系统调整窗口大小的外边框。");
        capture.Children.Add(border);
        var snap = Check(UiText.T("手动框选靠近已识别边缘时吸附（按住 Alt 暂停）"), current.SnapToEdges);
        capture.Children.Add(snap);
        capture.Children.Add(Help(UiText.T("F2 细选控件，Ctrl+F2 直接按冻结画面细选。选区开始移动后停止识别。")));
        capture.Children.Add(new TextBlock { Text = UiText.T("窗口阴影 / 边缘外扩"), FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 0, 6) });
        var shadowEdges = new WrapPanel();
        TextBox ShadowEdge(string label, int value)
        {
            var input = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 68, MaxLength = 3 };
            AutomationProperties.SetName(input, UiText.T("窗口阴影外扩") + label);
            UiLayout.Field(shadowEdges, label, input);
            return input;
        }
        TextBox[] shadowInputs = [ShadowEdge(UiText.T("左"), current.WindowShadowLeft), ShadowEdge(UiText.T("上"), current.WindowShadowTop),
            ShadowEdge(UiText.T("右"), current.WindowShadowRight), ShadowEdge(UiText.T("下"), current.WindowShadowBottom)];
        var clearShadow = new Button { Content = UiText.T("不外扩"), Margin = new(0, 18, 0, 8), VerticalAlignment = VerticalAlignment.Center };
        clearShadow.Click += (_, _) => { foreach (var input in shadowInputs) input.Text = "0"; };
        shadowEdges.Children.Add(clearShadow); capture.Children.Add(shadowEdges);
        capture.Children.Add(Help(UiText.T("每边 0–512 像素，0 表示不外扩。")));
        capture.Children.Add(UiLayout.Details("外扩范围说明", Help("仅扩展顶层窗口选区，不补绘被遮挡内容。子窗口、自由拖选、滚动与录制区域不外扩；确认前可在预览中核对。")));
        var autoNumber = Check(UiText.T("保存截图时默认文件名自动编号（默认关闭）"), current.AutoNumberFiles);
        autoNumber.ToolTip = "文件名末尾添加递增序号，例如 SnapFusion-20261112-093000-0001.png。取消保存可能留下空号。";
        capture.Children.Add(autoNumber);
        var scale = new ComboBox { ItemsSource = Enumerable.Range(2, 15), SelectedItem = current.MagnifierScale, Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        var selectionFields = new WrapPanel();
        UiLayout.Field(selectionFields, UiText.T("放大镜倍率(_M)"), scale);
        capture.Children.Add(selectionFields);
        var aspectChoices = new[] { new AspectChoice(UiText.T("1:1 · 正方形"), 1, 1), new AspectChoice("4:3", 4, 3), new AspectChoice("16:9", 16, 9), new AspectChoice(UiText.T("自定义"), 0, 0) };
        var aspect = new ComboBox { ItemsSource = aspectChoices, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(aspect, UiText.T("Shift 拖动固定比例"));
        var aspectWidth = new TextBox { Text = current.CaptureAspectWidth.ToString(CultureInfo.InvariantCulture), Width = 90, MaxLength = 4 };
        var aspectHeight = new TextBox { Text = current.CaptureAspectHeight.ToString(CultureInfo.InvariantCulture), Width = 90, MaxLength = 4 };
        AutomationProperties.SetName(aspectWidth, UiText.T("固定比例宽"));
        AutomationProperties.SetName(aspectHeight, UiText.T("固定比例高"));
        var customAspect = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var aspectHint = Help(UiText.T("自定义比例的宽、高均为 1–1000。"));
        customAspect.Children.Add(new Label { Content = UiText.T("宽"), Target = aspectWidth }); customAspect.Children.Add(aspectWidth);
        customAspect.Children.Add(new Label { Content = UiText.T("高"), Target = aspectHeight }); customAspect.Children.Add(aspectHeight);
        void UpdateAspect()
        {
            if (aspect.SelectedItem is not AspectChoice selected) return;
            bool custom = selected.Width == 0;
            customAspect.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            aspectHint.Visibility = customAspect.Visibility;
            if (!custom)
            {
                aspectWidth.Text = selected.Width.ToString(CultureInfo.InvariantCulture);
                aspectHeight.Text = selected.Height.ToString(CultureInfo.InvariantCulture);
            }
        }
        aspect.SelectionChanged += (_, _) => UpdateAspect();
        aspect.SelectedItem = aspectChoices.FirstOrDefault(choice => choice.Width == current.CaptureAspectWidth && choice.Height == current.CaptureAspectHeight) ?? aspectChoices[^1];
        UiLayout.Field(selectionFields, UiText.T("Shift 拖动固定比例"), aspect);
        capture.Children.Add(customAspect);
        capture.Children.Add(aspectHint);

        var hotkeys = Page(UiText.T("快捷键"));
        hotkeys.Children.Add(Help(UiText.T("点击“录制”后按下组合键，Esc 取消。F12 不可用。")));
        var defaults = new AppSettings();
        var editors = new List<HotkeyEditor>();
        editors.Add(new HotkeyEditor(UiText.T("截图"), UiText.T("在任何窗口按下即可开始区域 / 窗口截图。"), current.CaptureHotkeyEnabled, current.CaptureModifiers, current.CaptureKey, defaults.CaptureModifiers, defaults.CaptureKey));
        editors.Add(new HotkeyEditor(UiText.T("贴图显示/隐藏"), UiText.T("显示或隐藏全部贴图窗口。"), current.PinVisibilityHotkeyEnabled, current.PinVisibilityModifiers, current.PinVisibilityKey, defaults.PinVisibilityModifiers, defaults.PinVisibilityKey));
        editors.Add(new HotkeyEditor(UiText.T("贴图切换置顶"), UiText.T("切换所有贴图窗口的置顶状态。"), current.PinTopmostHotkeyEnabled, current.PinTopmostModifiers, current.PinTopmostKey, defaults.PinTopmostModifiers, defaults.PinTopmostKey));
        editors.Add(new HotkeyEditor(UiText.T("贴图退出穿透"), UiText.T("让所有贴图窗口重新接收鼠标输入。"), current.PinRecoverHotkeyEnabled, current.PinRecoverModifiers, current.PinRecoverKey, defaults.PinRecoverModifiers, defaults.PinRecoverKey));
        editors.Add(new HotkeyEditor(UiText.T("快截复制"), UiText.T("松开选区后复制，返回之前的应用。"), current.QuickCopyHotkeyEnabled, current.QuickCopyModifiers, current.QuickCopyKey, defaults.QuickCopyModifiers, defaults.QuickCopyKey));
        editors.Add(new HotkeyEditor(UiText.T("剪贴板贴图"), UiText.T("将剪贴板中的图片、文字或颜色贴到桌面。"), current.ClipboardPinHotkeyEnabled, current.ClipboardPinModifiers, current.ClipboardPinKey, defaults.ClipboardPinModifiers, defaults.ClipboardPinKey));
        editors.Add(new HotkeyEditor(UiText.T("框选提字"), UiText.T("松开选区后在本机识别，可直接划词复制或高亮。"), current.QuickTextHotkeyEnabled, current.QuickTextModifiers, current.QuickTextKey, defaults.QuickTextModifiers, defaults.QuickTextKey));
        foreach (var editor in editors) hotkeys.Children.Add(editor.View);
        void RefreshConflicts()
        {
            foreach (var editor in editors)
            {
                var clash = editors.FirstOrDefault(other => !ReferenceEquals(other, editor) && other.Enabled && editor.Enabled
                    && other.Modifiers == editor.Modifiers && other.VirtualKey == editor.VirtualKey);
                editor.SetConflict(clash is null ? null : $"与“{clash.Title}”重复，请换一个组合。");
            }
        }
        foreach (var editor in editors) editor.Changed += RefreshConflicts;
        RefreshConflicts();

        var history = Page(UiText.T("历史与隐私"));
        var sensitive = Check(UiText.T("敏感模式：暂停所有自动内容落盘"), current.SensitiveMode);
        var historyEnabled = Check(UiText.T("将已完成的输出加入本地历史"), current.HistoryEnabled);
        var indexOcr = Check(UiText.T("本地识别历史图片，允许按图中文字搜索"), current.HistoryOcrIndexEnabled);
        indexOcr.ToolTip = "只识别已保存的合成图。开启后补识别已有图片，关闭后清除文字索引。";
        var sourceApp = Check(UiText.T("记录截图来源应用的程序名（默认关闭）"), current.SourceAppEnabled);
        var limit = new TextBox { Text = current.HistoryMaxMiB.ToString(CultureInfo.InvariantCulture), Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        history.Children.Add(sensitive);
        history.Children.Add(Help(UiText.T("暂停新增历史和贴图快照；手动保存不受影响，已有历史不会删除。")));
        history.Children.Add(historyEnabled);
        history.Children.Add(sourceApp);
        history.Children.Add(Help(UiText.T("仅记录程序名，不记录路径或窗口标题。关闭后不再新增，已有记录需单独删除。")));
        history.Children.Add(indexOcr);
        history.Children.Add(Help(UiText.T("仅识别本机历史中的合成图片。关闭后清除文字索引。")));
        history.Children.Add(Help("默认只保存合成图。选择“下次输出保留可编辑原图”会同时保存原图和标注，裁剪、遮挡前内容可恢复。历史保存在本机。"));
        history.Children.Add(new Label { Content = UiText.T("历史容量上限（MiB，128–10240）(_H)"), Target = limit }); history.Children.Add(limit);

        var pins = Page(UiText.T("贴图"));
        var restore = Check(UiText.T("下次启动时恢复退出前的贴图"), current.RestorePins);
        pins.Children.Add(restore);
        pins.Children.Add(Help(UiText.T("定期在本机保存贴图快照。关闭此项或开启敏感模式会清除快照；暂停历史记录不影响贴图恢复。")));
        restore.ToolTip = "每 15 秒检查更新，退出时再次保存。恢复受数量和像素上限限制；恢复后的贴图可接收鼠标输入。敏感模式下不保存或恢复快照。";
        pins.Children.Add(Help("已有贴图与工作台图片独立。要给贴图打码，请右键选择“编辑这张贴图”，完成后点“更新原贴图”。"));

        var general = Page(UiText.T("常规"));
        var startup = Check(UiText.T("登录 Windows 后启动 SnapFusion"), current.StartupEnabled);
        startup.ToolTip = UiText.T("仅为当前 Windows 用户设置启动项。");
        general.Children.Add(startup);
        general.Children.Add(UiLayout.Details(UiText.T("诊断日志内容"), Help("日志保存在本机，仅记录事件码、异常类别与耗时，不含图片、识别文字、剪贴板正文、文件路径或窗口标题。")));

        var appearance = Page(UiText.T("外观"));
        var languages=new[] {new ThemeChoice("简体中文","zh-CN"),new ThemeChoice("繁體中文","zh-TW"), new ThemeChoice("English","en-US")};
        var language=new ComboBox { ItemsSource=languages,DisplayMemberPath="Label",Width=208,HorizontalAlignment=HorizontalAlignment.Left,
            SelectedItem=languages.First(item=>item.Value==current.Language) };
        AutomationProperties.SetName(language,UiText.T("界面语言 / Language"));
        var themeChoices = new[] { new ThemeChoice(UiText.T("浅色"), "Light"), new ThemeChoice(UiText.T("深色"), "Dark"), new ThemeChoice(UiText.T("跟随系统"), "System") };
        var theme = new ComboBox
        {
            ItemsSource = themeChoices, DisplayMemberPath = "Label", Width = 156, HorizontalAlignment = HorizontalAlignment.Left,
            SelectedItem = themeChoices.First(choice => choice.Value == UiTheme.ToSetting(UiTheme.Parse(current.Theme)))
        };
        var themeRow = new WrapPanel();
        UiLayout.Field(themeRow, UiText.T("颜色模式"), theme);
        appearance.Children.Add(themeRow);
        AutomationProperties.SetName(theme, UiText.T("颜色模式"));
        theme.ToolTip = UiText.T("保存后应用到所有窗口；“跟随系统”使用 Windows 的应用主题。");
        appearance.Children.Add(Help(UiText.T("保存后应用到所有窗口。选择“跟随系统”时，颜色会随 Windows 的应用模式变化。")));
        var sample = ThemeSample();
        themeRow.Children.Add(sample);
        appearance.Children.Add(language);
        appearance.Children.Add(Help(UiText.T("重启后生效。英文覆盖常用操作，部分高级提示仍显示简体中文。")));
        void PreviewTheme()
        {
            if (!sample.IsLoaded || theme.SelectedItem is not ThemeChoice choice) return;
            // Scope the actual brushes to this sample until the user saves settings.
            sample.Resources = UiTheme.CreatePalette(UiTheme.Parse(choice.Value));
        }
        theme.SelectionChanged += (_, _) => PreviewTheme();
        sample.Loaded += (_, _) => PreviewTheme();

        // Keep related controls in compact sections instead of one long, unstructured sheet.
        void Group(StackPanel page, params (UIElement Start, string Title)[] groups)
        {
            var children = page.Children.Cast<UIElement>().ToArray(); page.Children.Clear();
            for (int index = 0; index < groups.Length; index++)
            {
                var section = UiLayout.Section(page, UiText.T(groups[index].Title));
                int start = Array.IndexOf(children, groups[index].Start);
                int end = index + 1 == groups.Length ? children.Length : Array.IndexOf(children, groups[index + 1].Start);
                for (int item = start; item < end; item++) section.Children.Add(children[item]);
            }
        }
        UIElement Before(StackPanel page, UIElement item) => page.Children[page.Children.IndexOf(item) - 1];
        Group(capture, (border, "窗口选取"), (autoNumber, "文件命名"), (selectionFields, "选区辅助"));
        var windowOptions = new Expander { Header = UiText.T("高级：窗口边缘与阴影"), Margin = new Thickness(0, 0, 0, 12) };
        var edges = capture.Children[0]; capture.Children.RemoveAt(0); windowOptions.Content = edges;
        var selectionOptions = capture.Children[1]; capture.Children.RemoveAt(1); capture.Children.Insert(0, selectionOptions);
        capture.Children.Add(windowOptions);
        Group(history, (sensitive, "隐私保护"), (historyEnabled, UiText.T("本地历史")), (Before(history, limit), "存储容量"));
        Group(pins, (restore, "贴图恢复")); Group(general, (startup, "启动与诊断"));
        Group(appearance, (themeRow,"界面主题"), (language,"界面语言 / Language"));
        var aiStore = dataDirectory is null ? OpenAiConfigurationStore.ForCurrentUser() : new OpenAiConfigurationStore(dataDirectory);
        var aiSection = UiLayout.Section(general, UiText.T("OpenAI 截图助手"));
        var aiStatus = Help(""); aiSection.Children.Add(aiStatus);
        void RefreshAiStatus() => aiStatus.Text = aiStore.IsConfigured
            ? "已配置。AI 仅在你点击发送后联网；OCR 提字和扫码仍在本机运行。"
            : "未配置。提字和扫码无需密钥。翻译可选择本机 Ollama 或 LM Studio，缺陷草稿等云端功能需配置密钥。";
        RefreshAiStatus();
        var aiConfigure = new Button { Content = UiText.T("配置 OpenAI…"), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(aiConfigure, UiText.T("配置 OpenAI 截图助手"));
        aiConfigure.Click += (_, _) => { OpenAiSettingsDialog.Open(Window.GetWindow(this), aiStore); RefreshAiStatus(); };
        aiSection.Children.Add(aiConfigure);
        if (dataDirectory is not null)
            general.Children.Add(BuildTransfer(current, apply, dataDirectory, tabs, save, cancel, message));
        if (toolbar is not null)
        {
            maintenance = UiLayout.Details(UiText.T("扩展、诊断与退出"), toolbar);
            AutomationProperties.SetAutomationId(maintenance,"Settings.Maintenance");
            general.Children.Add(maintenance);
        }
        foreach (var input in new[] { aspectWidth, aspectHeight, limit })
        { input.Height = 34; input.Padding = new Thickness(8, 3, 8, 3); input.VerticalAlignment = VerticalAlignment.Center; }

        void UpdatePrivacy()
        {
            bool canPersist = sensitive.IsChecked != true;
            historyEnabled.IsEnabled = canPersist; limit.IsEnabled = canPersist;
            restore.IsEnabled = canPersist;
            sourceApp.IsEnabled = indexOcr.IsEnabled = canPersist && historyEnabled.IsChecked == true;
        }
        sensitive.Checked += (_, _) => UpdatePrivacy(); sensitive.Unchecked += (_, _) => UpdatePrivacy(); UpdatePrivacy();
        historyEnabled.Checked += (_, _) => UpdatePrivacy(); historyEnabled.Unchecked += (_, _) => UpdatePrivacy();


        save.Click += async (_, _) =>
        {
            if (IsSaving) return;
            if (scale.SelectedItem is not int selectedScale) { message.Text = "请选择放大镜倍率。"; tabs.SelectedIndex = 0; scale.Focus(); return; }
            int[] shadowValues = new int[4];
            for (int edge = 0; edge < shadowInputs.Length; edge++)
            {
                if (!int.TryParse(shadowInputs[edge].Text, NumberStyles.None, CultureInfo.InvariantCulture, out shadowValues[edge]) ||
                    shadowValues[edge] is < 0 or > 512)
                {
                    windowOptions.IsExpanded = true;
                    message.Text = "窗口阴影边缘的外扩应为 0–512 的整数（物理像素）。";
                    tabs.SelectedIndex = 0; shadowInputs[edge].Focus(); return;
                }
            }
            if (!int.TryParse(aspectWidth.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int selectedAspectWidth) || selectedAspectWidth is < 1 or > 1000)
            {
                message.Text = "固定比例的宽应为 1–1000 的整数。"; tabs.SelectedIndex = 0; aspectWidth.Focus(); return;
            }
            if (!int.TryParse(aspectHeight.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int selectedAspectHeight) || selectedAspectHeight is < 1 or > 1000)
            {
                message.Text = "固定比例的高应为 1–1000 的整数。"; tabs.SelectedIndex = 0; aspectHeight.Focus(); return;
            }
            if (!int.TryParse(limit.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maximum) || maximum is < 128 or > 10240)
            {
                message.Text = "历史容量应为 128–10240 MiB。"; tabs.SelectedIndex = 2; limit.Focus(); return;
            }
            var changed = current with
            {
                CaptureHotkeyEnabled = editors[0].Enabled, CaptureKey = editors[0].VirtualKey, CaptureModifiers = editors[0].Modifiers,
                PinVisibilityHotkeyEnabled = editors[1].Enabled, PinVisibilityKey = editors[1].VirtualKey, PinVisibilityModifiers = editors[1].Modifiers,
                PinTopmostHotkeyEnabled = editors[2].Enabled, PinTopmostKey = editors[2].VirtualKey, PinTopmostModifiers = editors[2].Modifiers,
                ClipboardPinHotkeyEnabled = editors[5].Enabled, ClipboardPinKey = editors[5].VirtualKey, ClipboardPinModifiers = editors[5].Modifiers,
                QuickTextHotkeyEnabled = editors[6].Enabled, QuickTextKey = editors[6].VirtualKey, QuickTextModifiers = editors[6].Modifiers,
                QuickCopyHotkeyEnabled = editors[4].Enabled, QuickCopyKey = editors[4].VirtualKey, QuickCopyModifiers = editors[4].Modifiers,
                PinRecoverHotkeyEnabled = editors[3].Enabled, PinRecoverKey = editors[3].VirtualKey, PinRecoverModifiers = editors[3].Modifiers,
                IncludeWindowBorders = border.IsChecked == true, SnapToEdges = snap.IsChecked == true, MagnifierScale = selectedScale, AutoNumberFiles = autoNumber.IsChecked == true,
                WindowShadowLeft = shadowValues[0], WindowShadowTop = shadowValues[1],
                WindowShadowRight = shadowValues[2], WindowShadowBottom = shadowValues[3],
                CaptureAspectWidth = selectedAspectWidth, CaptureAspectHeight = selectedAspectHeight,
                HistoryEnabled = historyEnabled.IsChecked == true, SensitiveMode = sensitive.IsChecked == true,
                HistoryMaxMiB = maximum, SourceAppEnabled = sourceApp.IsChecked == true, HistoryOcrIndexEnabled = indexOcr.IsChecked == true,
                RestorePins = restore.IsChecked == true, StartupEnabled = startup.IsChecked == true,
                Language = (language.SelectedItem as ThemeChoice)?.Value ?? current.Language,
                Theme = theme.SelectedItem is ThemeChoice choice ? choice.Value : current.Theme
            };
            try { changed.Validate(); }
            catch (InvalidDataException error) { message.Text = error.Message; tabs.SelectedIndex = 1; return; }
            try
            {
                IsSaving = true; save.IsEnabled = false; cancel.IsEnabled = false; tabs.IsEnabled = false;
                message.Text = "正在应用设置…";
                string? error = await apply(changed);
                if (error is not null) { message.Text = error; return; }
                IsSaving = false;
                CloseRequested?.Invoke(true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                message.Text = "保存未完成，请重试。当前页面保留你的输入。";
            }
            finally { IsSaving = false; save.IsEnabled = true; cancel.IsEnabled = true; tabs.IsEnabled = true; }
        };
        Content = layout;
        tabs.SelectedIndex = Math.Clamp(initialTab, 0, tabs.Items.Count - 1);

        Loaded += (_, _) => tabs.Focus();
        SizeChanged += (_, _) =>
        {
            bool compact = ActualHeight < 450;
            layout.Margin = compact ? new Thickness(12, 8, 12, 4) : new Thickness(20, 16, 20, 10);
            heading.FontSize = compact ? 18 : 22;
            bottom.Margin = new Thickness(0, compact ? 6 : 16, 0, 0);
            feedback.MaxHeight = compact ? 32 : 52;
            tabs.TabStripPlacement = compact ? Dock.Top : Dock.Left;
            if (compact) tabs.ClearValue(StyleProperty); else tabs.Style = UiTheme.Style("SettingsTabs");
        };
    }

    private static Border ThemeSample()
    {
        var content = new StackPanel();
        var title = UiLayout.Caption(UiText.T("快捷工具栏预览"));
        title.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(title);
        var tools = new WrapPanel();
        foreach (string key in new[] { "move", "rectangle", "arrow", "pen", "mosaic", "copy", "pin", "save" })
        {
            var glyph = new System.Windows.Shapes.Path { Data = UiTheme.GeometryFor(key), Width = 17, Height = 17, Stretch = Stretch.Uniform };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, key is "move" or "copy" ? "PrimaryBrush" : "ForegroundBrush");
            var tile = new Border { Child = glyph, CornerRadius = new CornerRadius(6), Width = 32, Height = 32 };
            if (key == "move") tile.SetResourceReference(Border.BackgroundProperty, "SelectionBrush");
            tools.Children.Add(tile);
        }
        var bar = UiLayout.Card(tools, new Thickness(6)); bar.HorizontalAlignment = HorizontalAlignment.Left;
        content.Children.Add(bar);
        var sample = UiLayout.Card(content, new Thickness(8));
        sample.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        sample.IsHitTestVisible = false;
        AutomationProperties.SetName(sample, "快捷工具栏主题预览");
        return sample;
    }

    private static TextBlock Help(string text)
    {
        var help = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 10) };
        help.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        return help;
    }
    private static CheckBox Check(string text, bool value) => new() { Content = text, IsChecked = value, Margin = new Thickness(0, 4, 0, 6) };
    private sealed record ThemeChoice(string Label, string Value) { public override string ToString() => Label; }
    private sealed record AspectChoice(string Label, int Width, int Height) { public override string ToString() => Label; }

    /// <summary>Records a shortcut combination and shows the current binding as key chips.</summary>
    internal sealed class HotkeyEditor
    {
        private readonly CheckBox enabled;
        private readonly Button record;
        private readonly Button reset;
        private readonly StackPanel chips;
        private readonly TextBlock message;
        private readonly Border host;
        private readonly uint defaultModifiers;
        private readonly uint defaultKey;
        private uint modifiers;
        private uint virtualKey;
        private uint pressedModifiers;
        private bool recording;
        private string? conflict;

        public FrameworkElement View { get; }
        public string Title { get; }
        public bool Enabled => enabled.IsChecked == true;
        public uint VirtualKey => virtualKey;
        public uint Modifiers => modifiers;
        public event Action? Changed;

        public HotkeyEditor(string title, string description, bool isEnabled, uint initialModifiers, uint initialVirtualKey,
            uint defaultModifiers, uint defaultVirtualKey, bool showEnabled = true)
        {
            Title = title;
            this.defaultModifiers = defaultModifiers;
            defaultKey = defaultVirtualKey;
            modifiers = initialModifiers;
            virtualKey = initialVirtualKey;

            enabled = new CheckBox { Content = UiText.T("启用"), IsChecked = isEnabled, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(enabled, title + "：启用");
            chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            record = new Button { Content = UiText.T("录制"), Style = UiTheme.Style("GhostButton") };
            AutomationProperties.SetName(record, UiText.T("录制") + title + UiText.T("快捷键"));
            record.ToolTip = UiText.T("点击后按下组合键，Esc 取消");
            reset = new Button { Content = UiText.T("重置"), Style = UiTheme.Style("GhostButton") };
            AutomationProperties.SetName(reset, UiText.T("重置") + title + UiText.T("快捷键"));
            reset.ToolTip = UiText.T("恢复默认组合");
            message = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

            var row = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (showEnabled) row.Children.Add(enabled);
            row.Children.Add(chips);
            row.Children.Add(record);
            row.Children.Add(reset);
            var panel = new StackPanel();
            panel.Children.Add(row);
            panel.Children.Add(message);

            host = new Border { Child = panel, Focusable = true, Padding = new Thickness(0, 2, 0, 2) };
            host.PreviewKeyDown += OnPreviewKeyDown;
            host.PreviewKeyUp += OnPreviewKeyUp;
            host.LostKeyboardFocus += (_, _) => { if (recording && !host.IsKeyboardFocusWithin) StopRecording(false); };
            View = new GroupBox { Header = title, Content = host, ToolTip = description, Margin = new Thickness(0, 0, 0, 2) };

            record.Click += (_, _) => StartRecording();
            reset.Click += (_, _) =>
            {
                StopRecording(false);
                modifiers = this.defaultModifiers; virtualKey = defaultKey;
                RebuildChips(); Changed?.Invoke();
            };
            enabled.Checked += (_, _) => { RebuildChips(); Changed?.Invoke(); };
            enabled.Unchecked += (_, _) => { RebuildChips(); Changed?.Invoke(); };
            RebuildChips();
        }

        public void SetConflict(string? text)
        {
            conflict = text;
            RebuildMessage();
        }

        private void StartRecording()
        {
            pressedModifiers = Mask(Keyboard.Modifiers);
            recording = true;
            RebuildChips();
            RebuildMessage();
            host.Focus();
        }

        private void StopRecording(bool returnFocus = true)
        {
            recording = false;
            pressedModifiers = 0;
            RebuildChips();
            RebuildMessage();
            if (returnFocus) record.Focus();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!recording) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { StopRecording(); return; }
            uint modifier = ModifierBit(key);
            if (modifier != 0)
            {
                pressedModifiers |= modifier;
                RebuildChips();
                return;
            }
            if (key is Key.None or Key.System or Key.ImeProcessed or Key.DeadCharProcessed) return;
            if (key == Key.F12)
            {
                message.Visibility = Visibility.Visible;
                message.Text = "F12 为系统保留键，请按下其他组合，或按 Esc 取消。";
                message.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                return;
            }
            modifiers = Mask(Keyboard.Modifiers) | pressedModifiers;
            virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
            recording = false;
            pressedModifiers = 0;
            RebuildChips();
            RebuildMessage();
            Changed?.Invoke();
            record.Focus();
        }

        private void OnPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (!recording) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            pressedModifiers &= ~ModifierBit(key);
            e.Handled = true;
        }

        private static uint Mask(ModifierKeys modifiers)
        {
            uint mask = 0;
            if ((modifiers & ModifierKeys.Alt) != 0) mask |= 1u;
            if ((modifiers & ModifierKeys.Control) != 0) mask |= 2u;
            if ((modifiers & ModifierKeys.Shift) != 0) mask |= 4u;
            if ((modifiers & ModifierKeys.Windows) != 0) mask |= 8u;
            return mask;
        }
        private static uint ModifierBit(Key key) => key switch
        {
            Key.LeftCtrl or Key.RightCtrl => 2u,
            Key.LeftShift or Key.RightShift => 4u,
            Key.LeftAlt or Key.RightAlt => 1u,
            Key.LWin or Key.RWin => 8u,
            _ => 0u
        };


        private void RebuildChips()
        {
            chips.Children.Clear();
            if (recording) { chips.Children.Add(Chip("按下组合键…", true)); return; }
            if (!Enabled) { chips.Children.Add(Chip("未启用")); return; }
            if ((modifiers & 2u) != 0) chips.Children.Add(Chip("Ctrl"));
            if ((modifiers & 4u) != 0) chips.Children.Add(Chip("Shift"));
            if ((modifiers & 1u) != 0) chips.Children.Add(Chip("Alt"));
            if ((modifiers & 8u) != 0) chips.Children.Add(Chip("Win"));
            chips.Children.Add(Chip(UiTheme.KeyLabel(virtualKey)));
        }

        private void RebuildMessage()
        {
            message.Visibility = recording || conflict is not null ? Visibility.Visible : Visibility.Collapsed;
            if (recording) { message.Text = UiText.T("按下组合键完成录制，Esc 取消。"); message.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); return; }
            if (conflict is not null) { message.Text = conflict; message.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); return; }
            message.Text = string.Empty;
        }

        private static Border Chip(string text, bool accent = false)
        {
            var border = new Border
            {
                Style = UiTheme.Style("KeyChip"),
                Child = new TextBlock { Text = text, FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"), FontSize = 12 }
            };
            if (accent) border.SetResourceReference(Border.BackgroundProperty, "SelectionBrush");
            return border;
        }
    }
}




