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
        ApplyTableTheme();
        var topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(topScroll, Dock.Top); root.Children.Add(topScroll);
        top.Children.Add(new TextBlock { Text = "贴图管理", FontSize = 24, FontWeight = FontWeights.SemiBold });
        var subtitle = UiLayout.Caption("Ctrl / Shift 多选 · Ctrl+A 全选当前分组"); subtitle.Margin = new Thickness(0, 4, 0, 12); top.Children.Add(subtitle);
        var groups = new WrapPanel(); top.Children.Add(groups);
        Label(groups, "筛选分组", filter); Label(groups, "分组名称", groupName);
        Button(groups, "设置分组", () => { pins.AssignGroup(Selected(), groupName.Text); status.Text = "已设置所选贴图的分组；名称留空可取消分组。"; }, selected: true);
        var actions = new WrapPanel(); top.Children.Add(actions);
        Button(actions, "锁定", () => { pins.SetLocked(Selected(), true); status.Text = "已锁定位置、尺寸、旋转和镜像；仍可隐藏、关闭或应用布局。"; }, selected: true);
        Button(actions, "解锁", () => { pins.SetLocked(Selected(), false); status.Text = "已解锁所选贴图。"; }, selected: true);
        Button(actions, "显示", () => { pins.SetVisible(Selected(), true); status.Text = "已显示所选贴图。"; }, selected: true);
        Button(actions, "隐藏", () => { pins.SetVisible(Selected(), false); status.Text = "已隐藏所选贴图。"; }, selected: true);
        Button(actions, "关闭所选…", () => { var ids = Selected(); if (Confirm($"关闭所选的 {ids.Length} 张贴图？尚未保存的图片将无法从贴图恢复。")) { pins.CloseSelected(ids); status.Text = $"已关闭 {ids.Length} 张贴图。"; } }, selected: true);
        top.Children.Add(summary);
        var bottom = new StackPanel();
        var bottomScroll = new ScrollViewer { Content = bottom, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(bottomScroll, Dock.Bottom); root.Children.Add(bottomScroll);
        root.SizeChanged += (_, e) =>
        {
            root.Margin = new Thickness(e.NewSize.Height < 400 ? 12 : 24);
            subtitle.Visibility = e.NewSize.Height < 400 ? Visibility.Collapsed : Visibility.Visible;
            topScroll.MaxHeight = e.NewSize.Height < 400 ? e.NewSize.Height * .32
                : Math.Max(e.NewSize.Height * .32, Math.Min(240, e.NewSize.Height * .48));
            bottomScroll.MaxHeight = e.NewSize.Height * .32;
        };
        var layoutTitle = UiLayout.Text("布局预设", 14); layoutTitle.FontWeight = FontWeights.SemiBold; layoutTitle.Margin = new Thickness(0, 12, 0, 6); bottom.Children.Add(layoutTitle);
        var layoutHint = UiLayout.Caption("布局不含图片；按创建顺序匹配，所选数量须与预设一致。"); layoutHint.Margin = new Thickness(0, 0, 0, 8); bottom.Children.Add(layoutHint);
        var presetRows = new WrapPanel(); bottom.Children.Add(presetRows);
        var save = new WrapPanel { Margin = new Thickness(0, 0, 16, 0) }; presetRows.Children.Add(save);
        Label(save, "布局名称", presetName);
        Button(save, "保存所选布局…", SaveLayout, selected: true, preset: true);
        var load = new WrapPanel(); presetRows.Children.Add(load);
        Label(load, "已存布局", presets);
        Button(load, "应用布局", ApplyLayout, selected: true, preset: true);
        Button(load, "删除布局…", DeleteLayout, preset: true);
        bottom.Children.Add(status);
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Image)));
        image.SetValue(Image.WidthProperty, 64.0); image.SetValue(Image.HeightProperty, 40.0); image.SetValue(Image.StretchProperty, Stretch.Uniform);
        table.Columns.Add(new DataGridTemplateColumn { Header = "预览", CellTemplate = new DataTemplate { VisualTree = image }, Width = 76 });
        Column("顺序", nameof(Row.Order), 55); Column("分组", nameof(Row.Group), 140); Column("尺寸 / 缩放", nameof(Row.Size), 190);
        Column("状态", nameof(Row.State), 110); Column("位置", nameof(Row.Position), 130);
        table.ItemsSource = rows; root.Children.Add(table);
        CollectionViewSource.GetDefaultView(rows).Filter = item => filter.SelectedItem is not GroupChoice choice || choice.Name is null || ((Row)item).Snapshot.GroupName.Equals(choice.Name, StringComparison.OrdinalIgnoreCase);
        filter.SelectionChanged += (_, _) => { if (!refreshing) { CollectionViewSource.GetDefaultView(rows).Refresh(); UpdateActions(); } };
        table.SelectionChanged += (_, _) => UpdateActions(); presets.SelectionChanged += (_, _) => UpdateActions();
        if (toolbar is not null) top.Children.Insert(Math.Min(2, top.Children.Count), toolbar);
        timer.Tick += (_, _) => { if (IsVisible) Refresh(); };

        ReloadPresets(); Refresh(); timer.Start();

    }
    internal void Close() { timer.Stop(); rows.Clear(); table.ItemsSource = null; }
    private void ApplyTableTheme()
    {
        table.SetResourceReference(BackgroundProperty, "SurfaceAltBrush");
        table.SetResourceReference(ForegroundProperty, "ForegroundBrush");
        table.SetResourceReference(DataGrid.RowBackgroundProperty, "SurfaceBrush");
        table.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        table.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "BorderBrush");
        table.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        var row = new Style(typeof(DataGridRow));
        row.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("ForegroundBrush")));
        table.RowStyle = row;
        var cell = new Style(typeof(DataGridCell));
        cell.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("ForegroundBrush")));
        cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SelectionBrush")));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("ForegroundBrush")));
        cell.Triggers.Add(selected); table.CellStyle = cell;
        var heading = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        heading.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SurfaceAltBrush")));
        heading.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("MutedForegroundBrush")));
        heading.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 7, 8, 7)));
        heading.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("BorderBrush")));
        heading.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        table.ColumnHeaderStyle = heading;
    }
    private void Column(string title, string property, int width) => table.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(property), Width = width });
    private static void Label(Panel panel, string text, Control control)
    {
        UiLayout.Field(panel, text, control);
        System.Windows.Automation.AutomationProperties.SetName(control, text);
    }
    private void Button(Panel panel, string text, Action action, bool selected = false, bool preset = false)
    {
        var button = new Button { Content = text, MinHeight = 34, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 8), VerticalAlignment = VerticalAlignment.Bottom };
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
    private bool Confirm(string message) => ConfirmOperation?.Invoke(message) ?? MessageBox.Show(Window.GetWindow(this), message, "贴图管理", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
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
        refreshing = true;
        try
        {
            var snapshots = pins.Snapshots; var ids = snapshots.Select(item => item.Id).ToHashSet();
            for (int i = rows.Count - 1; i >= 0; i--) if (!ids.Contains(rows[i].Snapshot.Id)) rows.RemoveAt(i);
            for (int i = 0; i < snapshots.Count; i++)
            {
                var snapshot = snapshots[i]; var row = rows.FirstOrDefault(item => item.Snapshot.Id == snapshot.Id);
                if (row is null) rows.Add(new Row(snapshot, pins.Windows[i].GetImage(), i + 1));
                else row.Update(snapshot, pins.Windows[i].GetImage(), i + 1);
            }
            string? selectedGroup = (filter.SelectedItem as GroupChoice)?.Name;
            var choices = new[] { new GroupChoice(null, "全部贴图"), new GroupChoice("", "未分组") }.Concat(snapshots.Select(item => item.GroupName).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).Select(name => new GroupChoice(name, name))).ToArray();
            if (filter.ItemsSource is not GroupChoice[] old || !old.SequenceEqual(choices))
            {
                filter.ItemsSource = choices; filter.SelectedItem = choices.FirstOrDefault(item => string.Equals(item.Name, selectedGroup, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            }
            CollectionViewSource.GetDefaultView(rows).Refresh();
        }
        finally { refreshing = false; UpdateActions(); }
    }
    private void UpdateActions()
    {
        bool selected = table.SelectedItems.Count > 0;
        foreach (var button in selectedActions) button.IsEnabled = selected;
        foreach (var button in presetActions) button.IsEnabled = presetsReadable && (!selectedActions.Contains(button) || selected) && (Equals(button.Content, "保存所选布局…") || presets.SelectedItem is PinLayoutPreset);
        summary.Text = rows.Count == 0 ? "暂无贴图，可从剪贴板或文件添加。" : $"共 {rows.Count} 张 · 筛选结果 {table.Items.Count} 张 · 已选 {table.SelectedItems.Count} 张";
    }
    private sealed record GroupChoice(string? Name, string Label);
    internal sealed class Row(PinSnapshot snapshot, BitmapSource image, int order) : INotifyPropertyChanged
    {
        public PinSnapshot Snapshot { get; private set; } = snapshot;
        public BitmapSource Image { get; private set; } = image;
        public int Order { get; private set; } = order;
        public string Group => Snapshot.GroupName.Length == 0 ? "未分组" : Snapshot.GroupName;
        public string Size => $"{Snapshot.Bounds.Width} × {Snapshot.Bounds.Height} · {Snapshot.Zoom:P0}";
        public string State => (Snapshot.Visible ? "显示" : "隐藏") + (Snapshot.Locked ? " · 已锁定" : "");
        public string Position => $"{Snapshot.Bounds.X}, {Snapshot.Bounds.Y}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update(PinSnapshot value, BitmapSource bitmap, int index)
        {
            if (Snapshot == value && ReferenceEquals(Image, bitmap) && Order == index) return;
            Snapshot = value; Image = bitmap; Order = index; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
}
