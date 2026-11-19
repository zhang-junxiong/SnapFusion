using System.IO;
using System.Windows;
using System.Windows.Controls;
using SnapFusion.App;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData(683, 360)]
    [InlineData(420, 360)]
    public Task PopulatedExtensionCatalogKeepsListDetailsAndActionsInsideCompactWindow(int width, int height) => WithWindow(async (window, directory) =>
    {
        string catalog = Path.Combine(directory, "compact-extensions.json");
        var manifest = LocalDataExtensionStore.ParseManifest(System.Text.Encoding.UTF8.GetBytes(ExtensionJson)) with
        { Source = new string('源', 300), Description = new string('详', 500), License = new string('许', 120) };
        new LocalDataExtensionStore(catalog).Import(manifest);
        var dialog = new DataExtensionsWindow(catalog, _ => true, () => true) { Owner = window, ShowActivated = false };
        try
        {
            dialog.Show(); await dialog.PendingOperation;
            dialog.WorkAreaSizing.Apply(new(0, 0, width, height), 1); await LayoutIdle();
            var list = LayoutChildren<ListBox>(dialog).Single(); Assert.Single(list.Items);
            Assert.InRange(list.ActualHeight, 80, height);
            var text = LayoutChildren<TextBlock>(dialog).Single(t => t.Text.Contains(manifest.Source, StringComparison.Ordinal));
            var detailScroll = LayoutChildren<ScrollViewer>(dialog).Single(s => ReferenceEquals(s.Content, text));
            Assert.True(detailScroll.ScrollableHeight > 0); Assert.InRange(detailScroll.ViewportHeight, 40, height);
            var root = (FrameworkElement)dialog.Content;
            void Within(FrameworkElement element)
            {
                var bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
                Assert.True(bounds.Left >= -.5 && bounds.Top >= -.5 && bounds.Right <= root.ActualWidth + .5 && bounds.Bottom <= root.ActualHeight + .5, $"{element.GetType().Name} {bounds} outside {root.RenderSize}");
            }
            Within(list); Within(detailScroll);
            foreach (var button in Buttons(dialog).Where(b => b.Content is string)) Within(button);
            detailScroll.ScrollToBottom(); await LayoutIdle();
            Assert.Equal(detailScroll.ScrollableHeight, detailScroll.VerticalOffset, 1);
        }
        finally { dialog.Close(); await dialog.CleanupTask; }
    });

    private const string ExtensionJson = """
        {"schemaVersion":1,"id":"test.frame","name":"清爽边框","license":"CC0-1.0","source":"owned test data",
         "outputStyle":{"padding":24,"backgroundColor":"#FFFFFF","borderWidth":1,"borderColor":"#D8DEE4"}}
        """;

    [Fact]
    public Task ImportedPresetRequiresEnablementAndAppliesAsOneReversibleImageEdit() => WithWindow(async (window, directory) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); var editor = window.Editor!;
        editor.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(4, 4, 16, 16), StrokeWidth = 8 });
        Assert.True(editor.CropImage(new ImageCrop(0, 0, 40, 32)));
        var presentation = editor.Document.Presentation;
        byte[] before = Pixels(editor.Export());
        string source = Path.Combine(directory, "preset.json"), catalog = Path.Combine(directory, "extensions", "catalog.json");
        File.WriteAllText(source, ExtensionJson);
        int applied = 0;
        var dialog = new DataExtensionsWindow(catalog, preset =>
        {
            applied++;
            return editor.SetBackground(preset.Padding, preset.BackgroundColor, preset.BorderWidth, preset.BorderColor);
        }, () => true) { Owner = window, ShowActivated = false };
        try
        {
            dialog.Show(); await dialog.PendingOperation;
            await dialog.ImportFromAsync(() => source); await LayoutIdle();
            Assert.False(dialog.ApplySelected()); Assert.Equal(0, applied);
            LayoutChildren<CheckBox>(dialog).Single().IsChecked = true; await dialog.PendingOperation;
            Assert.True(dialog.ApplySelected()); Assert.Equal(1, applied);
            Assert.Equal(24, editor.Document.Presentation.Padding);
            Assert.Equal(1, editor.Document.Presentation.BorderWidth);
            Assert.Equal(presentation.Crop, editor.Document.Presentation.Crop);
            Assert.Single(editor.Document.Items); Assert.True(editor.Document.ContainsPrivacyMask);
            var exported = editor.Export(); Assert.True(exported.PixelWidth > 40); Assert.True(exported.PixelHeight > 32);
            editor.Document.Undo(); Assert.Equal(presentation, editor.Document.Presentation);
            Assert.Equal(before, Pixels(editor.Export())); Assert.Single(editor.Document.Items);
            Assert.Equal(ExtensionJson, File.ReadAllText(source));
        }
        finally { dialog.Close(); await dialog.CleanupTask; }
    });

    [Fact]
    public Task PresetReplacementRemovalAndFailedEnablementKeepTheVisibleStateHonest() => WithWindow(async (window, directory) =>
    {
        string source = Path.Combine(directory, "preset.json"), catalog = Path.Combine(directory, "extensions", "catalog.json");
        File.WriteAllText(source, ExtensionJson); var store = new LocalDataExtensionStore(catalog);
        var dialog = new DataExtensionsWindow(catalog, _ => true, () => true) { Owner = window, ShowActivated = false };
        try
        {
            dialog.Show(); await dialog.PendingOperation; await dialog.ImportFromAsync(() => source); await LayoutIdle();
            var enabled = LayoutChildren<CheckBox>(dialog).Single();
            using (var locked = new FileStream(catalog, FileMode.Open, FileAccess.Read, FileShare.Read))
            { enabled.IsChecked = true; await dialog.PendingOperation; }
            Assert.False(enabled.IsChecked); Assert.False(Assert.Single(store.Load()).Enabled);
            enabled.IsChecked = true; await dialog.PendingOperation; Assert.True(Assert.Single(store.Load()).Enabled);
            File.WriteAllText(source, ExtensionJson.Replace("清爽边框", "新版边框", StringComparison.Ordinal));
            await dialog.ImportFromAsync(() => source, _ => false);
            Assert.Equal("清爽边框", Assert.Single(store.Load()).Manifest.Name); Assert.True(enabled.IsChecked);
            await dialog.ImportFromAsync(() => source, _ => true);
            Assert.Equal("新版边框", Assert.Single(store.Load()).Manifest.Name); Assert.False(enabled.IsChecked);
            await dialog.RemoveSelectedAsync(() => false); Assert.Single(store.Load());
            await dialog.RemoveSelectedAsync(() => true); Assert.Empty(store.Load());
            Assert.True(File.Exists(source)); Assert.False(dialog.ApplySelected());
        }
        finally { dialog.Close(); await dialog.CleanupTask; }
    });

    [Fact]
    public Task CorruptPresetCatalogIsVisibleAndCannotBeOverwrittenByImport() => WithWindow(async (window, directory) =>
    {
        string catalog = Path.Combine(directory, "broken-presets.json"); File.WriteAllText(catalog, "{broken");
        var dialog = new DataExtensionsWindow(catalog, _ => true, () => true) { Owner = window, ShowActivated = false };
        try
        {
            dialog.Show(); await dialog.PendingOperation; await LayoutIdle();
            Assert.False(Buttons(dialog).Single(button => Equals(button.Content, "导入 JSON…")).IsEnabled);
            Assert.Contains(LayoutChildren<TextBlock>(dialog), text => text.Text.Contains("原有内容未被清空", StringComparison.Ordinal));
            Assert.Equal("{broken", File.ReadAllText(catalog)); Assert.False(dialog.ApplySelected());
        }
        finally { dialog.Close(); await dialog.CleanupTask; }
    });
}
