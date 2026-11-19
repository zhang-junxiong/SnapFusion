using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData(683, 360)]
    [InlineData(840, 600)]
    [InlineData(1120, 820)]
    public Task TextPropertiesAndEditorCommandsFitWithoutHorizontalClipping(int width, int height) => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360));
        window.MinWidth = 0; window.MinHeight = 0; window.Width = width; window.Height = height;
        var editor = window.Editor!;
        await LayoutIdle();
        Buttons(editor).Single(button => Equals(button.Content, "文字")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await LayoutIdle();
        var properties = PropertyField<Border>(editor, "propertyBorder");
        Assert.True(properties.IsVisible);
        foreach (string field in new[] { "colorBox", "fontFamilyBox", "fontSizeBox" })
        {
            var input = PropertyField<FrameworkElement>(editor, field);
            input.BringIntoView(); await LayoutIdle();
            AssertVisibleWithin(input, properties);
        }
        Assert.False(PropertyField<ComboBox>(editor, "thicknessBox").IsVisible);
        Assert.True(LayoutViewport(window).ActualWidth >= 240, "The image must retain usable width while text properties are open.");
        AssertVisibleWithin(Buttons(editor).Single(button => Equals(button.Content, "取消当前操作  Esc")), (FrameworkElement)window.Content);
        AssertVisibleWithin(PropertyField<ComboBox>(editor, "zoomBox"), (FrameworkElement)window.Content);
    });

    [Fact]
    public Task ClearingObjectSelectionHidesItsPropertyPanel() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360));
        var editor = window.Editor!;
        var item = new AnnotationObject { Kind = AnnotationKind.Text, Bounds = new(20, 20, 160, 60), Text = "对象" };
        editor.Document.Add(item);
        var surface = PropertyField<EditorSurface>(editor, "surface");
        surface.Select(item.Id); await LayoutIdle();
        Assert.True(PropertyField<Border>(editor, "propertyBorder").IsVisible);
        surface.Select(null); await LayoutIdle();
        Assert.False(PropertyField<Border>(editor, "propertyBorder").IsVisible);
        Assert.Single(editor.Document.Items);
    });

    [Fact]
    public Task PropertiesMatchTheActualSmudgeAndMagnifierCapabilities() => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360)); var editor = window.Editor!;
        await LayoutIdle();
        Buttons(editor).Single(button => Equals(button.Content, "涂抹")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await LayoutIdle();
        Assert.True(PropertyField<TextBox>(editor, "colorBox").IsVisible);
        Assert.True(PropertyField<ComboBox>(editor, "thicknessBox").IsVisible);
        Assert.False(PropertyField<ComboBox>(editor, "fontFamilyBox").IsVisible);
        Buttons(editor).Single(button => Equals(button.Content, "局部放大 2×")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await LayoutIdle();
        Assert.False(PropertyField<TextBox>(editor, "colorBox").IsVisible);
        Assert.False(PropertyField<ComboBox>(editor, "thicknessBox").IsVisible);
        Assert.Contains("固定放大 2 倍", PropertyField<TextBlock>(editor, "propertyHint").Text);
    });

    private static T PropertyField<T>(EditorView editor, string name) =>
        (T)typeof(EditorView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
}
