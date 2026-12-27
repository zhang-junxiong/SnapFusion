using System.Windows;
using System.Windows.Controls;

namespace SnapFusion.App;

/// <summary>Shared spacing and form composition for full pages and utility windows.</summary>
internal static class UiLayout
{
    internal static TextBlock PageTitle(string title) => new()
    {
        Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
    };

    // Keep the stable command name for accessibility and keyboard automation.
    internal static void ShowCaption(ContentControl control, string label)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextProperty, label);
        control.ContentTemplate = new DataTemplate { VisualTree = text };
        System.Windows.Automation.AutomationProperties.SetName(control, label);
    }

    internal static TextBlock Caption(string text) => Text(text, 12, "MutedForegroundBrush");
    internal static TextBlock Text(string text, double size = 14, string brush = "ForegroundBrush")
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }

    internal static Border Card(UIElement content, Thickness? padding = null)
    {
        var card = new Border { Child = content, Padding = padding ?? new Thickness(16),
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return card;
    }

    internal static void ApplyTableTheme(DataGrid table)
    {
        table.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        table.SetResourceReference(Control.ForegroundProperty, "ForegroundBrush");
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

    internal static StackPanel Section(Panel parent, string title)
    {
        var content = new StackPanel();
        var heading = Text(title, 15); heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new Thickness(0, 0, 0, 10); content.Children.Add(heading);
        var card = Card(content); card.Margin = new Thickness(0, 0, 0, 12);
        parent.Children.Add(card); return content;
    }

    // A label and its editor wrap together, never onto separate lines.
    internal static void Field(Panel parent, string label, Control editor)
    {
        var field = new StackPanel { Margin = new Thickness(0, 0, 12, 8) };
        field.Children.Add(new Label { Content = label, Target = editor, Padding = new Thickness(2, 0, 0, 4), FontSize = 12 });
        editor.VerticalAlignment = VerticalAlignment.Center;
        if (editor is TextBox { AcceptsReturn: false }) { editor.Height = 34; editor.Padding = new Thickness(8, 3, 8, 3); }
        editor.Margin = new Thickness(0); field.Children.Add(editor); parent.Children.Add(field);
    }

    internal static Expander Details(string title, UIElement content)
        => new() { Header = title, Content = content, Margin = new Thickness(0, 2, 0, 8), FontSize = 12 };
}
