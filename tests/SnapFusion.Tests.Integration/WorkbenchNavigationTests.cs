using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using SnapFusion.App;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Fact]
    public Task ClipboardImageRequiresHomeAndReplacementConsent() => WithWindow(async (window, _) =>
    {
        int reads = 0;
        var imported = Fixture();
        window.NavigateTo(WorkbenchPage.Tools);
        await window.PasteImageAsync(() => { reads++; return imported; });
        Assert.Equal(0, reads);
        window.NavigateTo(WorkbenchPage.Home);
        window.SetImage(Fixture());
        var editor = window.Editor!;
        editor.Document.Add(new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(1,1,8,8) });
        await window.PasteImageAsync(() => { reads++; return imported; }, () => false);
        Assert.Same(editor, window.Editor);
        await window.PasteImageAsync(() => { reads++; return imported; }, () => true);
        Assert.NotSame(editor, window.Editor); Assert.Equal(2, reads);
        Assert.Empty(window.Editor!.Document.Items);
    });

    [Theory]
    [InlineData("历史记录", "History")]
    [InlineData("贴图管理", "Pins")]
    [InlineData("工具箱", "Tools")]
    [InlineData("偏好设置", "Settings")]
    public Task SidebarChangesTheMainPageAndPreservesUnsavedAnnotations(string name, string pageName) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); var editor = window.Editor!;
        var item = new AnnotationObject { Kind = AnnotationKind.Text, Text = "保留未保存标注", Bounds = new(2, 2, 20, 10) };
        editor.Document.Add(item);
        var handle = new WindowInteropHelper(window).Handle;
        var navigation = Buttons(window).Single(button => AutomationProperties.GetName(button) == name);
        navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand; await LayoutIdle();
        Assert.Equal(Enum.Parse<WorkbenchPage>(pageName), window.CurrentPage); Assert.Equal(handle, new WindowInteropHelper(window).Handle);
        Assert.Empty(window.OwnedWindows.Cast<Window>()); Assert.Same(editor, window.Editor); Assert.Single(editor.Document.Items);
        Assert.Equal("当前页面", AutomationProperties.GetItemStatus(navigation));
        Assert.Single(Buttons(window), button => AutomationProperties.GetItemStatus(button) == "当前页面");
        Assert.False(Buttons(window).Single(button => Equals(button.Content, "区域 / 窗口截图")).IsVisible);
        window.NavigateTo(WorkbenchPage.Home); await LayoutIdle();
        Assert.True(editor.IsVisible); Assert.Equal(item.Id, Assert.Single(editor.Document.Items).Id);
    });

    [Fact]
    public Task ToolboxUsesTheFullContentAreaAndContainsOnlyTools() => WithWindow(async (window, _) =>
    {
        window.NavigateTo(WorkbenchPage.Tools); await LayoutIdle();
        var content = window.ActivePageContent;
        Assert.True(content.ActualHeight >= ((FrameworkElement)window.Content).ActualHeight - 50);
        string[] expected=["文字与二维码","屏幕取色","图片对比","问题附件","截图工作流"];
        Assert.Equal(expected.Order(),Buttons(content).Where(button=>button.IsVisible)
            .Select(button=>AutomationProperties.GetName(button)).Order());
        Assert.DoesNotContain(Buttons(content), button => Equals(button.Content, "当前屏幕") || Equals(button.Content, "文件贴图…") || Equals(button.Content, "退出"));
        Assert.False(EditableChoice(window).IsVisible);
    });

    [Fact]
    public Task SettingsDraftSurvivesNavigationAndCanBeCanceledAndReopened() => WithWindow(async (window, _) =>
    {
        window.NavigateTo(WorkbenchPage.Settings); await LayoutIdle();
        var page = LayoutChildren<SettingsView>(window).Single();
        var input = LayoutChildren<TextBox>(page).First(); string before = input.Text; input.Text = "17";
        window.NavigateTo(WorkbenchPage.Tools); window.NavigateTo(WorkbenchPage.Settings); await LayoutIdle();
        Assert.Same(page, LayoutChildren<SettingsView>(window).Single()); Assert.Equal("17", input.Text);
        Buttons(page).Single(button => Equals(button.Content, "取消")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(WorkbenchPage.Home, window.CurrentPage);
        window.NavigateTo(WorkbenchPage.Settings); await LayoutIdle();
        var reopened = LayoutChildren<SettingsView>(window).Single(); Assert.NotSame(page, reopened);
        Assert.Equal(before, LayoutChildren<TextBox>(reopened).First().Text);
    });
}
