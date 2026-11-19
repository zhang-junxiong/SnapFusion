using System.Windows;
using System.Windows.Controls;

namespace SnapFusion.App;

/// <summary>Shared spacing and form composition for full pages and utility windows.</summary>
internal static class UiLayout
{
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
