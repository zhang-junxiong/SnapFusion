using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Pin.Windows;

namespace SnapFusion.App;

internal sealed class PinManagementView : UserControl
{
    private readonly PinManager pins;
    private readonly PinLayoutStore store;
    private readonly ObservableCollection<Row> rows = [];
    private readonly DataGrid table = new() { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow, CanUserAddRows = false, CanUserDeleteRows = false, RowHeight = 48, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly ComboBox filter = new() { Width = 170, DisplayMemberPath = nameof(GroupChoice.Label) };
    private readonly TextBox groupName = new() { Width = 160, MaxLength = 48 };
    private readonly TextBox presetName = new() { Width = 160, MaxLength = 48 };
    private readonly ComboBox presets = new() { Width = 170, DisplayMemberPath = nameof(PinLayoutPreset.Name) };
    private readonly TextBlock summary = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<Button> selectedActions = [];
    private readonly List<Button> presetActions = [];
    private bool presetsReadable = true;
    private bool refreshing;

    internal Func<string, bool>? ConfirmOperation { get; set; }

    internal PinManagementView(PinManager pins, PinLayoutStore store, FrameworkElement? toolbar = null)
    {
        this.pins = pins; this.store = store;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        SetResourceReference(ForegroundProperty, "ForegroundBrush");
        var root = new DockPanel { Margin = new Thickness(24) }; Content = root;
        var top = new StackPanel();
        UiLayout.ApplyTableTheme(table);
        var topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(topScroll, Dock.Top); root.Children.Add(topScroll);
        var heading = new DockPanel();
        var title = UiLayout.PageTitle(UiText.T("贴图管理"));
        heading.Children.Add(title);
        var subtitle = UiLayout.Caption("Ctrl / Shift 多选 · Ctrl+A 全选当前分组");
        subtitle.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(subtitle, Dock.Right); heading.Children.Add(subtitle);
        summary.VerticalAlignment = VerticalAlignment.Center; summary.FontSize = 12;
        summary.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.Children.Add(summary);
        top.Children.Add(heading);
        if (toolbar is Panel imports)
        {
            foreach (Button button in imports.Children.OfType<Button>())
            {
                button.Padding = new Thickness(7, 4, 7, 4);
                button.Margin = new Thickness(0, 0, 4, 4);
                if (Equals(button.Content, UiText.T("剪贴板贴图"))) button.Style = UiTheme.Style("PrimaryButton");
                if (Equals(button.Content, UiText.T("显示 / 隐藏贴图"))) UiLayout.ShowCaption(button, UiText.T("显示 / 隐藏"));
            }
        }
        if (toolbar is not null) top.Children.Add(toolbar);
        var groups = new WrapPanel(); top.Children.Add(groups);
        Label(groups, UiText.T("筛选分组"), filter); Label(groups, UiText.T("分组名称"), groupName);
        Button(groups, UiText.T("设置分组"), () => { pins.AssignGroup(Selected(), groupName.Text); status.Text = "已设置所选贴图的分组；名称留空可取消分组。"; }, selected: true);
        var actions = new WrapPanel(); top.Children.Add(actions);
        Button(actions, UiText.T("锁定"), () => { pins.SetLocked(Selected(), true); status.Text = "已锁定位置、尺寸、旋转和镜像；仍可隐藏、关闭或应用布局。"; }, selected: true);
        Button(actions, UiText.T("解锁"), () => { pins.SetLocked(Selected(), false); status.Text = "已解锁所选贴图。"; }, selected: true);
        Button(actions, UiText.T("显示"), () => { pins.SetVisible(Selected(), true); status.Text = "已显示所选贴图。"; }, selected: true);
        Button(actions, UiText.T("隐藏"), () => { pins.SetVisible(Selected(), false); status.Text = "已隐藏所选贴图。"; }, selected: true);
        Button(actions, UiText.T("关闭所选…"), () => { var ids = Selected(); if (Confirm($"关闭所选的 {ids.Length} 张贴图？尚未保存的图片将无法从贴图恢复。")) { pins.CloseSelected(ids); status.Text = $"已关闭 {ids.Length} 张贴图。"; } }, selected: true);
        var bottom = new StackPanel();
        var bottomScroll = new ScrollViewer { Content = bottom, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(bottomScroll, Dock.Bottom); root.Children.Add(bottomScroll);
        var layoutHeading = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        var layoutTitle = UiLayout.Text("布局预设", 14);
        layoutTitle.FontWeight = FontWeights.SemiBold;
        layoutHeading.Children.Add(layoutTitle);
        var layoutHint = UiLayout.Caption("只保存位置和样式，按创建顺序匹配相同数量的贴图。");
        layoutHint.Margin = new Thickness(12, 2, 0, 0);
        layoutHeading.Children.Add(layoutHint);
        bottom.Children.Add(layoutHeading);
        var presetRows = new WrapPanel(); bottom.Children.Add(presetRows);
        var save = new WrapPanel { Margin = new Thickness(0, 0, 16, 0) }; presetRows.Children.Add(save);
        Label(save, UiText.T("布局名称"), presetName);
        Button(save, UiText.T("保存所选布局…"), SaveLayout, selected: true, preset: true);
        var load = new WrapPanel(); presetRows.Children.Add(load);
        Label(load, UiText.T("已存布局"), presets);
        Button(load, UiText.T("应用布局"), ApplyLayout, selected: true, preset: true);
        Button(load, UiText.T("删除布局…"), DeleteLayout, preset: true);
        bottom.Children.Add(status);
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Image)));
        image.SetValue(Image.WidthProperty, 64.0); image.SetValue(Image.HeightProperty, 40.0); image.SetValue(Image.StretchProperty, Stretch.Uniform);
        table.Columns.Add(new DataGridTemplateColumn { Header = UiText.T("预览"), CellTemplate = new DataTemplate { VisualTree = image }, Width = 76 });
        Column("顺序", nameof(Row.Order), 55); Column("分组", nameof(Row.Group), 140); Column("尺寸 / 缩放", nameof(Row.Size), 190);
        Column("状态", nameof(Row.State), 110); Column("位置", nameof(Row.Position), 130);
        table.ItemsSource = rows; root.Children.Add(table);
        CollectionViewSource.GetDefaultView(rows).Filter = item => filter.SelectedItem is not GroupChoice choice || choice.Name is null || ((Row)item).Snapshot.GroupName.Equals(choice.Name, StringComparison.OrdinalIgnoreCase);
        filter.SelectionChanged += (_, _) => { if (!refreshing) { CollectionViewSource.GetDefaultView(rows).Refresh(); UpdateActions(); } };
        table.SelectionChanged += (_, _) => UpdateActions(); presets.SelectionChanged += (_, _) => UpdateActions();
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 410;
            bool narrow = e.NewSize.Width < 730;
            root.Margin = compact ? new Thickness(12, 6, 12, 4) : new Thickness(20, 16, 20, 10);
            subtitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            title.FontSize = compact ? 18 : 22;
            heading.Margin = new Thickness(0, 0, 0, compact ? 1 : 10);
            summary.Margin = new Thickness(0);
            layoutHeading.Margin = new Thickness(0, compact ? 3 : 10, 0, compact ? 3 : 6);
            filter.Width = groupName.Width = narrow ? 116 : 154;
            presetName.Width = presets.Width = narrow ? 90 : 140;
            save.Margin = new Thickness(0, 0, narrow ? 4 : 16, 0);
            double contentHeight = Math.Max(0, e.NewSize.Height - root.Margin.Top - root.Margin.Bottom);
            double topBudget = compact ? 139 : 222;
            topScroll.MaxHeight = Math.Min(topBudget, Math.Max(0, contentHeight - 150));
            bottomScroll.MaxHeight = Math.Max(0, contentHeight - topScroll.MaxHeight - 86);
        };
        timer.Tick += (_, _) => { if (IsVisible) Refresh(); };

        ReloadPresets(); Refresh(); timer.Start();

    }
    internal void Close() { timer.Stop(); rows.Clear(); table.ItemsSource = null; }
    private void Column(string title, string property, int width)
    {
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        text.Setters.Add(new Setter(MarginProperty, new Thickness(7, 0, 4, 0)));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        text.Setters.Add(new Setter(ToolTipProperty, new Binding(property)));
        table.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(property), ElementStyle = text,
            Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = property switch
            {
                nameof(Row.Order) => 48, nameof(Row.Size) => 138, nameof(Row.State) => 88,
                nameof(Row.Position) => 85, _ => 64
            } });
    }
    private static void Label(Panel panel, string text, Control control)
    {
        var field = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 4) };
        field.Children.Add(new Label { Content = text, Target = control, FontSize = 12, Padding = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center });
        control.Margin = new Thickness(0); control.MinHeight = 32;
        control.Padding = new Thickness(7, 3, 7, 3);
        field.Children.Add(control); panel.Children.Add(field);
        System.Windows.Automation.AutomationProperties.SetName(control, text);
    }
    private void Button(Panel panel, string text, Action action, bool selected = false, bool preset = false)
    {
        var button = new Button { Content = text, MinHeight = 32, Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 5, 4), VerticalAlignment = VerticalAlignment.Bottom };
        if (text == UiText.T("关闭所选…") || text == UiText.T("删除布局…"))
        {
            button.Style = UiTheme.Style("GhostButton");
            button.SetResourceReference(ForegroundProperty, "DangerBrush");
        }
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                status.Text = error is ArgumentException or InvalidOperationException ? error.Message : UiErrors.Describe(error);
            }
            finally { Refresh(); }
        };
        if (selected) selectedActions.Add(button); if (preset) presetActions.Add(button); panel.Children.Add(button);
    }
    private Guid[] Selected() => table.SelectedItems.Cast<Row>().Select(row => row.Snapshot.Id).ToArray();
    private bool Confirm(string message) => ConfirmOperation?.Invoke(message) ?? MessageBox.Show(Window.GetWindow(this), message, UiText.T("贴图管理"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    private void SaveLayout()
    {
        var layout = pins.CaptureLayout(Selected(), presetName.Text);
        bool exists = store.Load().Any(item => item.Name.Equals(layout.Name, StringComparison.OrdinalIgnoreCase));
        if (exists && !Confirm($"覆盖布局“{layout.Name}”？已有布局设置将被替换。")) return;
        store.Save(layout, overwrite: exists); ReloadPresets(layout.Name); status.Text = $"已保存 {layout.Slots.Count} 张贴图的布局；图片未写入布局文件。";
    }
    private void ApplyLayout()
    {
        if (presets.SelectedItem is not PinLayoutPreset layout) return;
        pins.ApplyLayout(Selected(), layout); status.Text = "已按创建顺序应用布局；图片、分组和鼠标穿透状态保留。";
    }
    private void DeleteLayout()
    {
        if (presets.SelectedItem is not PinLayoutPreset layout || !Confirm($"删除布局“{layout.Name}”？当前贴图不会关闭。")) return;
        store.Delete(layout.Name); ReloadPresets(); status.Text = "已删除布局，当前贴图保持不变。";
    }
    private void ReloadPresets(string? name = null)
    {
        try
        {
            var values = store.Load(); presets.ItemsSource = values;
            presets.SelectedItem = values.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? values.FirstOrDefault();
            presetsReadable = true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { presetsReadable = false; status.Text = "布局文件无法读取，已停用布局操作并保留原文件；分组和贴图操作仍可使用。"; }
    }
    internal void Refresh()
    {
        var snapshots = pins.Snapshots;
        var windows = pins.Windows;
        bool same = rows.Count == snapshots.Count && filter.ItemsSource is not null;
        for (int i = 0; same && i < snapshots.Count; i++)
            same = rows[i].Snapshot == snapshots[i] && ReferenceEquals(rows[i].Image, windows[i].GetImage());
        if (same) return;
        refreshing = true;
        try
        {
            var ids = snapshots.Select(item => item.Id).ToHashSet();
            var view = CollectionViewSource.GetDefaultView(rows);
            bool groupsChanged = filter.ItemsSource is null || snapshots.Count != rows.Count;
            bool orderChanged = false;
            for (int i = rows.Count - 1; i >= 0; i--) if (!ids.Contains(rows[i].Snapshot.Id)) rows.RemoveAt(i);
            for (int i = 0; i < snapshots.Count; i++)
            {
                var snapshot = snapshots[i];
                var bitmap = windows[i].GetImage();
                if (i == rows.Count)
                {
                    rows.Add(new Row(snapshot, bitmap, i + 1));
                    groupsChanged = true;
                    continue;
                }
                var row = rows[i];
                groupsChanged |= row.Snapshot.GroupName != snapshot.GroupName;
                orderChanged |= row.Order != i + 1 || row.Snapshot != snapshot;
                row.Update(snapshot, bitmap, i + 1);
            }
            if (!groupsChanged && (!orderChanged || view.SortDescriptions.Count == 0)) return;
            string? selectedGroup = (filter.SelectedItem as GroupChoice)?.Name;
            var choices = new[] { new GroupChoice(null, "全部贴图"), new GroupChoice("", "未分组") }.Concat(snapshots.Select(item => item.GroupName).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).Select(name => new GroupChoice(name, name))).ToArray();
            if (filter.ItemsSource is not GroupChoice[] old || !old.SequenceEqual(choices))
            {
                filter.ItemsSource = choices; filter.SelectedItem = choices.FirstOrDefault(item => string.Equals(item.Name, selectedGroup, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            }
            if (selectedGroup is not null || view.SortDescriptions.Count != 0)
            {
                var selected = table.SelectedItems.Cast<Row>().ToArray();
                view.Refresh();
                foreach (var row in selected)
                    if (view.Contains(row) && !table.SelectedItems.Contains(row)) table.SelectedItems.Add(row);
            }
        }
        finally { refreshing = false; UpdateActions(); }
    }
    private void UpdateActions()
    {
        bool selected = table.SelectedItems.Count > 0;
        foreach (var button in selectedActions) button.IsEnabled = selected;
        foreach (var button in presetActions) button.IsEnabled = presetsReadable && (!selectedActions.Contains(button) || selected) && (Equals(button.Content, UiText.T("保存所选布局…")) || presets.SelectedItem is PinLayoutPreset);
        summary.Text = rows.Count == 0 ? UiText.T("暂无贴图，可从剪贴板或文件添加。") : $"共 {rows.Count} 张 · 筛选结果 {table.Items.Count} 张 · 已选 {table.SelectedItems.Count} 张";
    }
    private sealed record GroupChoice(string? Name, string Label);
    internal sealed class Row(PinSnapshot snapshot, BitmapSource image, int order) : INotifyPropertyChanged
    {
        public PinSnapshot Snapshot { get; private set; } = snapshot;
        public BitmapSource Image { get; private set; } = image;
        public int Order { get; private set; } = order;
        public string Group => Snapshot.GroupName.Length == 0 ? "未分组" : Snapshot.GroupName;
        public string Size => $"{Snapshot.Bounds.Width} × {Snapshot.Bounds.Height} · {Snapshot.Zoom:P0}";
        public string State => (Snapshot.Visible ? UiText.T("显示") : UiText.T("隐藏")) + (Snapshot.Locked ? " · 已锁定" : "");
        public string Position => $"{Snapshot.Bounds.X}, {Snapshot.Bounds.Y}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update(PinSnapshot value, BitmapSource bitmap, int index)
        {
            if (Snapshot == value && ReferenceEquals(Image, bitmap) && Order == index) return;
            Snapshot = value; Image = bitmap; Order = index; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
}
