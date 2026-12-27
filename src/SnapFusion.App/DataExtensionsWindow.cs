using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

/// <summary>Explicit installation and use of data-only presets. Source and license strings are never executed or opened.</summary>
internal sealed class DataExtensionsWindow : Window
{
    private readonly LocalDataExtensionStore store;
    private readonly Func<OutputStylePreset, bool> applyPreset;
    private readonly Func<bool> canApply;
    private readonly ListBox list = new() { DisplayMemberPath = "Manifest.Name", MinHeight = 80 };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 8) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private readonly CheckBox enabled = new() { Content = "启用所选扩展", Margin = new(0, 6, 0, 8) };
    private readonly Button import = Command("导入 JSON…"), remove = Command("移除所选…"), apply = Command("应用到当前图"), refresh = Command("重新读取");
    private readonly CancellationTokenSource lifetime = new();
    private bool busy, updating, loaded, closing, canClose;
    internal Task PendingOperation { get; private set; } = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    internal WindowWorkArea WorkAreaSizing { get; }

    public DataExtensionsWindow(string storePath, Func<OutputStylePreset, bool> applyPreset, Func<bool> canApply)
    {
        store = new(storePath); this.applyPreset = applyPreset; this.canApply = canApply;
        Title = "本地扩展 · SnapFusion"; Width = 640; Height = 680; MinWidth = 420; MinHeight = 360;
        var layout = new DockPanel { Margin = new(20) };
        var heading = new StackPanel(); DockPanel.SetDock(heading, Dock.Top); layout.Children.Add(heading);
        var title = UiLayout.PageTitle("本地扩展");
        title.Margin = new Thickness(0, 0, 0, 12); heading.Children.Add(title);
        UiTheme.SetButtonIcon(import, "open");
        remove.SetResourceReference(ForegroundProperty, "DangerBrush");
        import.ToolTip = "导入背景与边框预设；启用后可应用到当前图片。";
        var commands = new WrapPanel(); commands.Children.Add(import); commands.Children.Add(remove); commands.Children.Add(refresh); heading.Children.Add(commands);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom); layout.Children.Add(bottom);
        var selectionActions = new WrapPanel(); selectionActions.Children.Add(enabled); selectionActions.Children.Add(apply);
        apply.Style=UiTheme.Style("PrimaryButton"); bottom.Children.Add(selectionActions);
        bottom.Children.Add(new ScrollViewer { Content = status, MaxHeight = 52, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        // Keep the catalog and selected manifest beside one another so long
        // metadata cannot consume the list's height in a short work area.
        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36, GridUnitType.Star) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64, GridUnitType.Star) });
        var catalogCard = UiLayout.Card(list,new Thickness(8)); catalogCard.Margin = new(0, 0, 12, 0); body.Children.Add(catalogCard);
        var detailScroll = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var detailCard = UiLayout.Card(detailScroll, new Thickness(12)); Grid.SetColumn(detailCard, 1); body.Children.Add(detailCard);
        layout.Children.Add(body); Content = layout;
        details.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        AutomationProperties.SetName(list, "已导入本地扩展"); AutomationProperties.SetName(enabled, "启用所选扩展");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        list.SelectionChanged += (_, _) => UpdateSelection();
        enabled.Checked += (_, _) => ChangeEnabled(); enabled.Unchecked += (_, _) => ChangeEnabled();
        import.Click += (_, _) => ImportFromAsync(() =>
        {
            var dialog = new OpenFileDialog { Title = "导入数据型扩展", Filter = "数据型扩展 JSON|*.json", Multiselect = false, CheckFileExists = true };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
        remove.Click += (_, _) => RemoveSelectedAsync(); apply.Click += (_, _) => ApplySelected();
        refresh.Click += (_, _) => ReloadAsync();
        Activated += (_, _) => UpdateCommands(); Closing += OnClosing;
        WorkAreaSizing = new WindowWorkArea(this, _ => status.Text = "显示器工作区暂不可用，请调整窗口；扩展内容已保留。");
        ReloadAsync();
    }

    internal Task ReloadAsync() => RunAsync(async () =>
    {
        var items = await Task.Run(store.Load, lifetime.Token);
        Present(items, Selected?.Manifest.Id);
        status.Text = items.Count == 0 ? "暂无扩展。导入后需手动启用。" : "扩展已读取。";
    });

    internal Task ImportFromAsync(Func<string?> chooseFile, Func<DataExtensionManifest, bool>? confirmReplace = null) => RunAsync(async () =>
    {
        string? source = chooseFile();
        lifetime.Token.ThrowIfCancellationRequested();
        if (source is null) { status.Text = "已取消导入。"; return; }
        var manifest = await Task.Run(() => LocalDataExtensionStore.ReadManifest(source), lifetime.Token);
        var current = await Task.Run(store.Load, lifetime.Token);
        bool exists = current.Any(item => item.Manifest.Id == manifest.Id);
        lifetime.Token.ThrowIfCancellationRequested();
        if (exists && !(confirmReplace?.Invoke(manifest) ?? MessageBox.Show(this,
                $"已有 ID 为“{manifest.Id}”的扩展。替换为“{manifest.Name}”？替换后将重新禁用，不改变当前图片。",
                "替换本地扩展", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK))
        { status.Text = "已取消替换，原扩展保留。"; return; }
        await Task.Run(() => store.Import(manifest, exists), lifetime.Token);
        Present(await Task.Run(store.Load), manifest.Id);
        status.Text = "扩展已导入，检查详情后勾选启用。";
    });

    private InstalledDataExtension? Selected => list.SelectedItem as InstalledDataExtension;
    private void ChangeEnabled()
    {
        if (updating || busy || !loaded || Selected is not { } selected) return;
        bool next = enabled.IsChecked == true;
        RunAsync(async () =>
        {
            await Task.Run(() => store.SetEnabled(selected.Manifest.Id, next), lifetime.Token);
            Present(await Task.Run(store.Load), selected.Manifest.Id);
            status.Text = next ? "扩展已启用。点击“应用到当前图”才会改变图片。" : "扩展已禁用；已经应用的编辑可在编辑器撤销。";
        });
    }

    internal Task RemoveSelectedAsync(Func<bool>? confirm = null)
    {
        if (Selected is not { } selected) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (!(confirm?.Invoke() ?? MessageBox.Show(this, $"从本地扩展列表移除“{selected.Manifest.Name}”？当前图片与原始 JSON 文件保留。",
                "移除本地扩展", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)) return;
            lifetime.Token.ThrowIfCancellationRequested();
            await Task.Run(() => store.Remove(selected.Manifest.Id), lifetime.Token);
            Present(await Task.Run(store.Load), null); status.Text = "扩展已移除；当前图片保留。";
        });
    }

    internal bool ApplySelected()
    {
        if (busy || !loaded || closing || Selected is not { Enabled: true } selected || !canApply()) return false;
        try
        {
            // Re-read the catalog so removal or disabling from another owner cannot grant stale permission.
            var current = store.Load().SingleOrDefault(item => item.Manifest.Id == selected.Manifest.Id);
            if (current is not { Enabled: true }) { status.Text = "所选扩展已改变，请重新读取后重试。"; return false; }
            bool applied = applyPreset(current.Manifest.OutputStyle);
            status.Text = applied ? "预设已应用。可在编辑器按 Ctrl+Z 撤销，原图与已有标注保留。" : "预设未应用，请检查当前图片、未提交输入或图片尺寸限制。";
            return applied;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { status.Text = "预设未应用，当前图片保留。" + ErrorMessage(error); return false; }
    }

    private Task RunAsync(Func<Task> action)
    {
        if (busy || closing) return Task.CompletedTask;
        return RegisteredUiOperation.Start(task => PendingOperation = task, async () =>
        {
            busy = true; UpdateCommands();
            try { await action(); }
            catch (OperationCanceledException) { if (!closing) status.Text = "操作已取消，原扩展保留。"; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { if (!closing) status.Text = ErrorMessage(error); }
            finally { busy = false; UpdateSelection(); }
        });
    }

    private static string ErrorMessage(Exception error) => error is InvalidDataException or InvalidOperationException
        ? error.Message + " 原有内容未被清空，请修复后重新读取。"
        : "无法读取或保存本地扩展；原有内容保留，请检查文件占用、目录权限与存储空间后重试。";

    private void Present(IReadOnlyList<InstalledDataExtension> items, string? selectedId)
    {
        loaded = true; list.ItemsSource = items;
        list.SelectedItem = items.FirstOrDefault(item => item.Manifest.Id == selectedId) ?? items.FirstOrDefault();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        updating = true;
        try
        {
            enabled.IsChecked = Selected?.Enabled == true;
            if (Selected is { Manifest: var manifest })
            {
                var style = manifest.OutputStyle;
                details.Text = $"{manifest.Name}\n许可证：{manifest.License}\n来源：{manifest.Source}\n{manifest.Description}\n\n留白 {style.Padding} px · 背景 {style.BackgroundColor ?? "透明"}\n边框 {style.BorderWidth} px · 颜色 {style.BorderColor}";
                details.ToolTip = $"ID：{manifest.Id} · 协议版本：{manifest.SchemaVersion}";
            }
            else { details.Text = "选择扩展查看详情。"; details.ToolTip = null; }
        }
        finally { updating = false; UpdateCommands(); }
    }

    private void UpdateCommands()
    {
        bool available = !busy && !closing;
        refresh.IsEnabled = available; import.IsEnabled = available && loaded;
        list.IsEnabled = available; remove.IsEnabled = enabled.IsEnabled = available && loaded && Selected is not null;
        apply.IsEnabled = available && loaded && Selected?.Enabled == true && canApply();
        if (!canApply()) apply.ToolTip = "先在工作台打开或截取一张图片。"; else apply.ToolTip = "应用后可在编辑器撤销。";
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true; if (closing) return;
        closing = true; lifetime.Cancel(); CleanupTask = CloseAfterOperationAsync();
    }

    private async Task CloseAfterOperationAsync()
    {
        await System.Windows.Threading.Dispatcher.Yield();
        await PendingOperation; lifetime.Dispose(); canClose = true; Close();
    }

    private static Button Command(string text) => new() { Content = text, MinHeight = 32, Padding = new(10, 5, 10, 5), Margin = new(0, 0, 8, 6) };
}
