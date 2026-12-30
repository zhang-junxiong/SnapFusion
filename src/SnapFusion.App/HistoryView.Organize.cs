using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

internal sealed partial class HistoryView
{
    private readonly Button batchMore = new() { Content = UiText.T("更多"), Padding = new(7, 3, 7, 3), Margin = new(0) };
    private readonly Dictionary<Guid, Image> thumbnails = [];
    internal bool HasDrafts => tagDrafts.Count > 0;

    private void ShowDraftStatus()
    {
        tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundBrush");
        tagFeedback.Text = Selected is { } row && tagDrafts.ContainsKey(row.Id)
            ? "待保存 · 切换图片会保留本次草稿" : "";
    }

    private static string[] ParseTags(string input) => input.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(value => value.Trim()).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal async Task<bool> ResolveDraftsAsync()
    {
        if (!HasDrafts) return true;
        if (busy) return false;
        var choice = MessageBox.Show(Window.GetWindow(this), $"有 {tagDrafts.Count} 条历史标签尚未保存。保存后再退出吗？\n选择“否”会放弃未保存的标签。",
            "保存历史标签", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (choice != MessageBoxResult.Yes) return choice == MessageBoxResult.No;
        await GuardAsync(async () =>
        {
            foreach (var (id, text) in tagDrafts.ToArray())
            {
                try
                {
                    await service.ReadAsync(repo =>
                    {
                        if (repo.Get(id) is { } row) repo.UpdateMetadata(id, row.Favorite, ParseTags(text));
                        return true;
                    }, lifetime.Token);
                    if (tagDrafts.GetValueOrDefault(id) == text) tagDrafts.Remove(id);
                }
                catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
                { log.Write(DiagnosticEventCode.HistoryWriteFailed, error); }
            }
            ShowDraftStatus();
        });
        if (HasDrafts && !closed)
            MessageBox.Show(Window.GetWindow(this), "部分标签未保存，请检查长度、数量和存储权限。草稿仍然保留。", UiText.T("历史记录"));
        return !HasDrafts;
    }

    private void AddBatchMenu(Panel host)
    {
        var menu = new ContextMenu { PlacementTarget = batchMore, Placement = PlacementMode.Bottom };
        var export = new MenuItem { Header = UiText.T("导出勾选图片…") };
        var tag = new MenuItem { Header = UiText.T("为勾选项添加标签…") };
        menu.Items.Add(export); menu.Items.Add(tag);
        batchMore.ToolTip = "导出勾选的合成图或批量添加标签";
        AutomationProperties.SetName(batchMore, UiText.T("更多批量操作"));
        batchMore.Click += (_, _) => menu.IsOpen = true;
        batchMore.ContextMenu = menu;
        export.Click += async (_, _) => await GuardAsync(async () =>
        {
            var dialog = new OpenFolderDialog { Title = $"导出 {checkedEntries.Count} 张合成图到文件夹" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true && !closed)
                await ExportBatchAsync(dialog.FolderName);
        });
        tag.Click += async (_, _) => await GuardAsync(async () =>
        {
            var field = new TextBox { MaxLength = 64, MinWidth = 258, Margin = new(0, 8, 0, 8) };
            var dialog = CreateDialog("批量添加标签", out var panel);
            panel.Children.Add(UiLayout.Text($"为 {checkedEntries.Count} 条勾选记录添加一个标签，保留已有标签。"));
            panel.Children.Add(new Label { Content = UiText.T("标签名称"), Target = field });
            panel.Children.Add(field);
            var apply = DialogActions(dialog, panel, "添加标签");
            apply.IsEnabled = false;
            field.TextChanged += (_, _) => apply.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
            dialog.Loaded += (_, _) => field.Focus();
            if (dialog.ShowDialog() == true && !closed) await TagBatchAsync(field.Text.Trim());
        });
        host.Children.Add(batchMore);
    }

    private Button CreateItemMenu(Button remove)
    {
        var more = new Button { Content = "···", ToolTip = UiText.T("整理当前图片"), Visibility = Visibility.Collapsed,
            MinWidth = 28, Margin = new(0, 0, 0, 4), Style = UiTheme.Style("GhostButton") };
        AutomationProperties.SetName(more, UiText.T("整理当前图片"));
        more.Click += (_, _) =>
        {
            if (Selected is not { } row) return;
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            var edit = new MenuItem { Header = tagDrafts.ContainsKey(row.Id) ? UiText.T("编辑标签（待保存）…") : UiText.T("编辑标签…") };
            edit.Click += async (_, _) =>
            {
                if (Selected?.Id != row.Id || busy || closed) return;
                var dialog = CreateDialog("编辑历史标签", out var panel);
                var box = new TextBox { Text = tags.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    Height = 104, MaxLength = tags.MaxLength, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                panel.Children.Add(new Label { Content = UiText.T("每行一个标签，最多 16 个"), Target = box });
                panel.Children.Add(box);
                DialogActions(dialog, panel, UiText.T("保存标签")).Style = UiTheme.Style("PrimaryButton");
                dialog.Loaded += (_, _) => box.Focus();
                if (dialog.ShowDialog() != true || closed || Selected?.Id != row.Id) return;
                tags.Text = box.Text;
                await GuardAsync(SaveTagsAsync);
            };
            menu.Items.Add(edit);
            void Link(Button button, string title)
            {
                var item = new MenuItem { Header = title, IsEnabled = button.IsEnabled };
                item.Click += (_, _) =>
                {
                    if (!closed && Selected?.Id == row.Id && button.IsEnabled)
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                menu.Items.Add(item);
            }
            if (row.HasEditableData && restoreEditable.Visibility == Visibility.Visible) Link(restoreEditable, UiText.T("恢复原图和标注"));
            if (favoriteButton.Visibility != Visibility.Visible) Link(favoriteButton, row.Favorite ? "取消收藏" : "收藏");
            Link(removalButton, row.RemovedAtUtc is null ? UiText.T("从列表移除") : "恢复到列表");
            menu.Items.Add(new Separator());
            Link(remove, "永久删除内部副本…");
            menu.IsOpen = true;
        };
        return more;
    }

    private Window CreateDialog(string title, out StackPanel panel)
    {
        panel = new StackPanel { Margin = new(18) };
        var owner = Window.GetWindow(this);
        return new Window
        {
            Title = title, Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(458, Math.Max(340, owner.ActualWidth - 24)), SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(260, owner.ActualHeight - 16),
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
    }

    private static Button DialogActions(Window dialog, Panel panel, string caption)
    {
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var cancel = new Button { Content = UiText.T("取消"), IsCancel = true };
        var confirm = new Button { Content = caption };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel); actions.Children.Add(confirm); panel.Children.Add(actions);
        dialog.Loaded += (_, _) => cancel.Focus();
        return confirm;
    }

    private bool ConfirmRemoval(IReadOnlyList<HistoryEntry> selected)
    {
        int here = selected.Count(row => entries.ContainsKey(row.Id));
        int stars = selected.Count(row => row.Favorite);
        var dialog = CreateDialog("批量删除历史记录", out var panel);
        panel.Children.Add(UiLayout.PageTitle($"永久删除 {selected.Count} 条历史？"));
        panel.Children.Add(UiLayout.Text($"本页 {here} 条 · 其他页 {selected.Count - here} 条 · 其中已收藏 {stars} 条"));
        var examples = new WrapPanel { Margin = new(0, 8, 0, 8) };
        foreach (var entry in selected.OrderByDescending(row => thumbnails.ContainsKey(row.Id)).Take(3))
        {
            var tile = new StackPanel { Width = 120 };
            if (thumbnails.GetValueOrDefault(entry.Id)?.Source is { } image)
                tile.Children.Add(new Image { Width = 108, Height = 56, Source = image, Stretch = Stretch.Uniform });
            tile.Children.Add(UiLayout.Caption(entry.CapturedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss")));
            tile.Children.Add(UiLayout.Caption($"{entry.Width} × {entry.Height}"));
            examples.Children.Add(tile);
        }
        panel.Children.Add(examples);
        panel.Children.Add(UiLayout.Text("将删除内部图片、可编辑原图、标注及文字索引，无法通过重建历史恢复。外部导出文件、剪贴板和独立贴图会保留。"));
        DialogActions(dialog, panel, "永久删除").Style = UiTheme.Style("DangerButton");
        return dialog.ShowDialog() == true;
    }

    internal async Task ExportBatchAsync(string folder)
    {
        if (SearchPending || checkedEntries.Count == 0 || closed) return;
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string store = Path.TrimEndingDirectorySeparator(service.StorePath);
        if (target.Equals(store, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(store + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { SetBatchFeedback("请选择历史数据目录以外的文件夹。"); return; }
        int saved = 0, failed = 0;
        var token = lifetime.Token;
        foreach (var row in checkedEntries.Values.ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var bytes = await service.ReadAsync(r => r.ReadPng(row.Id, token), token);
                var file = Path.Combine(target, $"SnapFusion-{row.CapturedAtUtc.LocalDateTime:yyyyMMdd-HHmmss}-{row.Id:N}.png");
                var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                        await fs.WriteAsync(bytes, token);
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, file, overwrite: false);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                saved++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidDataException)
            { failed++; }
            SetBatchFeedback($"已导出 {saved} 张 · 跳过或失败 {failed} 张 · 已有文件不会覆盖");
        }
    }

    internal async Task TagBatchAsync(string value)
    {
        if (SearchPending || checkedEntries.Count == 0 || closed || string.IsNullOrWhiteSpace(value)) return;
        int saved = 0, skipped = 0;
        foreach (var id in checkedEntries.Keys.ToArray())
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (tagDrafts.ContainsKey(id)) { skipped++; continue; }
            try
            {
                await service.ReadAsync(repo =>
                {
                    var row = repo.Get(id) ?? throw new KeyNotFoundException();
                    return repo.UpdateMetadata(id, row.Favorite, row.Tags.Append(value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                }, lifetime.Token);
                saved++;
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            { log.Write(DiagnosticEventCode.HistoryWriteFailed, e); skipped++; }
        }
        await RefreshAsync();
        SetBatchFeedback($"已处理 {saved} 条 · 跳过或失败 {skipped} 条。未保存草稿的记录会跳过。");
    }
}
