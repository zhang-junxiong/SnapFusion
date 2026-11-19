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
            { Theme = theme, CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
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
                        var navigation = Children<Button>(window).Single(b => AutomationProperties.GetName(b) == title);
                        navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand; await Idle();
                        string key = $"{theme}-{size.Item1}x{size.Item2}-{page}";
                        checks[key + "-selected"] = window.CurrentPage == page && AutomationProperties.GetItemStatus(navigation) == "当前页面"
                            && Children<Button>(window).Count(b => AutomationProperties.GetItemStatus(b) == "当前页面") == 1;
                        checks[key + "-same-window"] = Application.Current.Windows.Count == windows && new WindowInteropHelper(window).Handle == hwnd && window.OwnedWindows.Count == 0;
                        checks[key + "-preserves-editor"] = ReferenceEquals(window.Editor, original);
                        var content = window.ActivePageContent;
                        checks[key + "-full-content-area"] = content.IsVisible && content.ActualHeight >= ((FrameworkElement)window.Content).ActualHeight - 50
                            && content.ActualWidth >= window.ActualWidth - (size.Item1 >= 1000 && page != WorkbenchPage.Home ? 215 : 100);
                        if (page != WorkbenchPage.Home)
                            checks[key + "-no-screenshot-chrome"] = !Children<Button>(window).Any(b => b.IsVisible && Equals(b.Content, "区域 / 窗口截图"))
                                && !Children<CheckBox>(window).Any(c => c.IsVisible && c.Content is string s && s.StartsWith("下次输出"));
                        if (page == WorkbenchPage.Tools)
                        {
                            checks[key + "-tools-only"] = Children<Button>(content).Count(b => b.IsVisible) == 4
                                && !Children<Button>(content).Any(b => Equals(b.Content, "当前屏幕") || Equals(b.Content, "文件贴图…") || Equals(b.Content, "退出"));
                        }
                        var navigationTargets = Children<Button>(window)
                            .Where(b => new[] { "工作台", "屏幕录制", "历史记录", "贴图管理", "工具箱", "软件更新", "偏好设置" }.Contains(AutomationProperties.GetName(b)))
                            .ToArray();
                        checks[key + "-navigation-reachable"] = navigationTargets.Length == 7 && navigationTargets.All(b => Visible(b, window));
                        if (page == WorkbenchPage.Home)
                        {
                            var rectangles = navigationTargets.Select(b => b.TransformToAncestor(window).TransformBounds(new Rect(b.RenderSize)))
                                .OrderBy(r => r.Top).ToArray();
                            checks[key + "-navigation-does-not-overlap"] = rectangles.Zip(rectangles.Skip(1), (a, b) => a.Bottom <= b.Top + .5).All(clear => clear);
                        }
                        if (page == WorkbenchPage.Settings)
                        {
                            var tabs = Children<TabControl>(content).Single();
                            checks[key + "-settings-categories-reachable"] = tabs.Items.Cast<TabItem>().All(t => Visible(t, window)) && tabs.ActualHeight >= 80;
                            checks[key + "-settings-save-and-cancel-visible"] = Children<Button>(content)
                                .Where(b => Equals(b.Content, "保存设置") || Equals(b.Content, "取消")).All(b => Visible(b, window));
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
        bool passed = failure is null && checks.Count == 276 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, checks, shots, scope = "Real sidebar commands, same main HWND, generated history/pin images, isolated local data; two themes and three sizes. No user profile or clipboard." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
}
