using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class ScreenshotAiReviewWindow
{
    private readonly Expander evidencePicker = new() { Visibility = Visibility.Collapsed, Header = "核对本地识别结果" };
    private Rectangle? evidenceMarker;

    private void AttachEvidenceMarker(Canvas canvas)
    {
        evidenceMarker = new Rectangle
        {
            Stroke = Brushes.DodgerBlue, StrokeThickness = Math.Max(2, canvas.Width / 300),
            Fill = new SolidColorBrush(Color.FromArgb(45, 30, 144, 255)), IsHitTestVisible = false,
            Visibility = Visibility.Hidden
        };
        canvas.Children.Add(evidenceMarker);
    }

    private void MarkEvidence(RecognitionItem line)
    {
        if (evidenceMarker is not { } marker) return;
        if (line.Bounds is not { } bounds) { marker.Visibility = Visibility.Hidden; return; }
        Canvas.SetLeft(marker, bounds.X); Canvas.SetTop(marker, bounds.Y);
        marker.Width = bounds.Width; marker.Height = bounds.Height;
        marker.Visibility = Visibility.Visible;
    }

    internal void ShowEvidence(IReadOnlyList<RecognitionItem> lines)
    {
        var stack = new StackPanel();
        var actions = new WrapPanel();
        var all = new CheckBox { Content = "全选", Margin = new(0, 6, 10, 0) };
        var apply = new Button { Content = "用勾选行替换随图文字", IsEnabled = false };
        var checkboxes = new List<CheckBox>(lines.Count);
        var list = new StackPanel();
        var selected = new HashSet<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            int index = i;
            var row = new CheckBox { Content = lines[index].Text, Margin = new(0, 2, 0, 2) };
            row.GotKeyboardFocus += (_, _) => MarkEvidence(lines[index]);
            row.MouseEnter += (_, _) => MarkEvidence(lines[index]);
            row.Checked += (_, _) => { selected.Add(index); apply.IsEnabled = true; MarkEvidence(lines[index]); };
            row.Unchecked += (_, _) => { selected.Remove(index); apply.IsEnabled = selected.Count != 0; };
            checkboxes.Add(row);
            list.Children.Add(row);
        }
        all.Click += (_, _) => { foreach (var row in checkboxes) row.IsChecked = all.IsChecked; };
        apply.Click += (_, _) =>
        {
            if (sourceText.Text.Length > 0 && MessageBox.Show(this, "要用选中的识别行替换已编辑的随图文字吗？",
                "核对文字", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            sourceText.Text = string.Join(Environment.NewLine, selected.Order().Select(i => lines[i].Text));
            if (evidenceMarker is not null) evidenceMarker.Visibility = Visibility.Hidden;
            evidencePicker.IsExpanded = false;
            sourceText.Focus();
            sourceText.BringIntoView();
        };
        actions.Children.Add(all); actions.Children.Add(apply);
        stack.Children.Add(actions);
        stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        evidencePicker.Content = stack; evidencePicker.Visibility = Visibility.Visible; evidencePicker.IsExpanded = true;
        evidencePicker.BringIntoView();
    }
}
