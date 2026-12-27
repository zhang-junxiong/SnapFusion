using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.Infrastructure;
using static SnapFusion.App.Diagnostics.SecondaryWindowProbe;

namespace SnapFusion.App.Diagnostics;

internal static class InterfaceLayoutProbe
{
    internal static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("EVIDENCE_EXISTS");
        Directory.CreateDirectory(directory);
        var checks = new Dictionary<string, bool>(); string? failure = null;
        try
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                string data = Path.Combine(directory, theme, "local-data");
                new AppSettingsStore(Path.Combine(data, "config.json")).Save(new()
                { Theme = theme, CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false,
                    PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, HistoryEnabled = true, RestorePins = false });
                var window = new WorkbenchWindow(false, data) { ShowActivated = false };
                try
                {
                    window.Show(); await window.PersistenceReady;
                    foreach (var size in new[] { (1120, 820), (683, 360) })
                    {
                        window.MinWidth = window.MinHeight = 0; window.Width = size.Item1; window.Height = size.Item2;
                        window.NavigateTo(WorkbenchPage.Settings); await Idle();
                        var tabs = Children<TabControl>(window).Single();
                        for (int tab = 0; tab < tabs.Items.Count; tab++)
                        {
                            tabs.SelectedIndex = tab; await Idle();
                            string key = $"{theme}-{size.Item1}x{size.Item2}-settings-{tab}";
                            checks[key + "-footer"] = Children<Button>(window).Where(b => Equals(b.Content, "保存设置") || Equals(b.Content, "取消")).All(b => Visible(b, window));
                            var pageScroll = (ScrollViewer)((TabItem)tabs.SelectedItem).Content;
                            var pageContent = (FrameworkElement)pageScroll.Content;
                            checks[key + "-body"] = tabs.ActualHeight >= 80 && pageScroll.ViewportWidth + .5 >= pageContent.ActualWidth + pageContent.Margin.Left + pageContent.Margin.Right;
                            bool reachable = true;
                            foreach (var input in Children<TextBox>(tabs).Where(t => t.IsVisible && !t.AcceptsReturn).ToArray())
                            {
                                input.BringIntoView(); await Idle();
                                reachable &= Visible(input, window) && input.ActualHeight >= 28 && input.ActualHeight <= 38;
                            }
                            checks[key + "-input-size-and-reach"] = reachable;
                            if (tab == tabs.Items.Count - 1)
                            {
                                var choice = Children<ComboBox>(pageContent).Single(c => AutomationProperties.GetName(c) == "颜色模式");
                                var sample = Children<Border>(pageContent).Single(c => AutomationProperties.GetName(c) == "快捷工具栏主题预览");
                                var original = choice.SelectedItem;
                                var appBrush = Application.Current.FindResource("BackgroundBrush");
                                bool isolated = true;
                                foreach (string name in new[] { "深色", "浅色", "跟随系统" })
                                {
                                    choice.SelectedItem = choice.Items.Cast<object>().Single(item => item.ToString() == name);
                                    await Idle();
                                    isolated &= ReferenceEquals(appBrush, Application.Current.FindResource("BackgroundBrush"))
                                        && sample.Background is SolidColorBrush brush && ReferenceEquals(brush, sample.Resources["BackgroundBrush"])
                                        && (name == "跟随系统" || (brush.Color.R < 128) == (name == "深色"));
                                }
                                choice.SelectedItem = original; await Idle();
                                checks[key + "-isolated-theme-preview"] = isolated && Visible(choice, window) && Visible(sample, window);
                            }
                            foreach (var scroll in Children<ScrollViewer>(tabs)) scroll.ScrollToTop();
                            await Idle(); Snapshot(window, Path.Combine(directory, key + ".png"));
                        }
                        window.NavigateTo(WorkbenchPage.History); await Idle(); await window.HistoryPage!.RefreshPageAsync(); await Idle();
                        string emptyKey = $"{theme}-{size.Item1}x{size.Item2}-history-empty";
                        checks[emptyKey + "-message"] = Children<StackPanel>(window).Any(p => AutomationProperties.GetName(p) == "历史空状态" && Visible(p, window));
                        checks[emptyKey + "-no-irrelevant-actions"] = !Children<Button>(window).Any(b => b.IsVisible && Equals(b.Content, "保存标签"));
                        Snapshot(window, Path.Combine(directory, emptyKey + ".png"));
                        var extensions = new DataExtensionsWindow(Path.Combine(data, "extensions"), _ => false, () => false) { ShowActivated = false };
                        try
                        {
                            extensions.Show(); await extensions.PendingOperation;
                            extensions.WorkAreaSizing.Apply(new(0, 0, size.Item1, size.Item2), 1); await Idle();
                            string key = $"{theme}-{size.Item1}x{size.Item2}-extensions";
                            checks[key + "-list"] = Children<ListBox>(extensions).Single().ActualHeight >= 80;
                            checks[key + "-actions"] = Children<Button>(extensions).Where(b => b.Content is string).All(b => Visible(b, extensions));
                            Snapshot(extensions, Path.Combine(directory, key + ".png"));
                            string description = new('详', 500);
                            new LocalDataExtensionStore(Path.Combine(data, "extensions")).Import(new DataExtensionManifest
                            {
                                SchemaVersion = 1, Id = "probe.layout", Name = "布局检查预设", License = new string('许', 120),
                                Source = new string('源', 300), Description = description,
                                OutputStyle = new() { Padding = 24, BackgroundColor = "#FFFFFF", BorderWidth = 1, BorderColor = "#D8DEE4" }
                            }, replaceExisting: true);
                            await extensions.ReloadAsync(); await Idle();
                            var catalog = Children<ListBox>(extensions).Single();
                            var detailScroll = Children<ScrollViewer>(extensions).Single(s => s.Content is TextBlock t && t.Text.Contains(description, StringComparison.Ordinal));
                            checks[key + "-populated-list-and-details"] = catalog.Items.Count == 1 && catalog.ActualHeight >= 80 && Visible(catalog, extensions)
                                && detailScroll.ViewportHeight >= 40 && Visible(detailScroll, extensions);
                            detailScroll.ScrollToBottom(); await Idle();
                            checks[key + "-populated-actions-and-scroll"] = Children<Button>(extensions).Where(b => b.Content is string).All(b => Visible(b, extensions))
                                && Math.Abs(detailScroll.VerticalOffset - detailScroll.ScrollableHeight) < .5;
                            detailScroll.ScrollToTop(); await Idle();
                            Snapshot(extensions, Path.Combine(directory, key + "-populated.png"));
                        }
                        finally { extensions.Close(); await extensions.CleanupTask; }
                    }
                }
                finally { await window.CloseSessionAsync(); }
            }
        }
        catch (Exception error) { failure = error.ToString(); }
        bool passed = failure is null && checks.Count == 100 && checks.Values.All(v => v);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(new
        { passed, failure, checks, scope = "Six settings categories, empty history and local extensions including long selected metadata; two themes/two sizes; isolated data, no system settings changes or physical input." }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
}
