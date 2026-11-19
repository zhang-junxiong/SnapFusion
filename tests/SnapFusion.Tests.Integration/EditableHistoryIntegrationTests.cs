using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.History;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    private static CheckBox EditableChoice(WorkbenchWindow window) => LayoutChildren<CheckBox>(window)
        .Single(check => check.Content is string text && text.StartsWith("下次输出保留可编辑原图"));

    [Fact]
    public Task ExplicitEditableOutputRestoresObjectsPresentationAndExactPixelsThenDefaultsToCompositionOnly() => WithWindow(async (window, _) =>
    {
        var original = Fixture(); window.SetImage(original); var choice = EditableChoice(window);
        Assert.NotEqual(true, choice.IsChecked); Assert.True(choice.IsEnabled);
        var document = window.Editor!.Document;
        document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(4, 4, 36, 24), StrokeWidth = 12 });
        document.Add(new() { Kind = AnnotationKind.Arrow, Bounds = new(2, 2, 30, 20) });
        document.RotateClockwise(); string json = document.ToJson(); BitmapSource? composed = null;
        choice.IsChecked = true;
        await window.CopyCurrentAsync(bitmap => { composed = bitmap; return Task.CompletedTask; });
        Assert.False(choice.IsChecked); await window.History.DrainAsync();
        var entry = await window.History.ReadAsync(repository => Assert.Single(repository.List()));
        Assert.True(entry.HasEditableData);
        var saved = await window.History.ReadAsync(repository => repository.ReadEditable(entry.Id, TestContext.Current.CancellationToken));
        Assert.NotNull(saved); Assert.Equal(json, saved.AnnotationsJson);
        Assert.Equal(Pixels(original), Pixels(ImageTransfer.LoadPng(saved.OriginalPng)));
        var restored = new EditorView(ImageTransfer.LoadPng(saved.OriginalPng), AnnotationDocument.FromJson(saved.AnnotationsJson));
        Assert.Equal(Pixels(composed!), Pixels(await restored.ExportAsync(TestContext.Current.CancellationToken)));
        var first = restored.Document.Items[0]; restored.Document.Delete(first.Id);
        Assert.Single(restored.Document.Items); restored.Document.Undo(); Assert.Equal(2, restored.Document.Items.Count);
        await window.CopyCurrentAsync(_ => Task.CompletedTask); await window.History.DrainAsync();
        Assert.False((await window.History.ReadAsync(repository => repository.Get(entry.Id)))!.HasEditableData);
        Assert.Null(await window.History.ReadAsync(repository => repository.ReadEditable(entry.Id, TestContext.Current.CancellationToken)));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EditableConsentCannotSurviveRestrictedPolicyDuringOutput(bool reenable) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); EditableChoice(window).IsChecked = true;
        var entered = new TaskCompletionSource(); var release = new TaskCompletionSource();
        Task output = window.CopyCurrentAsync(async _ => { entered.SetResult(); await release.Task; });
        try
        {
            await entered.Task;
            Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = true }));
            Assert.False(EditableChoice(window).IsChecked); Assert.False(EditableChoice(window).IsEnabled);
            Assert.True(window.CurrentSettings.SensitiveMode);
            if (reenable) Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = false }));
        }
        finally { release.TrySetResult(); await output; }
        await window.History.DrainAsync(); var rows = await window.History.ReadAsync(repository => repository.List());
        if (reenable) Assert.False(Assert.Single(rows).HasEditableData); else Assert.Empty(rows);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EditableOutputDoesNotRecordStaleEditsOrCanceledSave(bool editWhilePending) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); EditableChoice(window).IsChecked = true;
        if (editWhilePending)
            await window.CopyCurrentAsync(_ =>
            {
                window.Editor!.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(1, 1, 20, 20) });
                return Task.CompletedTask;
            });
        else await window.SaveCurrentAsync(_ => false);
        await window.History.DrainAsync(); Assert.Empty(await window.History.ReadAsync(repository => repository.List()));
        Assert.False(EditableChoice(window).IsChecked);
        EditableChoice(window).IsChecked = true; window.SetImage(Fixture()); Assert.False(EditableChoice(window).IsChecked);
    });

    [Fact]
    public Task RestoredDocumentMustMatchOriginalDimensions() => Sta(() =>
    {
        Assert.Throws<ArgumentException>(() => new EditorView(Fixture(), new AnnotationDocument(1, 1)));
        return Task.CompletedTask;
    });
}

public sealed partial class HistoryWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HistoryRestoreCommandLoadsValidatedObjectsAndRejectsMalformedAnnotations(bool invalid) => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        var original = Fixture(64, 48); var document = new AnnotationDocument(64, 48);
        document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(2, 2, 32, 24) }); document.RotateClockwise();
        var rendered = new AnnotationRenderer(original).Render(document); bool restored = false;
        var entry = await service.ReadAsync(repository => repository.Save(ImageTransfer.EncodePng(rendered),
            cancellationToken: TestContext.Current.CancellationToken,
            editableData: new(ImageTransfer.EncodePng(original), invalid ? "{}" : document.ToJson())));
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log, (selected, source, annotations) =>
        {
            Assert.Equal(entry.Id, selected.Id); Assert.Equal(64, source.PixelWidth); Assert.Equal(document.ToJson(), annotations.ToJson());
            Assert.Single(annotations.Items); restored = true;
        }) { ShowActivated = false };
        try
        {
            window.Show(); await Until(() => Descendants<ListBox>(window).SingleOrDefault()?.Items.Count == 1);
            var list = Descendants<ListBox>(window).Single(); list.SelectedIndex = 0;
            await Until(() => Descendants<Button>(window).Single(b => Equals(b.Content, "恢复原图和标注")).IsEnabled);
            Assert.Contains(Descendants<TextBlock>(window), t => t.Text.Contains("遮挡前内容仍可恢复"));
            Descendants<Button>(window).Single(b => Equals(b.Content, "恢复原图和标注")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => restored || Descendants<TextBlock>(window).Any(t => t.Text.StartsWith("历史操作未完成")));
            Assert.Equal(!invalid, restored);
            Assert.True(Descendants<Button>(window).Single(b => Equals(b.Content, "导出…")).IsEnabled);
        }
        finally { window.Close(); }
    });
}
