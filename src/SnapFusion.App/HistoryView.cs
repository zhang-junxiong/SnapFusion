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

internal sealed partial class HistoryView : UserControl
{
    private readonly HistoryService service;
    private Task pendingOperation = Task.CompletedTask;
    internal Task CleanupTask { get; private set; } = Task.CompletedTask;
    private readonly SafeDiagnosticsLog log;
    private readonly Action<HistoryEntry, BitmapSource> open;
    private readonly Action<BitmapSource> pin;
    private readonly ListBox list = new() { MinWidth = 200, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock previewFeedback = new() { Text = UiText.T("请选择历史图片"), TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center, Margin = new Thickness(12) };
    private readonly List<Button> imageActions = [];
    private readonly Button restoreEditable;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox includeRemoved = new() { Content = UiText.T("显示已移除项目"), Margin = new Thickness(0, 8, 16, 8) };
    private readonly CheckBox favoritesOnly = new() { Content = UiText.T("仅收藏"), Margin = new Thickness(0, 8, 16, 8) };
    private readonly TextBox search = new() { Width = 260, Height = 34, Padding = new Thickness(8, 3, 8, 3), MaxLength = 128, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = UiText.T("搜索标签或来源程序名") };
    private readonly TextBlock searchHint = UiLayout.Caption(UiText.T("搜索标签或来源程序"));
    private readonly MenuItem retryOcr;
    private readonly Button favoriteButton;
    private readonly TextBlock previewState = UiLayout.Caption("");
    private readonly DockPanel batchBar = new();
    private readonly Button switchView = new() { Content = UiText.T("缩略图"), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(8, 0, 0, 0) };
    private readonly List<Action> refreshRowLayout = [];
    private bool gallery;
    private readonly TextBox tags = new() { AcceptsReturn = true, Height = 56, MaxLength = 1100, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid results = new();
    private readonly StackPanel emptyState = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 400 };
    private readonly TextBlock emptyTitle = UiLayout.Text("还没有历史图片", 20);
    private readonly TextBlock tagFeedback = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly StackPanel filters = new();
    private readonly CheckBox selectPage = new() { Content = UiText.T("全选本页"), Margin = new Thickness(0, 8, 12, 8), IsEnabled = false };
    private readonly TextBlock selectionSummary = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) };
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
    private readonly Dictionary<Guid, string> tagDrafts = [];
    private readonly Button removalButton;
    private CancellationTokenSource? previewRequest;
    private bool SearchPending => appliedFilters is { } current &&
        (current.Query != search.Text.Trim() || current.Removed != (includeRemoved.IsChecked == true) ||
         current.Favorite != (favoritesOnly.IsChecked == true) || current.TextSearch != service.TextSearchEnabled);
    private HistoryEntry? Selected => list.SelectedItem is ListBoxItem { Tag: Guid id } && entries.TryGetValue(id, out var entry) ? entry : null;

    public HistoryView(HistoryService service, Action<HistoryEntry, BitmapSource> open, Action<BitmapSource> pin, SafeDiagnosticsLog log, Action<HistoryEntry, BitmapSource, AnnotationDocument>? restore = null, FrameworkElement? toolbar = null)
    {
        this.service = service; this.open = open; this.pin = pin; this.log = log;
        previewFeedback.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        VirtualizingPanel.SetIsVirtualizing(list, true);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(search, UiText.T("搜索标签或来源程序名"));
        AutomationProperties.SetName(tags, UiText.T("历史标签，每行一个"));
        AutomationProperties.SetLiveSetting(tagFeedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(previewFeedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(selectionSummary, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(batchFeedback, AutomationLiveSetting.Polite);
        var root = new DockPanel { Margin = new Thickness(24) };
        var heading = new DockPanel { LastChildFill = false };
        var title = UiLayout.PageTitle(UiText.T("历史记录"));
        heading.Children.Add(title);
        if (toolbar is not null) { DockPanel.SetDock(toolbar, Dock.Right); heading.Children.Add(toolbar); }
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var searchBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var searchField = new Grid(); searchField.Children.Add(search);
        searchHint.IsHitTestVisible = false;
        searchHint.Margin = new Thickness(12, 0, 20, 0); searchHint.VerticalAlignment = VerticalAlignment.Center;
        searchField.Children.Add(searchHint); searchBar.Children.Add(searchField);
        search.TextChanged += (_, _) =>
        {
            searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateBatchSelection();
        };
        var find = AddButton(searchBar, UiText.T("搜索"), ApplySearchAsync);
        UiTheme.SetButtonIcon(find, "search");
        var clearFilters = AddButton(searchBar, UiText.T("清空条件"), async () =>
        {
            search.Clear(); favoritesOnly.IsChecked = false; includeRemoved.IsChecked = false;
            offset = 0; await RefreshAsync();
        });
        clearFilters.Style = UiTheme.Style("GhostButton");
        searchBar.Children.Add(favoritesOnly);
        searchBar.Children.Add(includeRemoved);
        search.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true; await GuardAsync(ApplySearchAsync);
        };
        favoritesOnly.Click += async (_, _) => await GuardAsync(ApplySearchAsync);
        var paging = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        previous = AddButton(paging, UiText.T("上一页"), async () => { offset = Math.Max(0, offset - 50); await RefreshAsync(); });
        next = AddButton(paging, UiText.T("下一页"), async () => { offset += 50; await RefreshAsync(); });
        var refresh = AddButton(searchBar, UiText.T("刷新"), RefreshAsync);
        UiTheme.SetButtonIcon(refresh, "refresh");
        var maintenance = new Button { Content = UiText.T("索引维护 ▾"), ToolTip = UiText.T("重建索引或补建文字索引"), Style = UiTheme.Style("GhostButton") };
        AutomationProperties.SetName(maintenance, UiText.T("索引维护"));
        maintenance.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = filters });
        var menu = new ContextMenu { PlacementTarget = maintenance, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        maintenance.ContextMenu = menu;
        maintenance.Click += (_, _) => menu.IsOpen = true;
        DockPanel.SetDock(maintenance, Dock.Right);
        heading.Children.Add(maintenance);
        retryOcr = new MenuItem { Header = UiText.T("补建文字索引") };
        retryOcr.Click += async (_, _) => await GuardAsync(async () => { service.RequestOcrBackfill(); await RefreshAsync(); });
        retryOcr.Visibility = service.TextSearchEnabled ? Visibility.Visible : Visibility.Collapsed;
        menu.Items.Add(retryOcr);
        var rebuild = new MenuItem { Header = UiText.T("重建索引") };
        menu.Items.Add(rebuild);
        rebuild.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (MessageBox.Show(Window.GetWindow(this), "将根据内部图片和清单重建历史索引。仅检查 SnapFusion 管理的历史目录，不读取其他图片目录。", "重建历史索引", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.ReadAsync(repository => repository.Repair(lifetime.Token), lifetime.Token);
            service.RequestOcrBackfill();
            offset = 0; await RefreshAsync(); status.Text = "索引检查和重建已完成。无法验证的条目不会列为有效历史。";
        });
        includeRemoved.Click += async (_, _) => await GuardAsync(async () => { offset = 0; await RefreshAsync(); });
        foreach (var button in searchBar.Children.OfType<Button>())
        {
            button.Padding = new Thickness(7, 3, 7, 3);
            button.Margin = new Thickness(0, 4, 4, 4);
        }
        favoritesOnly.Margin = includeRemoved.Margin = new Thickness(4, 10, 8, 8);
        var filterScroll = new ScrollViewer { Content = searchBar, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        filters.Children.Add(filterScroll);
        var batchActions = new StackPanel { Orientation = Orientation.Horizontal };
        selectPage.Click += (_, _) =>
        {
            bool select = entries.Count > 0 && !entries.Keys.All(checkedEntries.ContainsKey);
            foreach (var entry in entries.Values)
                if (select) checkedEntries[entry.Id] = entry; else checkedEntries.Remove(entry.Id);
            SetBatchFeedback(string.Empty); UpdateBatchSelection();
        };
        batchActions.Children.Add(selectPage); batchActions.Children.Add(selectionSummary);
        clearChecked = AddButton(batchActions, UiText.T("清空选择"), () =>
        {
            checkedEntries.Clear(); SetBatchFeedback(string.Empty); UpdateBatchSelection(); return Task.CompletedTask;
        });
        deleteChecked = AddButton(batchActions, UiText.T("批量删除…"), () => DeleteCheckedCoreAsync(ConfirmBatchDeletion));
        deleteChecked.ToolTip = "永久删除勾选的历史记录及内部图片副本；可跨页勾选。";
        UiTheme.SetButtonIcon(deleteChecked, "trash");
        deleteChecked.Style = UiTheme.Style("DangerButton");
        clearChecked.Style = UiTheme.Style("GhostButton");
        UiLayout.ShowCaption(clearChecked, UiText.T("清空勾选"));
        foreach (var button in new[] { clearChecked, deleteChecked })
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            button.Padding = new Thickness(8, 3, 8, 3);
        }
        AddBatchMenu(batchActions);
        previewState.VerticalAlignment = VerticalAlignment.Center;
        previewState.HorizontalAlignment = HorizontalAlignment.Right;
        previewState.TextWrapping = TextWrapping.NoWrap;
        previewState.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(previewState, AutomationLiveSetting.Polite);
        UiTheme.SetButtonIcon(switchView, "grid");
        switchView.ToolTip = UiText.T("切换到缩略图，快速勾选多张图片");
        DockPanel.SetDock(switchView, Dock.Right);
        batchBar.Children.Add(switchView);
        batchBar.Children.Add(batchActions); batchBar.Children.Add(previewState);
        batchBar.Margin = new Thickness(0, 2, 0, 6);
        filters.Children.Add(batchBar); filters.Children.Add(batchFeedback);
        UpdateBatchSelection();
        DockPanel.SetDock(filters, Dock.Top); root.Children.Add(filters);
        var footer = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var itemActions = new WrapPanel();
        imageActions.Add(AddButton(footer, UiText.T("打开编辑"), async () => { var selected = Selected; if (selected is not null && await SelectedImageAsync() is { } image) Deliver(() => open(selected, image)); }));
        imageActions[0].Style = UiTheme.Style("PrimaryButton");
        restoreEditable = AddButton(itemActions, UiText.T("恢复原图和标注"), async () =>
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
        imageActions.Add(AddButton(footer, UiText.T("贴图"), async () => { if (await SelectedImageAsync() is { } image) Deliver(() => pin(image)); }));
        imageActions.Add(AddButton(footer, UiText.T("导出…"), ExportAsync));
        UiTheme.SetButtonIcon(imageActions[1], "pin");
        UiTheme.SetButtonIcon(imageActions[2], "export");
        foreach (var action in imageActions) action.IsEnabled = false;
        favoriteButton = AddButton(footer, UiText.T("切换收藏"), async () =>
        {
            if (Selected is not { } selected) return;
            await service.ReadAsync(repository => { repository.UpdateMetadata(selected.Id, !selected.Favorite, selected.Tags); return true; }, lifetime.Token);
            await RefreshAsync();
        });
        UiTheme.SetButtonIcon(favoriteButton, "favorite");
        removalButton = AddButton(itemActions, UiText.T("从列表移除"), async () =>
        {
            if (Selected is not { } selected) return;
            if (selected.RemovedAtUtc.HasValue)
            {
                await service.ReadAsync(repo => repo.RestoreToList(selected.Id), lifetime.Token);
                service.RequestOcrBackfill();
                await RefreshAsync();
                return;
            }
            if (MessageBox.Show(Window.GetWindow(this), "从默认列表隐藏此记录，内部图片仍占用容量，也仍可在“显示已移除项目”中找到。\n不会删除曾导出到其他位置的文件。", "移除历史记录", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.RemoveAsync(selected.Id, permanently: false, lifetime.Token); checkedEntries.Remove(selected.Id); await RefreshAsync();
        });
        var remove = AddButton(itemActions, UiText.T("永久删除内部副本"), async () =>
        {
            if (Selected is not { } selected) return;
            if (MessageBox.Show(Window.GetWindow(this), "永久删除该条历史及 SnapFusion 内部图片、可编辑原图和标注副本，无法通过历史重建恢复。\n不删除外部导出文件、剪贴板或独立贴图；这不是磁盘安全擦除。", "永久删除历史副本？", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            await service.RemoveAsync(selected.Id, permanently: true, lifetime.Token);
            checkedEntries.Remove(selected.Id); tagDrafts.Remove(selected.Id); await RefreshAsync();
        });
        remove.ToolTip = "仅删除当前预览的记录及内部副本，已导出的文件会保留";
        var organize = CreateItemMenu(remove);
        footer.Children.Add(organize);
        foreach (var action in footer.Children.OfType<Button>().Concat(itemActions.Children.OfType<Button>()))
            action.Padding = new Thickness(7, 3, 7, 3);
        foreach (var action in itemActions.Children.OfType<Button>()) action.Style = UiTheme.Style("GhostButton");
        remove.SetResourceReference(ForegroundProperty, "DangerBrush");
        var tagEditor = new Grid { Margin = new Thickness(0, 6, 0, 2) };
        tagEditor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tagEditor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tagFields = new StackPanel();
        tagFields.Children.Add(new Label { Content = UiText.T("标签 · 每行一个"), Target = tags, FontSize = 12, Padding = new Thickness(0, 0, 0, 4) });
        tags.ToolTip = "最多 16 个标签，每个最多 64 字；修改后请保存。";
        tagFields.Children.Add(tags); tagFields.Children.Add(tagFeedback); tagEditor.Children.Add(tagFields);
        var saveTags = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        AddButton(saveTags, UiText.T("保存标签"), SaveTagsAsync); Grid.SetColumn(saveTags, 1); tagEditor.Children.Add(saveTags);
        commands.Children.Add(footer); commands.Children.Add(itemActions); commands.Children.Add(tagEditor);
        var commandScroll = new ScrollViewer { Content = commands, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(commandScroll, Dock.Bottom);
        tags.TextChanged += (_, _) =>
        {
            if (loadingTags || Selected is not { } entry) return;
            if (tags.Text == string.Join(Environment.NewLine, entry.Tags)) tagDrafts.Remove(entry.Id);
            else tagDrafts[entry.Id] = tags.Text;
            ShowDraftStatus();
        };
        results.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(37, GridUnitType.Star), MinWidth = 205, MaxWidth = 380 });
        results.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(63, GridUnitType.Star) });
        var listPanel = new DockPanel();
        DockPanel.SetDock(paging, Dock.Bottom); listPanel.Children.Add(paging);
        listPanel.Children.Add(list); results.Children.Add(listPanel);
        var detail = new DockPanel(); detail.Children.Add(commandScroll);
        // Reserve preview space from the actual detail area. Using the whole page
        // height here let commands consume the preview in short windows.
        detail.SizeChanged += (_, e) =>
        {
            bool compactActions = e.NewSize.Height < 330;
            organize.Visibility = compactActions ? Visibility.Visible : Visibility.Collapsed;
            favoriteButton.Visibility = compactActions && e.NewSize.Width < 375 ? Visibility.Collapsed : Visibility.Visible;
            double available = Math.Max(0, e.NewSize.Height - 80);
            commandScroll.MaxHeight = Math.Min(available, e.NewSize.Height < 165 ? 42 : root.ActualHeight * .42);
        };
        var previewPanel = new Grid(); previewPanel.Children.Add(preview); previewPanel.Children.Add(previewFeedback);
        var frame = new Border { Child = previewPanel, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), MinHeight = 80 };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        detail.Children.Add(frame);
        var detailCard = UiLayout.Card(detail, new Thickness(12));
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 410;
            bool narrow = e.NewSize.Width < 730;
            root.Margin = compact ? new Thickness(12, 6, 12, 4) : new Thickness(20, 16, 20, 10);
            title.FontSize = compact ? 18 : 22;
            heading.Margin = new Thickness(0, 0, 0, compact ? 0 : 6);
            bool english=UiText.Language=="en-US";
            search.Width = english ? Math.Clamp(e.NewSize.Width-514,116,328) :
                Math.Clamp(e.NewSize.Width - (narrow ? 477 : 506), 144, 328);
            if(english) favoritesOnly.Margin=includeRemoved.Margin=new Thickness(2,10,narrow?3:8,8);
            filterScroll.MaxHeight = compact ? 44 : 92;
            selectPage.Margin = new Thickness(0, 8, narrow ? 6 : 12, 8);
            selectionSummary.Margin = new Thickness(0, 0, narrow ? 4 : 10, 0);
            selectionSummary.MaxWidth = narrow ? 157 : 280;
            selectionSummary.TextTrimming = TextTrimming.CharacterEllipsis;
            clearChecked.Padding = batchMore.Padding = new Thickness(narrow ? 4 : 8, 3, narrow ? 4 : 8, 3);
            detailCard.Margin = new Thickness(narrow ? 8 : 14, 0, 0, 0);
            detailCard.Padding = new Thickness(compact ? 5 : 10);
            frame.Padding = new Thickness(compact ? 5 : 12);
            status.Margin = new Thickness(0, compact ? 3 : 8, 0, 0);
        };
        Grid.SetColumn(detailCard, 1); results.Children.Add(detailCard);
        var listLayout = list.ItemsPanel;
        var tiles = new FrameworkElementFactory(typeof(WrapPanel));
        tiles.SetValue(WrapPanel.ItemWidthProperty, 164d);
        var gridLayout = new ItemsPanelTemplate(tiles);
        void ChangeView(bool showGallery)
        {
            if (busy || closed || gallery == showGallery) return;
            gallery = showGallery;
            Grid.SetColumnSpan(listPanel, gallery ? 2 : 1);
            detailCard.Visibility = gallery ? Visibility.Collapsed : Visibility.Visible;
            list.ItemsPanel = gallery ? gridLayout : listLayout;
            switchView.Content = gallery ? UiText.T("列表与预览") : UiText.T("缩略图");
            switchView.ToolTip = gallery ? "返回双栏预览，也可双击缩略图或按 Enter" : UiText.T("切换到缩略图，快速勾选多张图片");
            UiTheme.SetButtonIcon(switchView, gallery ? "compare" : "grid");
            foreach (var refresh in refreshRowLayout) refresh();
            _ = UpdatePreviewAsync();
            if (list.SelectedItem is { } current) list.ScrollIntoView(current);
        }
        switchView.Click += (_, _) => ChangeView(!gallery);
        list.MouseDoubleClick += (_, e) =>
        {
            if (!gallery || e.ChangedButton != MouseButton.Left) return;
            for (var hit = e.OriginalSource as Visual; hit is not null; hit = VisualTreeHelper.GetParent(hit) as Visual)
            {
                if (hit is CheckBox || hit == list) return;
                if (hit is not ListBoxItem { IsSelected: true }) continue;
                e.Handled = true; ChangeView(false); return;
            }
        };
        list.KeyDown += (_, e) =>
        {
            if (!gallery || e.Key != Key.Enter || Selected is null || e.OriginalSource is CheckBox) return;
            e.Handled = true; ChangeView(false);
        };
        emptyTitle.FontWeight = FontWeights.SemiBold; emptyTitle.TextAlignment = TextAlignment.Center;
        emptyState.Children.Add(emptyTitle);
        var emptyHint = UiLayout.Caption("截图后复制、保存或贴图，就会出现在这里。\n已有记录可尝试清空筛选条件。"); emptyHint.TextAlignment = TextAlignment.Center; emptyHint.Margin = new Thickness(0, 12, 0, 0); emptyState.Children.Add(emptyHint);
        AutomationProperties.SetName(emptyState, "历史空状态");
        var body = new Grid(); body.Children.Add(results); body.Children.Add(emptyState);
        status.FontSize = 12; status.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        var statusScroll = new ScrollViewer { Content = status, MaxHeight = 42, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(statusScroll, Dock.Bottom); root.Children.Add(statusScroll); root.Children.Add(body); Content = root;

        list.SelectionChanged += async (_, _) => await UpdatePreviewAsync();
        service.TextStateChanged += OnTextStateChanged;
        Loaded += async (_, _) => await GuardAsync(RefreshAsync);
    }

    internal Task RefreshPageAsync() => GuardAsync(RefreshAsync);

    internal Task DeleteCheckedAsync(Func<IReadOnlyList<HistoryEntry>, bool> confirm) => GuardAsync(() => DeleteCheckedCoreAsync(confirm));

    private bool ConfirmBatchDeletion(IReadOnlyList<HistoryEntry> selected)
    {
        return ConfirmRemoval(selected);
    }

    private async Task DeleteCheckedCoreAsync(Func<IReadOnlyList<HistoryEntry>, bool> confirm)
    {
        var selected = checkedEntries.Values.ToArray();
        if (SearchPending || selected.Length == 0 || !confirm(selected) || closed || SearchPending) return;
        lifetime.Token.ThrowIfCancellationRequested();
        SetBatchFeedback($"正在删除 {selected.Length} 条历史记录…");
        var result = await service.RemoveManyAsync(selected.Select(entry => entry.Id), permanently: true, lifetime.Token);
        if (closed) return;
        foreach (Guid id in result.RemovedIds.Concat(result.MissingIds))
        { checkedEntries.Remove(id); tagDrafts.Remove(id); }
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
            selectionSummary.Text = string.Format(UiText.T("已勾选 {0} 条"),checkedEntries.Count) + (otherPages > 0 ? string.Format(UiText.T("（其他页 {0} 条）"),otherPages) : string.Empty);
            selectionSummary.SetResourceReference(TextBlock.ForegroundProperty, checkedEntries.Count > 0 ? "PrimaryBrush" : "MutedForegroundBrush");
            batchBar.Visibility = entries.Count + checkedEntries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            switchView.IsEnabled = entries.Count > 0;
            UpdatePreviewState();
            clearChecked.IsEnabled = !closed && checkedEntries.Count > 0;
            deleteChecked.IsEnabled = clearChecked.IsEnabled && !SearchPending;
            batchMore.IsEnabled = deleteChecked.IsEnabled;
            if (SearchPending) selectionSummary.Text = UiText.T("按 Enter 应用搜索");
            selectionSummary.ToolTip = selectionSummary.Text;
        }
        finally { updatingChecks = false; }
    }

    private void UpdatePreviewState()
    {
        previewState.Text = !gallery && Selected is { } entry
            ? UiText.T(checkedEntries.ContainsKey(entry.Id) ? "正在预览 · 已勾选" : "正在预览 · 未勾选") : "";
    }

    internal void Close()
    {
        if (closed) return;
        service.TextStateChanged -= OnTextStateChanged;
        closed = true; lifetime.Cancel(); pageLifetime?.Cancel(); pageLifetime?.Dispose(); pageLifetime = null;
        previewRequest?.Cancel(); tagDrafts.Clear(); thumbnails.Clear();
        SetPreview(null); list.Items.Clear(); refreshRowLayout.Clear(); entries.Clear(); selectionBoxes.Clear(); checkedEntries.Clear();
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
        string[] values = ParseTags(tags.Text);
        if (values.Length > 16 || values.Any(value => value.Length > 64 || value.Any(char.IsControl)))
        {
            tagFeedback.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            tagFeedback.Text = "请每行输入一个标签：最多 16 个，每个不超过 64 字，不能包含控制字符。";
            tags.Focus(); return;
        }
        try
        {
            await service.ReadAsync(repository => repository.UpdateMetadata(selected.Id, selected.Favorite, values), lifetime.Token);
            tagDrafts.Remove(selected.Id);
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
        searchHint.Text = textSearch ? UiText.T("搜索标签、来源程序或图中文字") : UiText.T("搜索标签或来源程序");
        string searchLabel = textSearch ? searchHint.Text : UiText.T("搜索标签或来源程序名");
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
        status.Text = UiText.T("正在读取本地历史…");
        previewGeneration++; // A previous selection must not repopulate a refreshing page.
        SetPreview(null, UiText.T("正在读取本地历史…"));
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
        list.Items.Clear(); refreshRowLayout.Clear(); entries.Clear(); selectionBoxes.Clear(); thumbnails.Clear(); SetPreview(null);
        foreach (var entry in rows)
        {
            entries[entry.Id] = entry;
            if (checkedEntries.ContainsKey(entry.Id)) checkedEntries[entry.Id] = entry;
            var row = new DockPanel();
            var checkbox = new CheckBox { Tag = entry.Id, IsChecked = checkedEntries.ContainsKey(entry.Id),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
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
            var thumbnail = new Image { Width = 80, Height = 64, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            thumbnails[entry.Id] = thumbnail;
            var thumbnailStatus = new TextBlock { Text = UiText.T("等待预览"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 88 };
            var thumbnailFrame = new Grid { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            thumbnailFrame.SetResourceReference(Panel.BackgroundProperty, "SurfaceAltBrush");
            thumbnailFrame.Children.Add(thumbnail); thumbnailFrame.Children.Add(thumbnailStatus);
            DockPanel.SetDock(thumbnailFrame, Dock.Left); row.Children.Add(thumbnailFrame);
            thumbnail.Loaded += async (_, _) => await LoadThumbnailAsync(entry, thumbnail, thumbnailStatus, generation, pageToken);
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var local = entry.CapturedAtUtc.ToLocalTime();
            string time = $"{local:yyyy-MM-dd HH:mm:ss}";
            string starred = entry.Favorite ? "★ " : "";
            var date = new TextBlock { Text = starred + time, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            body.Children.Add(date);
            string size = $"{entry.Width} × {entry.Height}";
            string summary = $"{size}  ·  {entry.PngBytes / 1024d:N0} KiB";
            var dimensions = UiLayout.Caption(summary);
            dimensions.TextWrapping = TextWrapping.NoWrap;
            dimensions.TextTrimming = TextTrimming.CharacterEllipsis;
            dimensions.Margin = new Thickness(0, 3, 0, 0);
            body.Children.Add(dimensions);
            string metadata = string.Join(" · ", new[] { entry.SourceApp }.Concat(entry.Tags).Where(value => !string.IsNullOrWhiteSpace(value)));
            if (entry.RemovedAtUtc is not null) metadata = ("已移除 · " + metadata).TrimEnd(' ', '·');
            TextBlock? info = null;
            if (metadata.Length > 0)
            {
                info = UiLayout.Caption(metadata);
                info.TextWrapping = TextWrapping.NoWrap;
                info.TextTrimming = TextTrimming.CharacterEllipsis;
                info.Margin = new Thickness(0, 3, 0, 0);
                body.Children.Add(info);
            }
            body.ToolTip = $"{starred}{time}\n{summary}" + (metadata.Length > 0 ? "\n" + metadata : "");
            void ArrangeRow()
            {
                bool narrow = row.ActualWidth < 278;
                DockPanel.SetDock(thumbnailFrame, gallery ? Dock.Top : Dock.Left);
                checkbox.VerticalAlignment = gallery ? VerticalAlignment.Top : VerticalAlignment.Center;
                thumbnailFrame.Margin = gallery ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 8, 0);
                thumbnail.Width = gallery ? 96 : narrow ? 52 : 80;
                thumbnail.Height = gallery ? 66 : narrow ? 48 : 64;
                thumbnailStatus.MaxWidth = thumbnail.Width;
                date.Text = gallery ? $"{starred}{local:MM-dd HH:mm}" :
                    narrow ? $"{starred}{local:yyyy-MM-dd}\n{local:HH:mm:ss}" : starred + time;
                dimensions.Text = narrow ? size : summary;
                dimensions.Visibility = gallery ? Visibility.Collapsed : Visibility.Visible;
                if (info is not null) info.Visibility = gallery ? Visibility.Collapsed : Visibility.Visible;
            }
            refreshRowLayout.Add(ArrangeRow);
            row.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeRow(); };
            row.Children.Add(body);
            ArrangeRow();
            list.Items.Add(new ListBoxItem { Tag = entry.Id, Content = row, Padding = new Thickness(7, 6, 7, 6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 68 });
        }
        UpdateBatchSelection();
        previous.IsEnabled = offset > 0; next.IsEnabled = page.HasMore;
        results.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        emptyState.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyTitle.Text = string.IsNullOrWhiteSpace(search.Text) && favoritesOnly.IsChecked != true && includeRemoved.IsChecked != true
            ? "还没有历史图片" : "没有匹配的历史图片";
        status.Text = (rows.Length == 0 ? UiText.T("本地历史 · 0 条") : string.Format(UiText.T("第 {0} 页 · {1} 条。收藏项目不会被容量清理自动删除。"),offset / 50 + 1,rows.Length)) + service.OcrStatus;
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
            feedback.Text = UiText.T("读取中…");
            var png = await service.ReadAsync(repository => repository.ReadPng(entry.Id, token), token);
            BitmapSource bitmap = await Task.Run(() => CreateThumbnail(png, entry.Width, entry.Height), token);
            if (closed || token.IsCancellationRequested || generation != pageGeneration) return;
            thumbnail.Source = bitmap; feedback.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log.Write(DiagnosticEventCode.HistoryReadFailed, error);
            if (!closed && generation == pageGeneration) { feedback.Text = UiText.T("图片不可用"); thumbnail.ToolTip = "图片缺失或校验失败，可重建索引；其他记录仍可使用。"; }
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
    private void SetPreview(BitmapSource? bitmap, string? message = null)
    {
        preview.Source = bitmap;
        previewFeedback.Text = bitmap is null ? message ?? UiText.T("请选择历史图片") : string.Empty;
        previewFeedback.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var action in imageActions) action.IsEnabled = bitmap is not null;
        restoreEditable.IsEnabled = bitmap is not null && Selected?.HasEditableData == true;
    }

    private async Task UpdatePreviewAsync()
    {
        previewRequest?.Cancel();
        long generation = ++previewGeneration;
        UpdatePreviewState();
        UiLayout.ShowCaption(favoriteButton, Selected?.Favorite == true ? UiText.T("取消收藏") : UiText.T("收藏"));
        bool removed = Selected?.RemovedAtUtc.HasValue == true;
        UiLayout.ShowCaption(removalButton, removed ? UiText.T("恢复到列表") : UiText.T("从列表移除"));
        removalButton.ToolTip = removed ? "重新显示在默认历史列表" : "隐藏后，仍可在“显示已移除项目”中恢复";
        loadingTags = true;
        tags.Text = Selected is { } current ? tagDrafts.GetValueOrDefault(current.Id) ?? string.Join(Environment.NewLine, current.Tags) : string.Empty;
        loadingTags = false; ShowDraftStatus();
        SetPreview(null, "正在读取所选图片…");
        if (Selected is not { } selected) { SetPreview(null); commands.IsEnabled = false; return; }
        if (gallery || closed) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(pageLifetime?.Token ?? lifetime.Token);
        previewRequest = request;
        var token = request.Token;
        try
        {
            // Collapse a burst of selection changes before queuing disk work. Decode
            // outside the shared writer lock, and never publish a stale selection.
            await Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            var (png, coverage) = await service.ReadAsync(repository =>
                (repository.ReadPng(selected.Id, token), service.TextSearchEnabled && selected.RemovedAtUtc is null
                    ? repository.GetTextState(selected.Id) : (HistoryTextState?)null), token);
            var bitmap = await Task.Run(() => ImageTransfer.LoadPng(png, 720), token);
            if (closed || token.IsCancellationRequested || generation != previewGeneration) return;
            SetPreview(bitmap); commands.IsEnabled = !busy;
            SetPreviewStatus(selected, coverage);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { log.Write(DiagnosticEventCode.HistoryReadFailed, error); if (!closed && generation == previewGeneration) { SetPreview(null, "无法读取此图片。可尝试重建索引，或移除损坏记录。"); status.Text = "此条图片缺失或校验失败，可重建索引；其他历史仍可使用。"; } }
        finally { if (ReferenceEquals(previewRequest, request)) previewRequest = null; }
    }

    private void OnTextStateChanged(Guid id, string sha, HistoryTextState state)
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (closed || busy || gallery || !service.TextSearchEnabled || Selected is not { } row ||
                row.Id != id || row.Sha256 != sha || row.RemovedAtUtc is not null) return;
            SetPreviewStatus(row, state);
        }, DispatcherPriority.Background);
    }

    private void SetPreviewStatus(HistoryEntry selected, HistoryTextState? state)
    {
        status.Text = string.Format(UiText.T("第 {0} 页 · {1} 条。收藏项目不会被容量清理自动删除。"),offset / 50 + 1,entries.Count) +
            (selected.HasEditableData ? UiText.T(" 此项保留可编辑原图，遮挡前内容仍可恢复。导出、贴图仅使用合成图片。") : UiText.T(" 此项仅含合成图片。"));
        if (service.TextSearchEnabled) status.Text += state switch
        {
            HistoryTextState.Indexed => " · 可按图中文字搜索",
            HistoryTextState.Empty => " · 未识别到文字",
            HistoryTextState.Partial => " · 仅索引了部分文字",
            HistoryTextState.TooLarge => " · 超出识别尺寸，请裁剪后重试",
            HistoryTextState.Failed => " · 识别失败，可在索引维护中重试",
            HistoryTextState.Pending => " · 等待文字索引",
            _ => ""
        };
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
