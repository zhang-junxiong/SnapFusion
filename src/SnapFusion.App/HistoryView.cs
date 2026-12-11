using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.App;

internal sealed class HistoryView : UserControl
{
    private readonly HistoryService service;
    private Task pendingOperation = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    private readonly SafeDiagnosticsLog log;
    private readonly Action<HistoryEntry, BitmapSource> open;
    private readonly Action<BitmapSource> pin;
    private readonly ListBox list = new() { MinWidth = 200, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock previewFeedback = new() { Text = "请选择历史图片", TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center, Margin = new Thickness(12) };
    private readonly List<Button> imageActions = [];
    private readonly Button restoreEditable;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox includeRemoved = new() { Content = "显示已移除项目", Margin = new Thickness(0, 8, 16, 8) };
    private readonly CheckBox favoritesOnly = new() { Content = "仅收藏", Margin = new Thickness(0, 8, 16, 8) };
    private readonly TextBox search = new() { Width = 260, Height = 34, Padding = new Thickness(8, 3, 8, 3), MaxLength = 128, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "搜索标签或来源程序名" };
    private readonly TextBlock searchHint = UiLayout.Caption("搜索标签或来源程序");
    private readonly Button retryOcr;
    private readonly TextBox tags = new() { AcceptsReturn = true, Height = 56, MaxLength = 1100, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid results = new();
    private readonly StackPanel emptyState = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 400 };
    private readonly TextBlock emptyTitle = UiLayout.Text("还没有历史图片", 20);
    private readonly TextBlock tagFeedback = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly StackPanel filters = new();
    private readonly CheckBox selectPage = new() { Content = "全选本页", Margin = new Thickness(0, 8, 12, 8), IsEnabled = false };
    private readonly TextBlock selectionSummary = new() { Text = "已选 0 条", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock batchFeedback = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button clearChecked;
    private readonly Button deleteChecked;
    private readonly Dictionary<Guid, HistoryEntry> checkedEntries = [];
    private readonly Dictionary<Guid, CheckBox> selectionBoxes = [];
    private (bool Removed, bool Favorite, string Query, bool TextSearch)? appliedFilters;
    private bool updatingChecks;
    private readonly StackPanel commands = new();
    private readonly Button previous;
    private readonly Button next;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim thumbnailLoader = new(1, 1);
    private readonly Dictionary<Guid, HistoryEntry> entries = [];
    private CancellationTokenSource? pageLifetime;
    private int offset;
    private bool busy;
    private bool closed;
    private long previewGeneration;
    private long pageGeneration;
    private bool loadingTags;
    private HistoryEntry? Selected => list.SelectedItem is ListBoxItem { Tag: Guid id } && entries.TryGetValue(id, out var entry) ? entry : null;

    public HistoryView(HistoryService service, Action<HistoryEntry, BitmapSource> open, Action<BitmapSource> pin, SafeDiagnosticsLog log, Action<HistoryEntry, BitmapSource, AnnotationDocument>? restore = null, FrameworkElement? toolbar = null)
    {
        this.service = service; this.open = open; this.pin = pin; this.log = log;
        previewFeedback.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        VirtualizingPanel.SetIsVirtualizing(list, true);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(search, "搜索标签或来源程序名");
        AutomationProperties.SetName(tags, "历史标签，每行一个");
        AutomationProperties.SetLiveSetting(tagFeedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(previewFeedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(selectionSummary, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(batchFeedback, AutomationLiveSetting.Polite);
        var root = new DockPanel { Margin = new Thickness(24) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "历史记录", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        if (toolbar is not null) header.Children.Add(toolbar);
        var searchBar = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        var searchField = new Grid(); searchField.Children.Add(search);
        searchHint.IsHitTestVisible = false;
        searchHint.Margin = new Thickness(12, 0, 20, 0); searchHint.VerticalAlignment = VerticalAlignment.Center;
        searchField.Children.Add(searchHint); searchBar.Children.Add(searchField);
        search.TextChanged += (_, _) => searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddButton(searchBar, "搜索", ApplySearchAsync);
        AddButton(searchBar, "清空条件", async () =>
        {
            search.Clear(); favoritesOnly.IsChecked = false; includeRemoved.IsChecked = false;
            offset = 0; await RefreshAsync();
        });
        searchBar.Children.Add(favoritesOnly);
        search.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true; await GuardAsync(ApplySearchAsync);
        };
        favoritesOnly.Click += async (_, _) => await GuardAsync(ApplySearchAsync);
        filters.Children.Add(searchBar);
        var navigation = new WrapPanel();
        previous = AddButton(navigation, "上一页", async () => { offset = Math.Max(0, offset - 50); await RefreshAsync(); });
        next = AddButton(navigation, "下一页", async () => { offset += 50; await RefreshAsync(); });
        AddButton(navigation, "刷新", RefreshAsync);
        retryOcr = AddButton(navigation, "补建文字索引", async () => { service.RequestOcrBackfill(); await RefreshAsync(); });
        retryOcr.Visibility = service.TextSearchEnabled ? Visibility.Visible : Visibility.Collapsed;
        AddButton(navigation, "重建索引", async () =>
        {
            if (MessageBox.Show(Window.GetWindow(this), "将根据内部图片和清单重建历史索引。仅检查 SnapFusion 管理的历史目录，不读取其他图片目录。", "重建历史索引", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.ReadAsync(repository => repository.Repair(lifetime.Token), lifetime.Token);
            service.RequestOcrBackfill();
            offset = 0; await RefreshAsync(); status.Text = "索引检查和重建已完成。无法验证的条目不会列为有效历史。";
        });
        navigation.Children.Add(includeRemoved);
        includeRemoved.Click += async (_, _) => await GuardAsync(async () => { offset = 0; await RefreshAsync(); });
        filters.Children.Add(navigation);
        var batchActions = new WrapPanel();
        selectPage.Click += (_, _) =>
        {
            bool select = entries.Count > 0 && !entries.Keys.All(checkedEntries.ContainsKey);
            foreach (var entry in entries.Values)
                if (select) checkedEntries[entry.Id] = entry; else checkedEntries.Remove(entry.Id);
            SetBatchFeedback(string.Empty); UpdateBatchSelection();
        };
        batchActions.Children.Add(selectPage); batchActions.Children.Add(selectionSummary);
        clearChecked = AddButton(batchActions, "清空选择", () =>
        {
            checkedEntries.Clear(); SetBatchFeedback(string.Empty); UpdateBatchSelection(); return Task.CompletedTask;
        });
        deleteChecked = AddButton(batchActions, "批量删除…", () => DeleteCheckedCoreAsync(ConfirmBatchDeletion));
        deleteChecked.ToolTip = "永久删除勾选的历史记录及内部图片副本；可跨页勾选。";
        filters.Children.Add(batchActions); filters.Children.Add(batchFeedback);
        UpdateBatchSelection(); header.Children.Add(filters);
        var headerScroll = new ScrollViewer { Content = header, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(headerScroll, Dock.Top); root.Children.Add(headerScroll);
        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        imageActions.Add(AddButton(footer, "打开编辑", async () => { var selected = Selected; if (selected is not null && await SelectedImageAsync() is { } image) Deliver(() => open(selected, image)); }));
        imageActions[0].Style = UiTheme.Style("PrimaryButton");
        restoreEditable = AddButton(footer, "恢复原图和标注", async () =>
        {
            if (Selected is not { HasEditableData: true } selected || restore is null) return;
            var loaded = await service.ReadAsync(repository =>
            {
                var data = repository.ReadEditable(selected.Id, lifetime.Token) ?? throw new InvalidDataException("Editable data is missing.");
                var document = AnnotationDocument.FromJson(data.AnnotationsJson);
                var original = ImageTransfer.LoadPng(data.OriginalPng);
                if (document.ImageWidth != original.PixelWidth || document.ImageHeight != original.PixelHeight ||
                    document.OutputWidth != selected.Width || document.OutputHeight != selected.Height)
                    throw new InvalidDataException("Editable history dimensions mismatch.");
                return (original, document);
            }, lifetime.Token);
            if (!closed && Selected?.Id == selected.Id) Deliver(() => restore(selected, loaded.original, loaded.document));
        });
        restoreEditable.Visibility = restore is null ? Visibility.Collapsed : Visibility.Visible;
        restoreEditable.IsEnabled = false;
        imageActions.Add(AddButton(footer, "贴图", async () => { if (await SelectedImageAsync() is { } image) Deliver(() => pin(image)); }));
        imageActions.Add(AddButton(footer, "导出…", ExportAsync));
        foreach (var action in imageActions) action.IsEnabled = false;
        AddButton(footer, "切换收藏", async () =>
        {
            if (Selected is not { } selected) return;
            await service.ReadAsync(repository => { repository.UpdateMetadata(selected.Id, !selected.Favorite, selected.Tags); return true; }, lifetime.Token);
            await RefreshAsync();
        });
        AddButton(footer, "从列表移除", async () =>
        {
            if (Selected is not { } selected) return;
            if (MessageBox.Show(Window.GetWindow(this), "从默认列表隐藏此记录，内部图片仍占用容量，也仍可在“显示已移除项目”中找到。\n不会删除曾导出到其他位置的文件。", "移除历史记录", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.RemoveAsync(selected.Id, permanently: false, lifetime.Token); checkedEntries.Remove(selected.Id); await RefreshAsync();
        });
        AddButton(footer, "永久删除内部副本", async () =>
        {
            if (Selected is not { } selected) return;
            if (MessageBox.Show(Window.GetWindow(this), "永久删除该条历史及 SnapFusion 内部图片、可编辑原图和标注副本，无法通过历史重建恢复。\n不删除外部导出文件、剪贴板或独立贴图；这不是磁盘安全擦除。", "永久删除历史副本？", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.RemoveAsync(selected.Id, permanently: true, lifetime.Token); checkedEntries.Remove(selected.Id); await RefreshAsync();
        });
        var tagEditor = new Grid { Margin = new Thickness(0, 8, 0, 2) };
        tagEditor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tagEditor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tagFields = new StackPanel();
        tagFields.Children.Add(new Label { Content = "标签 · 每行一个", Target = tags, FontSize = 12, Padding = new Thickness(0, 0, 0, 4) });
        tags.ToolTip = "最多 16 个标签，每个最多 64 字；修改后请保存。";
        tagFields.Children.Add(tags); tagFields.Children.Add(tagFeedback); tagEditor.Children.Add(tagFields);
        var saveTags = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        AddButton(saveTags, "保存标签", SaveTagsAsync); Grid.SetColumn(saveTags, 1); tagEditor.Children.Add(saveTags);
        commands.Children.Add(footer); commands.Children.Add(tagEditor);
        var commandScroll = new ScrollViewer { Content = commands, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(commandScroll, Dock.Bottom);
        root.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 400;
            root.Margin = new Thickness(compact ? 12 : 24);
            headerScroll.MaxHeight = compact ? e.NewSize.Height * .36 : Math.Min(240, e.NewSize.Height * .40);
        };
        tags.TextChanged += (_, _) =>
        {
            if (!loadingTags && Selected is not null) { tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundBrush"); tagFeedback.Text = "标签有修改，保存后用于搜索。"; }
        };
        results.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36, GridUnitType.Star) }); results.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64, GridUnitType.Star) });
        var listPanel = new DockPanel();
        var paging = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        navigation.Children.Remove(previous); navigation.Children.Remove(next);
        paging.Children.Add(previous); paging.Children.Add(next);
        DockPanel.SetDock(paging, Dock.Bottom); listPanel.Children.Add(paging);
        listPanel.Children.Add(list); results.Children.Add(listPanel);
        var detail = new DockPanel(); detail.Children.Add(commandScroll);
        // Reserve preview space from the actual detail area. Using the whole page
        // height here let commands consume the preview in short windows.
        detail.SizeChanged += (_, e) => commandScroll.MaxHeight = Math.Min(root.ActualHeight * .42, Math.Max(0, e.NewSize.Height - 80));
        var previewPanel = new Grid(); previewPanel.Children.Add(preview); previewPanel.Children.Add(previewFeedback);
        var frame = new Border { Child = previewPanel, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), MinHeight = 80 };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        detail.Children.Add(frame);
        var detailCard = UiLayout.Card(detail, new Thickness(12)); detailCard.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(detailCard, 1); results.Children.Add(detailCard);
        emptyTitle.FontWeight = FontWeights.SemiBold; emptyTitle.TextAlignment = TextAlignment.Center;
        emptyState.Children.Add(emptyTitle);
        var emptyHint = UiLayout.Caption("截图后复制、保存或贴图，就会出现在这里。\n已有记录可尝试清空筛选条件。"); emptyHint.TextAlignment = TextAlignment.Center; emptyHint.Margin = new Thickness(0, 12, 0, 0); emptyState.Children.Add(emptyHint);
        AutomationProperties.SetName(emptyState, "历史空状态");
        var body = new Grid(); body.Children.Add(results); body.Children.Add(emptyState);
        status.FontSize = 12; status.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status); root.Children.Add(body); Content = root;

        list.SelectionChanged += async (_, _) => await UpdatePreviewAsync();
        Loaded += async (_, _) => await GuardAsync(RefreshAsync);
    }

    internal Task RefreshPageAsync() => GuardAsync(RefreshAsync);

    internal Task DeleteCheckedAsync(Func<IReadOnlyList<HistoryEntry>, bool> confirm) => GuardAsync(() => DeleteCheckedCoreAsync(confirm));

    private bool ConfirmBatchDeletion(IReadOnlyList<HistoryEntry> selected)
    {
        int favorites = selected.Count(entry => entry.Favorite);
        string favoriteNotice = favorites > 0 ? $"（其中 {favorites} 条已收藏）" : string.Empty;
        return MessageBox.Show(Window.GetWindow(this),
            $"将永久删除勾选的 {selected.Count} 条历史记录{favoriteNotice}，包括其他页的勾选项，以及对应的内部图片、可编辑原图和标注副本。删除后无法通过历史重建恢复。\n外部导出文件、剪贴板及独立贴图会保留。",
            "批量删除历史记录？", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private async Task DeleteCheckedCoreAsync(Func<IReadOnlyList<HistoryEntry>, bool> confirm)
    {
        var selected = checkedEntries.Values.ToArray();
        if (selected.Length == 0 || !confirm(selected) || closed) return;
        lifetime.Token.ThrowIfCancellationRequested();
        SetBatchFeedback($"正在删除 {selected.Length} 条历史记录…");
        var result = await service.RemoveManyAsync(selected.Select(entry => entry.Id), permanently: true, lifetime.Token);
        if (closed) return;
        foreach (Guid id in result.RemovedIds.Concat(result.MissingIds)) checkedEntries.Remove(id);
        UpdateBatchSelection();
        string message = $"已删除 {result.RemovedIds.Count} 条历史记录。";
        if (result.MissingIds.Count > 0) message += $"{result.MissingIds.Count} 条已不存在。";
        if (result.FailedIds.Count > 0) message += $"{result.FailedIds.Count} 条删除失败，已保留勾选，可重试。";
        if (result.Canceled) message += "删除已取消，未完成的项目已保留勾选。";
        SetBatchFeedback(message);
        await RefreshAsync();
    }

    private void SetBatchFeedback(string message)
    {
        batchFeedback.Text = message;
        batchFeedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateBatchSelection()
    {
        updatingChecks = true;
        try
        {
            foreach (var (id, checkbox) in selectionBoxes) checkbox.IsChecked = checkedEntries.ContainsKey(id);
            int pageCount = entries.Keys.Count(checkedEntries.ContainsKey);
            selectPage.IsChecked = pageCount == 0 ? false : pageCount == entries.Count ? true : null;
            selectPage.IsEnabled = !closed && entries.Count > 0;
            int otherPages = checkedEntries.Count - pageCount;
            selectionSummary.Text = $"已选 {checkedEntries.Count} 条" + (otherPages > 0 ? $"（其他页 {otherPages} 条）" : string.Empty);
            clearChecked.IsEnabled = deleteChecked.IsEnabled = !closed && checkedEntries.Count > 0;
        }
        finally { updatingChecks = false; }
    }

    internal void Close()
    {
        if (closed) return;
        closed = true; lifetime.Cancel(); pageLifetime?.Cancel(); pageLifetime?.Dispose(); pageLifetime = null;
        SetPreview(null); list.Items.Clear(); entries.Clear(); selectionBoxes.Clear(); checkedEntries.Clear();
        UpdateBatchSelection();
        CleanupTask = FinishClosedAsync();
    }
    private Button AddButton(Panel parent, string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await GuardAsync(action); parent.Children.Add(button); return button;
    }
    private Task GuardAsync(Func<Task> action)
    {
        if (busy || closed) return Task.CompletedTask;
        return RegisteredUiOperation.Start(task => pendingOperation = task, () => RunGuardedAsync(action));
    }

    private async Task FinishClosedAsync()
    {
        // Leave Closed handlers; the current command was registered before invoking its callback.
        await Dispatcher.Yield();
        await pendingOperation;
    }

    private async Task RunGuardedAsync(Func<Task> action)
    {
        if (busy || closed) return;
        busy = true; commands.IsEnabled = false; filters.IsEnabled = false; list.IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { log.Write(DiagnosticEventCode.HistoryReadFailed, error); if (!closed) status.Text = "历史操作未完成。当前截图与贴图不受影响；可尝试重建索引或检查本地存储。"; }
        finally { busy = false; commands.IsEnabled = !closed && Selected is not null; filters.IsEnabled = !closed; list.IsEnabled = !closed; }
    }

    private void Deliver(Action delivery)
    {
        if (closed || lifetime.IsCancellationRequested) return;
        // Reading succeeded. A receiver failure must not suggest rebuilding a healthy history index.
        status.Text = "所选历史图片已读取；原历史记录保留。";
        try { delivery(); }
        catch (OperationCanceledException)
        { if (!closed) status.Text = "历史图片交付已取消，所选历史记录保留。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log.Write(DiagnosticEventCode.HistoryDeliveryFailed, error);
            if (!closed) status.Text = UiErrors.Describe(error) + " 所选历史图片仍保留，可重试。";
        }
    }

    private async Task ApplySearchAsync() { offset = 0; await RefreshAsync(); }

    private async Task SaveTagsAsync()
    {
        if (Selected is not { } selected) return;
        string[] values = tags.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim()).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (values.Length > 16 || values.Any(value => value.Length > 64 || value.Any(char.IsControl)))
        {
            tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            tagFeedback.Text = "请每行输入一个标签：最多 16 个，每个不超过 64 字，不能包含控制字符。";
            tags.Focus(); return;
        }
        try
        {
            await service.ReadAsync(repository => repository.UpdateMetadata(selected.Id, selected.Favorite, values), lifetime.Token);
            await RefreshAsync();
            if (!closed) { tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundBrush"); tagFeedback.Text = "标签已保存。"; }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            log.Write(DiagnosticEventCode.HistoryWriteFailed, error);
            if (!closed)
            {
                tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                tagFeedback.Text = "标签未保存。请检查标签长度或本地存储后重试。";
            }
        }
    }

    private async Task RefreshAsync()
    {
        bool textSearch = service.TextSearchEnabled;
        searchHint.Text = textSearch ? "搜索标签、来源程序或图中文字" : "搜索标签或来源程序";
        string searchLabel = textSearch ? searchHint.Text : "搜索标签或来源程序名";
        search.ToolTip = searchLabel;
        AutomationProperties.SetName(search, searchLabel);
        retryOcr.Visibility = textSearch ? Visibility.Visible : Visibility.Collapsed;
        bool removed = includeRemoved.IsChecked == true;
        bool favorite = favoritesOnly.IsChecked == true;
        string query = search.Text;
        Guid? selectedId = Selected?.Id;
        pageLifetime?.Cancel(); pageLifetime?.Dispose();
        pageLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationToken pageToken = pageLifetime.Token;
        long generation = ++pageGeneration;
        status.Text = "正在读取本地历史…";
        previewGeneration++; // A previous selection must not repopulate a refreshing page.
        SetPreview(null, "正在读取本地历史…");
        int requestedOffset = offset;
        var page = await service.ReadAsync(repository =>
        {
            int actualOffset = requestedOffset;
            var items = repository.List(51, actualOffset, removed, query, favorite, textSearch && service.TextSearchEnabled);
            // Deleting/unfavoriting the last row can empty the current page. Keep a
            // reachable populated page instead of hiding pagination with the empty state.
            while (items.Count == 0 && actualOffset > 0)
            {
                pageToken.ThrowIfCancellationRequested();
                actualOffset = Math.Max(0, actualOffset - 50);
                items = repository.List(51, actualOffset, removed, query, favorite, textSearch && service.TextSearchEnabled);
            }
            return (Offset: actualOffset, HasMore: items.Count > 50, Rows: items.Take(50).ToArray());
        }, pageToken);
        if (closed || generation != pageGeneration || pageToken.IsCancellationRequested) return;
        offset = page.Offset;
        var rows = page.Rows;
        var currentFilters = (removed, favorite, query.Trim(), textSearch);
        if (appliedFilters != currentFilters)
        {
            checkedEntries.Clear(); SetBatchFeedback(string.Empty);
        }
        appliedFilters = currentFilters;
        list.Items.Clear(); entries.Clear(); selectionBoxes.Clear(); SetPreview(null);
        foreach (var entry in rows)
        {
            entries[entry.Id] = entry;
            if (checkedEntries.ContainsKey(entry.Id)) checkedEntries[entry.Id] = entry;
            var row = new DockPanel { Margin = new Thickness(8) };
            var checkbox = new CheckBox { Tag = entry.Id, IsChecked = checkedEntries.ContainsKey(entry.Id),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "勾选后可批量删除" };
            AutomationProperties.SetName(checkbox, $"选择历史记录 {entry.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            void SelectionChanged(object sender, RoutedEventArgs args)
            {
                if (updatingChecks || closed) return;
                if (checkbox.IsChecked == true) checkedEntries[entry.Id] = entry; else checkedEntries.Remove(entry.Id);
                SetBatchFeedback(string.Empty); UpdateBatchSelection();
            }
            checkbox.Checked += SelectionChanged; checkbox.Unchecked += SelectionChanged;
            selectionBoxes[entry.Id] = checkbox;
            DockPanel.SetDock(checkbox, Dock.Left); row.Children.Add(checkbox);
            var thumbnail = new Image { Width = 96, Height = 96, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            var thumbnailStatus = new TextBlock { Text = "等待预览", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 88 };
            var thumbnailFrame = new Grid { Width = 96, Height = 96, Margin = new Thickness(0, 0, 10, 0), Background = Brushes.WhiteSmoke };
            thumbnailFrame.Children.Add(thumbnail); thumbnailFrame.Children.Add(thumbnailStatus);
            DockPanel.SetDock(thumbnailFrame, Dock.Left); row.Children.Add(thumbnailFrame);
            thumbnail.Loaded += async (_, _) => await LoadThumbnailAsync(entry, thumbnail, thumbnailStatus, generation, pageToken);
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(new TextBlock { Text = $"{(entry.Favorite ? "★ " : "")}{entry.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var dimensions = new TextBlock { Text = $"{entry.Width} × {entry.Height}  ·  {entry.PngBytes / 1024d:N0} KiB{(entry.RemovedAtUtc is null ? "" : " · 已移除")}", Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
            dimensions.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush"); body.Children.Add(dimensions);
            body.Children.Add(new TextBlock { Text = entry.SourceApp is null ? "未记录来源程序" : $"来源：{entry.SourceApp}",
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, ToolTip = entry.SourceApp, Margin = new Thickness(0, 5, 0, 0) });
            string tagSummary = entry.Tags.Count == 0 ? "无标签" : "标签：" + string.Join(" · ", entry.Tags);
            body.Children.Add(new TextBlock { Text = tagSummary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, ToolTip = tagSummary, Margin = new Thickness(0, 5, 0, 0) });
            row.Children.Add(body);
            list.Items.Add(new ListBoxItem { Tag = entry.Id, Content = row, MinHeight = 112 });
        }
        UpdateBatchSelection();
        previous.IsEnabled = offset > 0; next.IsEnabled = page.HasMore;
        results.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        emptyState.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyTitle.Text = string.IsNullOrWhiteSpace(search.Text) && favoritesOnly.IsChecked != true && includeRemoved.IsChecked != true
            ? "还没有历史图片" : "没有匹配的历史图片";
        status.Text = (rows.Length == 0 ? "本地历史 · 0 条" : $"第 {offset / 50 + 1} 页 · {rows.Length} 条。收藏项目不会被容量清理自动删除。") + service.OcrStatus;
        if (list.Items.Count > 0)
            list.SelectedItem = list.Items.Cast<ListBoxItem>().FirstOrDefault(item => item.Tag is Guid id && id == selectedId) ?? list.Items[0];
    }

    private async Task LoadThumbnailAsync(HistoryEntry entry, Image thumbnail, TextBlock feedback, long generation, CancellationToken token)
    {
        if (thumbnail.Tag is true || token.IsCancellationRequested || closed) return;
        thumbnail.Tag = true;
        bool acquired = false;
        try
        {
            await thumbnailLoader.WaitAsync(token); acquired = true;
            if (closed || generation != pageGeneration) return;
            feedback.Text = "读取中…";
            BitmapSource bitmap = await service.ReadAsync(repository => CreateThumbnail(repository.ReadPng(entry.Id, token), entry.Width, entry.Height), token);
            if (closed || token.IsCancellationRequested || generation != pageGeneration) return;
            thumbnail.Source = bitmap; feedback.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log.Write(DiagnosticEventCode.HistoryReadFailed, error);
            if (!closed && generation == pageGeneration) { feedback.Text = "图片不可用"; thumbnail.ToolTip = "图片缺失或校验失败，可重建索引；其他记录仍可使用。"; }
        }
        finally { if (acquired) thumbnailLoader.Release(); }
    }

    private static BitmapSource CreateThumbnail(byte[] png, int width, int height)
    {
        using MemoryStream stream = new(png, writable: false);
        BitmapImage image = new();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(96, width);
        else image.DecodePixelHeight = Math.Min(96, height);
        image.EndInit();
        if (image.PixelWidth is < 1 or > 96 || image.PixelHeight is < 1 or > 96)
            throw new InvalidDataException("History thumbnail dimensions exceed the page budget.");
        // Copy only the decoded thumbnail. A BitmapImage StreamSource could otherwise keep
        // the original encoded PNG's MemoryStream buffer alive for every visible row.
        FormatConvertedBitmap converted = new(image, PixelFormats.Bgra32, null, 0);
        int stride = checked(converted.PixelWidth * 4);
        byte[] pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        BitmapSource thumbnail = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        thumbnail.Freeze();
        return thumbnail;
    }
    private void SetPreview(BitmapSource? bitmap, string message = "请选择历史图片")
    {
        preview.Source = bitmap;
        previewFeedback.Text = bitmap is null ? message : string.Empty;
        previewFeedback.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var action in imageActions) action.IsEnabled = bitmap is not null;
        restoreEditable.IsEnabled = bitmap is not null && Selected?.HasEditableData == true;
    }

    private async Task UpdatePreviewAsync()
    {
        long generation = ++previewGeneration;
        loadingTags = true;
        tags.Text = Selected is { } current ? string.Join(Environment.NewLine, current.Tags) : string.Empty;
        loadingTags = false; tagFeedback.Text = string.Empty;
        SetPreview(null, "正在读取所选图片…");
        if (Selected is not { } selected) { SetPreview(null); commands.IsEnabled = false; return; }
        try
        {
            var bitmap = await service.ReadAsync(repository => ImageTransfer.LoadPng(repository.ReadPng(selected.Id, lifetime.Token), 720), lifetime.Token);
            if (closed || generation != previewGeneration) return;
            SetPreview(bitmap); commands.IsEnabled = !busy;
            status.Text = $"第 {offset / 50 + 1} 页 · {entries.Count} 条。收藏项目不会被容量清理自动删除。" +
                (selected.HasEditableData ? " 此项保留可编辑原图，遮挡前内容仍可恢复。导出、贴图仅使用合成图片。" : " 此项仅含合成图片。");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { log.Write(DiagnosticEventCode.HistoryReadFailed, error); if (!closed && generation == previewGeneration) { SetPreview(null, "无法读取此图片。可尝试重建索引，或移除损坏记录。"); status.Text = "此条图片缺失或校验失败，可重建索引；其他历史仍可使用。"; } }
    }
    private async Task<BitmapSource?> SelectedImageAsync()
    {
        if (Selected is not { } selected) return null;
        var image = await service.ReadAsync(repository => ImageTransfer.LoadPng(repository.ReadPng(selected.Id, lifetime.Token)), lifetime.Token);
        return closed || lifetime.IsCancellationRequested ? null : image;
    }
    private Task ExportAsync() => ExportImageAsync(() =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 图片|*.png|JPEG 图片|*.jpg", FileName = $"SnapFusion-history-{DateTime.Now:yyyyMMdd-HHmmss}.png", OverwritePrompt = true };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    });

    internal Task ExportSelectedAsync(Func<string?> chooseFile, Func<BitmapSource, string, CancellationToken, Task>? save = null)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        return GuardAsync(() => ExportImageAsync(chooseFile, save));
    }

    private async Task ExportImageAsync(Func<string?> chooseFile, Func<BitmapSource, string, CancellationToken, Task>? save = null)
    {
        var image = await SelectedImageAsync(); if (image is null || closed) return;
        try
        {
            string? path = chooseFile();
            lifetime.Token.ThrowIfCancellationRequested();
            if (path is null) { status.Text = "已取消导出，所选历史图片保留。"; return; }
            status.Text = "正在导出历史图片…";
            await (save ?? ImageTransfer.SaveAsync)(image, path, lifetime.Token);
            if (!closed) status.Text = "已导出历史中的合成图片。";
        }
        catch (OperationCanceledException)
        { if (!closed) status.Text = "已取消导出，所选历史图片保留。"; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log.Write(DiagnosticEventCode.ExportFailed, error);
            if (!closed)
            {
                string message = error is UnauthorizedAccessException
                    ? "无法写入或替换文件，请检查权限、只读属性和文件是否被占用。"
                    : UiErrors.Describe(error);
                status.Text = message + " 历史图片仍保留，可重新导出。";
            }
        }
    }
}
