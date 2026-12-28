using System.Data;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed class LocalTableWindow : Window
{
    internal LocalTableWindow(BitmapSource source, LocalTableLayout layout, Action<string>? writeClipboard = null)
    {
        Title = "本地表格识别";
        Width = 880; Height = 650; MinWidth = 480; MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(14) };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
            Text = layout.NeedsReview ? "有文字跨越了列边界，请对照原图校正。双击单元格可修改。" :
                "点击原图或单元格可相互定位。双击修改，复制后可直接粘贴进 Excel。" };
        if (layout.Cells.Cast<string?>().Any(cell => cell is not null &&
            cell.Any(c => c is >= '\u3400' and <= '\u9fff') && cell.Any(char.IsAsciiLetterOrDigit)))
            hint.Text += " 中英文或数字混排时，词间空格可能需要手动补正。";
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,8,0,0) };
        var copy = new Button { Content = "复制为 TSV", Style = UiTheme.Style("PrimaryButton") };
        UiTheme.SetButtonIcon(copy, "copy");
        var close = new Button { Content = "关闭", Margin = new Thickness(8,0,0,0), IsCancel = true };
        var identifiers = new CheckBox { Content = "保留前导零和长编号", VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        actions.Children.Add(copy); actions.Children.Add(close); actions.Children.Add(identifiers);
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        var split = new Grid();
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        split.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var canvas = new Canvas { Width = source.PixelWidth, Height = source.PixelHeight };
        canvas.Children.Add(new Image { Source = source, Width = source.PixelWidth, Height = source.PixelHeight, Stretch = Stretch.Fill });
        var marker = new Rectangle { Stroke = Brushes.DodgerBlue, Fill = new SolidColorBrush(Color.FromArgb(50,32,128,235)),
            StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Hidden };
        canvas.Children.Add(marker);
        split.Children.Add(new Viewbox { Child = canvas, Stretch = Stretch.Uniform });
        var divider = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows };
        divider.SetResourceReference(BackgroundProperty, "BorderStrongBrush");
        Grid.SetRow(divider, 1); split.Children.Add(divider);
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            CanUserSortColumns = false, CanUserReorderColumns = false, SelectionUnit = DataGridSelectionUnit.Cell,
            EnableColumnVirtualization = true, EnableRowVirtualization = true };
        UiLayout.ApplyTableTheme(grid);
        var data = new DataTable { Locale = CultureInfo.InvariantCulture };
        for (int col = 0; col < layout.Cells.GetLength(1); col++)
        {
            string key = "C" + (col + 1).ToString(CultureInfo.InvariantCulture);
            data.Columns.Add(key, typeof(string));
            grid.Columns.Add(new DataGridTextColumn { Header = (col + 1).ToString(CultureInfo.InvariantCulture),
                Binding = new Binding("[" + key + "]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });
        }
        for (int row = 0; row < layout.Cells.GetLength(0); row++)
        {
            var cells = data.NewRow();
            for (int col = 0; col < data.Columns.Count; col++) cells[col] = layout.Cells[row, col] ?? "";
            data.Rows.Add(cells);
        }
        grid.ItemsSource = data.DefaultView;
        Grid.SetRow(grid, 2); split.Children.Add(grid); root.Children.Add(split); Content = root;
        grid.CurrentCellChanged += (_, _) =>
        {
            if (grid.CurrentCell.Item is not DataRowView item || grid.CurrentCell.Column is null) return;
            int col = grid.CurrentCell.Column.DisplayIndex, row = data.Rows.IndexOf(item.Row);
            if (row < 0 || col < 0) return;
            Canvas.SetLeft(marker, layout.X[col]); Canvas.SetTop(marker, layout.Y[row]);
            marker.Width = layout.X[col + 1] - layout.X[col]; marker.Height = layout.Y[row + 1] - layout.Y[row];
            marker.Visibility = Visibility.Visible;
        };
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            var p = e.GetPosition(canvas);
            int col = layout.ColumnAt((int)p.X), row = layout.RowAt((int)p.Y);
            var cell = new DataGridCellInfo(data.DefaultView[row], grid.Columns[col]);
            grid.CurrentCell = cell; grid.SelectedCells.Clear(); grid.SelectedCells.Add(cell);
            grid.ScrollIntoView(cell.Item, cell.Column); grid.Focus();
        };
        copy.Click += (_, _) =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true)) return;
            try
            {
                string tsv = LocalTableLayout.ToTsv(data.Rows.Cast<DataRow>().Select(r =>
                    data.Columns.Cast<DataColumn>().Select(c => r[c] as string ?? "")), identifiers.IsChecked == true);
                (writeClipboard ?? Clipboard.SetText)(tsv);
                hint.Text = "表格已复制，可以粘贴到 Excel。";
            }
            catch (COMException) { hint.Text = "剪贴板被占用，请再次点击复制。"; }
        };
    }
}
