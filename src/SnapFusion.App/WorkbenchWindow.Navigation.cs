using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal enum WorkbenchPage { Home, History, Pins, Tools, Settings, Recording, Updates }

public sealed partial class WorkbenchWindow
{
    private readonly Grid pageHost = new();
    private readonly Dictionary<WorkbenchPage, FrameworkElement> pages = [];
    private readonly Dictionary<WorkbenchPage, Button> pageButtons = [];
    private readonly DockPanel historyHost = new();
    private readonly DockPanel pinsHost = new();
    private readonly DockPanel settingsHost = new();
    private SettingsView? settingsPage;
    private FrameworkElement? historyPageActions, pinPageActions, settingsPageActions;
    internal WorkbenchPage CurrentPage { get; private set; }
    internal HistoryView? HistoryPage => historyPage;
    internal PinManagementView? PinsPage => pinManagementPage;
    internal FrameworkElement ActivePageContent => pages[CurrentPage];

    private void RegisterPage(WorkbenchPage page, FrameworkElement content)
    {
        pages.Add(page, content);
        content.Visibility = page == WorkbenchPage.Home ? Visibility.Visible : Visibility.Collapsed;
        pageHost.Children.Add(content);
        AutomationProperties.SetName(content, PageTitle(page) + "页面");
    }

    private static string PageTitle(WorkbenchPage page) => page switch
    {
        WorkbenchPage.History => UiText.T("历史记录"), WorkbenchPage.Pins => UiText.T("贴图管理"),
        WorkbenchPage.Tools => UiText.T("工具箱"), WorkbenchPage.Settings => UiText.T("偏好设置"), WorkbenchPage.Recording => UiText.T("屏幕录制"),
        WorkbenchPage.Updates => UiText.T("软件更新"), _ => UiText.T("工作台")
    };

    internal void NavigateTo(WorkbenchPage page)
    {
        if (exiting || settingsPage?.IsSaving == true) return;
        switch (page)
        {
            case WorkbenchPage.History: OpenHistory(); break;
            case WorkbenchPage.Pins: OpenPinManagement(); break;
            case WorkbenchPage.Settings: OpenSettings(); break;
            default: SelectPage(page); break;
        }
    }

    private void SelectPage(WorkbenchPage page)
    {
        if (exiting || settingsPage?.IsSaving == true) return;
        CurrentPage = page;
        UpdateDraftEntry();
        longOcr.Visibility = page == WorkbenchPage.Home && hasLongImage ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, content) in pages)
            content.Visibility = key == page ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, button) in pageButtons)
        {
            if (key == page) button.SetResourceReference(Control.BackgroundProperty, "SelectionBrush");
            else button.SetCurrentValue(Control.BackgroundProperty, Brushes.Transparent);
            button.SetResourceReference(Control.ForegroundProperty, key == page ? "PrimaryBrush" : "ForegroundBrush");
            button.FontWeight = key == page ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, key == page ? UiText.T("当前页面") : "");
        }
        Title = "SnapFusion · " + (page == WorkbenchPage.Home ? UiText.T("截图工作台") : PageTitle(page));
        refreshShell?.Invoke();
    }

    private FrameworkElement BuildToolbox(WrapPanel tools)
    {
        var content = new StackPanel { Margin = new Thickness(20, 16, 8, 12) };
        content.Children.Add(UiLayout.PageTitle(UiText.T("工具箱")));
        PrepareTiles(tools);
        content.Children.Add(tools);
        var assistant = new StackPanel { Margin = new Thickness(12, 8, 12, 10) };
        var expand = new Expander
        {
            Header = UiText.T("截图助手 · 草稿、对比、翻译、表格"), Content = assistant,
            Margin = new Thickness(0, 0, 12, 0)
        };
        expand.Expanded += (_, _) => assistant.Dispatcher.InvokeAsync(() => assistant.BringIntoView(),
            System.Windows.Threading.DispatcherPriority.Loaded);
        content.Children.Add(expand);
        assistant.Children.Add(UiLayout.Caption("图片任务使用工作台的当前合成图。翻译只发送核对过的文字。可在确认前取消，本地工具无需密钥。"));
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var task in Enum.GetValues<ScreenshotAiTask>())
        {
            var label = task == ScreenshotAiTask.Translate ? "翻译文字" : ScreenshotAiReviewWindow.TitleFor(task);
            AddButton(actions, label + "…", () => ReviewWorkbenchAiAsync(task));
        }
        AddButton(actions, "配置助手…", () => { OpenSettings(4); return Task.CompletedTask; }, "GhostButton");
        assistant.Children.Add(actions);
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.SizeChanged+=(_,e)=>
        {
            if(!e.HeightChanged)return;
            bool compact=e.NewSize.Height<430;
            foreach(var tile in tools.Children.OfType<Button>())
            {
                tile.MinHeight=compact?68:94;
                tile.Padding=compact?new Thickness(10,5,10,5):new Thickness(14,10,14,10);
                tile.Margin=new Thickness(0,0,12,compact?6:12);
            }
        };
        return scroll;
    }

    private FrameworkElement BuildRecordingPage()
    {
        var body = new StackPanel { Margin = new Thickness(20, 16, 8, 12) };
        body.Children.Add(UiLayout.PageTitle(UiText.T("屏幕录制")));
        var hint = UiLayout.Caption(UiText.T("选择录制范围，再设置帧率和尺寸。录制期间仍可截图。"));
        hint.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(hint);
        var choices = new WrapPanel();
        PrepareTiles(choices);
        AddToolCard(choices, UiText.T("录制区域…"), UiText.T("录制区域"), UiText.T("拖动选择桌面上的一块区域"), "capture", () => StartRecordingAsync(false));
        AddToolCard(choices, UiText.T("录制窗口…"), UiText.T("录制窗口"), UiText.T("选择一个窗口作为录制目标"), "window", () => StartRecordingAsync(true));
        body.Children.Add(choices);
        var recovery = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        AddButton(recovery, "录制恢复…", () => { OpenRecording(null); return Task.CompletedTask; });
        var recoverHint = UiLayout.Caption(UiText.T("查看本机暂存的录制，继续导出 GIF 或 MP4。"));
        recoverHint.VerticalAlignment = VerticalAlignment.Center;
        recoverHint.Margin = new Thickness(4, 0, 0, 4);
        recovery.Children.Add(recoverHint);
        body.Children.Add(recovery);
        return new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static void PrepareTiles(WrapPanel group)
    {
        group.Margin = new Thickness(0, 16, 0, 0);
        group.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width < 1) return;
            group.ItemWidth = Math.Min(448, Math.Floor(e.NewSize.Width / (e.NewSize.Width >= 506 ? 2 : 1)));
        };
    }

    private Button AddToolCard(Panel panel, string command, string title, string description, string icon, Func<Task> action)
    {
        var button = AddButton(panel, command, action, "ToolCard");
        button.MinHeight = 94; button.Margin = new Thickness(0, 0, 12, 12);
        button.Padding = new Thickness(14, 10, 14, 10);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        UiTheme.SetButtonIcon(button, icon);
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var heading = new FrameworkElementFactory(typeof(TextBlock));
        heading.SetValue(TextBlock.TextProperty, title); heading.SetValue(TextBlock.FontSizeProperty, 16d);
        heading.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); stack.AppendChild(heading);
        var caption = new FrameworkElementFactory(typeof(TextBlock));
        caption.SetValue(TextBlock.TextProperty, description); caption.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        caption.SetValue(TextBlock.FontSizeProperty, 12d); caption.SetValue(TextBlock.MarginProperty, new Thickness(0, 5, 0, 0));
        caption.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); stack.AppendChild(caption);
        button.ContentTemplate = new DataTemplate { VisualTree = stack };
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetHelpText(button, description);
        button.ToolTip = description; return button;
    }
}
