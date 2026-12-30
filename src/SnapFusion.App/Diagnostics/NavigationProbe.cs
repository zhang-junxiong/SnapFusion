using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using SnapFusion.Infrastructure;
using static SnapFusion.App.Diagnostics.SecondaryWindowProbe;

namespace SnapFusion.App.Diagnostics;

internal static class NavigationProbe
{
    internal static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("EVIDENCE_EXISTS");
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>(); var shots = new List<string>(); string? failure = null;
        foreach (string theme in new[] { "Light", "Dark" })
        {
            string data = Path.Combine(directory, theme, "local-data");
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
            { Language=UiText.Language, Theme = theme, CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
                PinRecoverHotkeyEnabled = false, HistoryEnabled = true, RestorePins = false });
            var window = new WorkbenchWindow(false, data) { ShowActivated = false };
            try
            {
                window.Show(); await window.PersistenceReady;
                var bitmap = Pattern(); window.SetImage(bitmap); var original = window.Editor;
                window.History.TryEnqueue(Guid.NewGuid(), bitmap, "capture", null); await window.History.DrainAsync();
                window.Pins.Create(bitmap).Topmost = false;
                await Idle(); var hwnd = new WindowInteropHelper(window).Handle;
                int windows = Application.Current.Windows.Count;
                foreach (var size in new[] { (1120, 820), (840, 600), (683, 360) })
                {
                    window.MinWidth = window.MinHeight = 0; window.Width = size.Item1; window.Height = size.Item2;
                    foreach (var page in Enum.GetValues<WorkbenchPage>())
                    {
                        string title = page switch { WorkbenchPage.Home => "工作台", WorkbenchPage.History => "历史记录",
                            WorkbenchPage.Pins => "贴图管理", WorkbenchPage.Tools => "工具箱",
                            WorkbenchPage.Recording => "屏幕录制", WorkbenchPage.Updates => "软件更新", _ => "偏好设置" };
                        var navigation = Children<Button>(window).Single(b => AutomationProperties.GetName(b) == UiText.T(title));
                        navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand; await Idle();
                        string key = $"{theme}-{size.Item1}x{size.Item2}-{page}";
                        checks[key + "-selected"] = window.CurrentPage == page && AutomationProperties.GetItemStatus(navigation) == UiText.T("当前页面")
                            && Children<Button>(window).Count(b => AutomationProperties.GetItemStatus(b) == UiText.T("当前页面")) == 1;
                        checks[key + "-same-window"] = Application.Current.Windows.Count == windows && new WindowInteropHelper(window).Handle == hwnd && window.OwnedWindows.Count == 0;
                        checks[key + "-preserves-editor"] = ReferenceEquals(window.Editor, original);
                        var content = window.ActivePageContent;
                        checks[key + "-full-content-area"] = content.IsVisible && content.ActualHeight >= ((FrameworkElement)window.Content).ActualHeight - 50
                            && content.ActualWidth >= window.ActualWidth - (size.Item1 >= 1000 && page != WorkbenchPage.Home ? 215 : 100);
                        if (page != WorkbenchPage.Home)
                            checks[key + "-no-screenshot-chrome"] = !Children<Button>(window).Any(b => b.IsVisible && Equals(b.Content, UiText.T("区域 / 窗口截图")))
                                && !Children<CheckBox>(window).Any(c => c.IsVisible && c.Content is string s && s.StartsWith(UiText.T("下次输出保留可编辑原图（被遮挡内容可恢复）"),StringComparison.Ordinal));
                        if (page == WorkbenchPage.Tools)
                        {
                            checks[key + "-all-tool-entries-in-view"] = Children<Button>(content).Where(b => b.IsVisible).All(b => Visible(b, window));
                            var tools=Children<Button>(content).Where(b=>b.IsVisible).Select(AutomationProperties.GetName).ToHashSet();
                            checks[key + "-tools-only"] = Children<Button>(content).Count(b => b.IsVisible) == 5 &&
                                tools.SetEquals(new[]{"文字与二维码","屏幕取色","图片对比","问题附件","截图工作流"}.Select(UiText.T))
                                && !Children<Button>(content).Any(b => Equals(b.Content, UiText.T("当前屏幕")) || Equals(b.Content, UiText.T("文件贴图…")) || Equals(b.Content, UiText.T("退出")));
                        }
                        var navigationTargets = Children<Button>(window)
                            .Where(b => new[] { "工作台", "屏幕录制", "历史记录", "贴图管理", "工具箱", "软件更新", "偏好设置" }.Select(UiText.T).Contains(AutomationProperties.GetName(b)))
                            .ToArray();
                        checks[key + "-navigation-reachable"] = navigationTargets.Length == 7 && navigationTargets.All(b => Visible(b, window));
                        if (page == WorkbenchPage.Home)
                        {
                            checks[key + "-capture-and-output-in-view"] = new[] { "区域 / 窗口截图", "重截上次区域", "复制  Ctrl+C", "保存…  Ctrl+S", "贴出当前图" }
                                .All(label => Visible(Children<Button>(content).Single(b => Equals(b.Content, UiText.T(label))), window));
                            var rectangles = navigationTargets.Select(b => b.TransformToAncestor(window).TransformBounds(new Rect(b.RenderSize)))
                                .OrderBy(r => r.Top).ToArray();
                            checks[key + "-navigation-does-not-overlap"] = rectangles.Zip(rectangles.Skip(1), (a, b) => a.Bottom <= b.Top + .5).All(clear => clear);
                        }
                        if (page == WorkbenchPage.History)
                        {
                            var deadline = DateTime.UtcNow.AddSeconds(5);
                            while (Children<ListBox>(content).Single().Items.Count == 0 && DateTime.UtcNow < deadline) await Idle();
                            await Idle();
                            var commands = Children<Button>(content).ToArray();
                            checks[key + "-search-and-batch-in-view"] = new[] { "搜索", "刷新", "批量删除…", "清空选择" }
                                .All(label => Visible(commands.Single(b => Equals(b.Content, UiText.T(label))), window))
                                && Visible(Children<CheckBox>(content).Single(c => Equals(c.Content, UiText.T("全选本页"))), window);
                            var box = Children<CheckBox>(content).Single(c => c.Tag is Guid);
                            var delete = commands.Single(b => Equals(b.Content, UiText.T("批量删除…")));
                            bool separate = !delete.IsEnabled && !box.IsChecked.GetValueOrDefault() &&
                                Children<TextBlock>(content).Any(t => t.Text == UiText.T("正在预览 · 未勾选") && Visible(t, window));
                            box.IsChecked = true; await Idle();
                            checks[key + "-explicit-check-controls-deletion"] = separate && delete.IsEnabled &&
                                Children<TextBlock>(content).Any(t => t.Text == UiText.T("正在预览 · 已勾选") && Visible(t, window));
                            Snapshot(window, Path.Combine(directory, key + "-checked.png"));
                            var switchView = commands.Single(b => Equals(b.Content, UiText.T("缩略图")));
                            switchView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Idle();
                            bool inGallery = Equals(switchView.Content, UiText.T("列表与预览")) && Visible(box, window) && box.IsChecked == true;
                            Snapshot(window, Path.Combine(directory, key + "-gallery.png"));
                            switchView.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Idle();
                            checks[key + "-view-switch-preserves-check"] = inGallery && box.IsChecked == true && delete.IsEnabled &&
                                Visible(switchView, window) && Equals(switchView.Content, UiText.T("缩略图"));
                            box.IsChecked = false; await Idle();
                        }
                        if (page == WorkbenchPage.Settings)
                        {
                            var tabs = Children<TabControl>(content).Single();
                            checks[key + "-settings-categories-reachable"] = tabs.Items.Cast<TabItem>().All(t => Visible(t, window)) && tabs.ActualHeight >= 80;
                            var settingsActions=Children<Button>(content)
                                .Where(b => Equals(b.Content, UiText.T("保存设置")) || Equals(b.Content, UiText.T("取消"))).ToArray();
                            checks[key + "-settings-save-and-cancel-visible"] = settingsActions.Length>=2 && settingsActions.All(b => Visible(b, window));
                        }
                        Snapshot(window, Path.Combine(directory, key + ".png")); shots.Add(key + ".png");
                    }
                }
                window.NavigateTo(WorkbenchPage.History); await Idle();
                var until = DateTime.UtcNow.AddSeconds(10);
                var list = Children<ListBox>(window.HistoryPage!).Single();
                while (list.Items.Count != 1 && DateTime.UtcNow < until) await Idle();
                checks[theme + "-real-history-loaded"] = list.Items.Count == 1;
                checks[theme + "-real-pins-loaded"] = Children<DataGrid>(window.PinsPage!).Single().Items.Count == 1;
                window.NavigateTo(WorkbenchPage.Home); await Idle();
                checks[theme + "-returns-to-editor"] = window.Editor!.IsVisible && ReferenceEquals(window.Editor, original);
            }
            catch (Exception error) { failure = error.ToString(); }
            finally { await window.CloseSessionAsync(); }
            if (failure is not null) break;
        }
        bool passed = failure is null && checks.Count == 306 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, checks, shots, scope = "Real sidebar commands, same main HWND, generated history/pin images, isolated local data; two themes and three sizes. No user profile or clipboard." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
}
