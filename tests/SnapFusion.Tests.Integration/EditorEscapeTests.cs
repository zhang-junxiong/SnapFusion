using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData("surface")]
    [InlineData("zoomBox")]
    public Task IdleEditorEscapeCanReachWorkbench(string sourceName) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle();
        var source = EscapeField<UIElement>(window.Editor!, sourceName);
        var key = RaiseEscapePreview(source);
        Assert.False(key.Handled);
    });

    [Theory]
    [InlineData("箭头", AnnotationKind.Arrow)]
    [InlineData("画笔", AnnotationKind.Pen)]
    [InlineData("马赛克", AnnotationKind.Mosaic)]
    public Task EscapeLeavesDrawingToolBeforeAllowingWorkbenchDismissal(string label, AnnotationKind kind) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); var editor = window.Editor!;
        Buttons(editor).Single(b => Equals(b.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(kind, editor.Tool);
        var surface = EscapeField<UIElement>(editor, "surface");
        Assert.True(RaiseEscapePreview(surface).Handled); Assert.Null(editor.Tool);
        Assert.Empty(editor.Document.Items); Assert.False(editor.Document.CanUndo);
        Assert.False(RaiseEscapePreview(surface).Handled);
    });

    [Theory]
    [InlineData("thicknessBox")]
    [InlineData("fontSizeBox")]
    [InlineData("fontFamilyBox")]
    [InlineData("zoomBox")]
    public Task OpenEditorDropdownOwnsEscapeBeforeObjectCancellation(string field) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); var editor = window.Editor!;
        bool textProperty = field is "fontSizeBox" or "fontFamilyBox";
        var item = new AnnotationObject { Kind = textProperty ? AnnotationKind.Text : AnnotationKind.Rectangle,
            Bounds = new(2, 2, 32, 24), Text = textProperty ? "A" : string.Empty };
        editor.Document.Add(item); var surface = EscapeField<EditorSurface>(editor, "surface"); surface.Select(item.Id);
        await LayoutIdle();
        var combo = EscapeField<ComboBox>(editor, field); combo.BringIntoView(); combo.IsDropDownOpen = true; await LayoutIdle();
        try
        {
            string before = editor.Document.ToJson(); var key = RaiseEscapePreview(combo);
            Assert.False(key.Handled); Assert.Equal(item.Id, surface.SelectedId); Assert.Equal(before, editor.Document.ToJson());
            key.RoutedEvent = Keyboard.KeyDownEvent; combo.RaiseEvent(key);
            Assert.True(key.Handled); Assert.False(combo.IsDropDownOpen); Assert.Equal(item.Id, surface.SelectedId);
            Assert.Equal(before, editor.Document.ToJson());
        }
        finally { combo.IsDropDownOpen = false; }
    });

    [Theory]
    [InlineData("colorBox", "#ZZZZZZ")]
    [InlineData("thicknessBox", "NaN")]
    [InlineData("fontSizeBox", "0")]
    [InlineData("fontFamilyBox", "https://invalid/font")]
    public Task EscapeDiscardsInvalidToolDefaultsBeforeHostCommand(string field, string invalid) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); var editor = window.Editor!;
        string tool = field is "fontSizeBox" or "fontFamilyBox" ? "文字" : "矩形";
        Buttons(editor).Single(button => Equals(button.Content, tool)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await LayoutIdle();
        var source = EscapeField<Control>(editor, field);
        source.BringIntoView(); source.Focus();
        if (source is TextBox text) text.Text = invalid; else ((ComboBox)source).Text = invalid;
        Assert.Throws<InvalidOperationException>(() => editor.Export());
        Assert.True(RaiseEscapePreview(source).Handled);
        Assert.Equal(Pixels(Fixture()), Pixels(editor.Export()));
        Assert.False(editor.Document.CanUndo); Assert.Null(editor.Tool);
        Assert.False(RaiseEscapePreview(EscapeField<UIElement>(editor, "surface")).Handled);
    });

    [Fact]
    public Task SelectionEscapeThenIdleEscapeRoutesToExistingHostCommandWithoutDiscardingEdits() => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); var editor = window.Editor!;
        var item = new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(2, 2, 32, 24) };
        editor.Document.Add(item); var surface = EscapeField<EditorSurface>(editor, "surface"); surface.Select(item.Id);
        string before = editor.Document.ToJson(); int commands = 0;
        var escape = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Escape).Command;
        ExecutedRoutedEventHandler observer = (_, e) => { if (e.Command == escape) { commands++; e.Handled = true; } };
        window.AddHandler(CommandManager.PreviewExecutedEvent, observer);
        try
        {
            var first = RaiseEscapePreview(surface); first.RoutedEvent = Keyboard.KeyDownEvent; surface.RaiseEvent(first);
            Assert.Equal(0, commands); Assert.Null(surface.SelectedId);
            var second = RaiseEscapePreview(surface); second.RoutedEvent = Keyboard.KeyDownEvent; surface.RaiseEvent(second);
            Assert.Equal(1, commands); Assert.Equal(before, editor.Document.ToJson());
            Assert.False(window.ConfirmReplace(() => false));
            editor.Document.Undo(); Assert.Empty(editor.Document.Items);
        }
        finally { window.RemoveHandler(CommandManager.PreviewExecutedEvent, observer); }
    });

    private static T EscapeField<T>(EditorView editor, string name) =>
        (T)typeof(EditorView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
    private static KeyEventArgs RaiseEscapePreview(UIElement source)
    {
        Assert.True(source.IsVisible, "Keyboard input must originate from a visible, reachable editor control.");
        var presentation = PresentationSource.FromVisual(source); Assert.NotNull(presentation);
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, Key.Escape)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(key); return key;
    }
}
