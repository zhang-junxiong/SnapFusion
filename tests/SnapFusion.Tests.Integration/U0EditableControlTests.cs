using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace SnapFusion.Tests.Integration;

public sealed class U0EditableControlTests
{
    [Fact]
    public Task EditableComboBoxExposesItsTypedValueThroughTheNamedPart() => OnSta(() =>
    {
        var combo = new ComboBox { Style = ComboStyle(), IsEditable = true, Width = 140 };
        combo.Items.Add("12");
        combo.Items.Add("24");
        combo.Text = "24";
        combo.ApplyTemplate();

        var editor = combo.Template.FindName("PART_EditableTextBox", combo) as TextBox;
        Assert.NotNull(editor);
        Assert.Equal(Visibility.Visible, editor!.Visibility);
        Assert.Equal("24", editor.Text);
        Assert.Equal("24", combo.Text);
        editor.ApplyTemplate();
        Assert.IsType<ScrollViewer>(editor.Template.FindName("PART_ContentHost", editor));
        Assert.Null(editor.Template.FindName("ring", editor));
        Assert.Null(editor.FocusVisualStyle);

        editor.Text = "27";
        Assert.Equal("27", combo.Text);
    });

    [Fact]
    public Task NonEditableComboBoxHidesTheEditorAndShowsTheSelection() => OnSta(() =>
    {
        var combo = new ComboBox { Style = ComboStyle(), Width = 140 };
        combo.Items.Add("适应");
        combo.SelectedIndex = 0;
        combo.ApplyTemplate();

        var editor = combo.Template.FindName("PART_EditableTextBox", combo) as TextBox;
        var content = combo.Template.FindName("content", combo) as ContentPresenter;
        Assert.NotNull(editor);
        Assert.NotNull(content);
        Assert.Equal(Visibility.Collapsed, editor!.Visibility);
        Assert.Equal(Visibility.Visible, content!.Visibility);
    });

    [Fact]
    public Task ObjectSelectionShowsItsDisplayMemberInsteadOfTheRecordDump() => OnSta(() =>
    {
        var first = new DisplayChoice("屏幕 1 · 2560 × 1600", 101);
        var second = new DisplayChoice("屏幕 2 · 1920 × 1080", 202);
        var combo = new ComboBox { Style = ComboStyle(), Width = 260, DisplayMemberPath = nameof(DisplayChoice.Label),
            ItemsSource = new[] { first, second }, SelectedItem = first };
        Layout(combo);
        var content = Assert.IsType<ContentPresenter>(combo.Template.FindName("content", combo));
        Assert.Contains(Descendants<TextBlock>(content), text => text.Text == first.Label);
        Assert.DoesNotContain(Descendants<TextBlock>(content), text => text.Text.Contains(nameof(DisplayChoice)));
        combo.SelectedItem = second;
        Layout(combo);
        Assert.Contains(Descendants<TextBlock>(content), text => text.Text == second.Label);
    });

    [Fact]
    public Task ObjectSelectionRetainsItsItemStringFormat() => OnSta(() =>
    {
        var combo = new ComboBox { Style = ComboStyle(), Width = 260, DisplayMemberPath = nameof(DisplayChoice.Label),
            ItemStringFormat = "当前：{0}", ItemsSource = new[] { new DisplayChoice("默认布局", 42) }, SelectedIndex = 0 };
        Layout(combo);
        var content = Assert.IsType<ContentPresenter>(combo.Template.FindName("content", combo));
        Assert.Contains(Descendants<TextBlock>(content), text => text.Text == "当前：默认布局");
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task ThemeTextAndPrimaryActionsMeetTheDocumentedContrastTarget(string theme) => OnSta(() =>
    {
        string path = Path.Combine(FindProjectRoot(), "src", "SnapFusion.App", "Themes", theme + ".xaml");
        var dictionary = (ResourceDictionary)XamlReader.Parse(File.ReadAllText(path));
        foreach (string foreground in new[] { "ForegroundBrush", "MutedForegroundBrush", "SubtleForegroundBrush", "DangerBrush" })
        foreach (string background in new[] { "BackgroundBrush", "SurfaceBrush", "SurfaceAltBrush" })
            VerifyContrast(foreground, background);
        foreach (string background in new[] { "PrimaryBrush", "PrimaryHoverBrush", "PrimaryPressedBrush" })
            VerifyContrast("OnPrimaryBrush", background);

        void VerifyContrast(string foreground, string background)
        {
            double first = Luminance(((SolidColorBrush)dictionary[foreground]).Color);
            double second = Luminance(((SolidColorBrush)dictionary[background]).Color);
            double ratio = (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
            Assert.True(ratio >= 4.5, $"{theme} {foreground}/{background}: {ratio:F2}:1 is below 4.5:1.");
        }
    });

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private sealed record DisplayChoice(string Label, int InternalId);

    private static void Layout(FrameworkElement element)
    {
        element.ApplyTemplate(); element.Measure(new Size(300, 80));
        element.Arrange(new Rect(0, 0, 300, 80)); element.UpdateLayout();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed) yield return typed;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static Style ComboStyle()
    {
        string path = Path.Combine(FindProjectRoot(), "src", "SnapFusion.App", "Themes", "Controls.xaml");
        var dictionary = (ResourceDictionary)XamlReader.Parse(File.ReadAllText(path));
        return (Style)dictionary["ComboBoxControlStyle"];
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }

    private static Task OnSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.TrySetResult(); }
            catch (Exception error) { completion.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
