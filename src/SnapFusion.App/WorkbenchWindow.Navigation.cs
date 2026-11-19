using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SnapFusion.App;

internal enum WorkbenchPage { Home, History, Pins, Tools, Settings }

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
        WorkbenchPage.History => "历史记录", WorkbenchPage.Pins => "贴图管理",
        WorkbenchPage.Tools => "工具箱", WorkbenchPage.Settings => "偏好设置", _ => "工作台"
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
        foreach (var (key, content) in pages)
            content.Visibility = key == page ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, button) in pageButtons)
        {
            if (key == page) button.SetResourceReference(Control.BackgroundProperty, "SelectionBrush");
            else button.SetCurrentValue(Control.BackgroundProperty, Brushes.Transparent);
            button.SetResourceReference(Control.ForegroundProperty, key == page ? "PrimaryBrush" : "ForegroundBrush");
            button.FontWeight = key == page ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, key == page ? "当前页面" : "");
        }
        Title = "SnapFusion · " + (page == WorkbenchPage.Home ? "截图工作台" : PageTitle(page));
        refreshShell?.Invoke();
    }

    private FrameworkElement BuildToolbox(WrapPanel tools)
    {
        var content = new StackPanel { Margin = new Thickness(28) };
        content.Children.Add(new TextBlock { Text = "工具箱", FontSize = 26, FontWeight = FontWeights.SemiBold });
        tools.Margin = new Thickness(0, 20, 0, 0);
        content.Children.Add(tools);
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        return scroll;
    }

    private Button AddToolCard(Panel panel, string command, string title, string description, string icon, Func<Task> action)
    {
        var button = AddButton(panel, command, action);
        button.Width = 250; button.MinHeight = 112; button.Margin = new Thickness(0, 0, 16, 16);
        button.Padding = new Thickness(18); button.HorizontalContentAlignment = HorizontalAlignment.Left;
        UiTheme.SetButtonIcon(button, icon);
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var heading = new FrameworkElementFactory(typeof(TextBlock));
        heading.SetValue(TextBlock.TextProperty, title); heading.SetValue(TextBlock.FontSizeProperty, 16d);
        heading.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); stack.AppendChild(heading);
        var caption = new FrameworkElementFactory(typeof(TextBlock));
        caption.SetValue(TextBlock.TextProperty, description); caption.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        caption.SetValue(FrameworkElement.WidthProperty, 174d);
        caption.SetValue(TextBlock.FontSizeProperty, 12d); caption.SetValue(TextBlock.MarginProperty, new Thickness(0, 8, 0, 0));
        caption.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); stack.AppendChild(caption);
        button.ContentTemplate = new DataTemplate { VisualTree = stack };
        button.ToolTip = description; return button;
    }
}
