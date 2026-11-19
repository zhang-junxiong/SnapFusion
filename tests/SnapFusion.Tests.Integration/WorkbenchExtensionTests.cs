using System.IO;
using System.Windows;
using SnapFusion.App;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Fact]
    public Task LocalExtensionEntryAppliesAnEnabledPresetAndPreservesAnnotationUndo() => WithWindow(async (window, directory) =>
    {
        window.SetImage(Fixture());
        var document = window.Editor!.Document;
        document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(2, 3, 20, 15), Color = "#FF0000" });
        string before = document.ToJson();
        var manifest = new DataExtensionManifest
        {
            SchemaVersion = 1, Id = "fixture.card", Name = "测试卡片", License = "CC0-1.0", Source = "本地测试",
            OutputStyle = new() { Padding = 12, BackgroundColor = "#FFFFFF", BorderWidth = 2, BorderColor = "#123456" }
        };
        var store = new LocalDataExtensionStore(Path.Combine(directory, "extensions", "catalog.json"));
        store.Import(manifest); store.SetEnabled(manifest.Id, true);
        window.OpenDataExtensions();
        var extensions = Assert.Single(window.OwnedWindows.OfType<DataExtensionsWindow>());
        await extensions.PendingOperation;
        Assert.True(extensions.ApplySelected());
        Assert.Same(document, window.Editor.Document); Assert.Single(document.Items);
        Assert.Equal(12, document.Presentation.Padding); Assert.Equal(2, document.Presentation.BorderWidth);
        document.Undo(); Assert.Equal(before, document.ToJson());
        extensions.Close(); await extensions.CleanupTask;
        Assert.False(extensions.IsVisible);
    });

    [Fact]
    public Task OutputInProgressPreventsADataPresetFromChangingTheReviewedImage() => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string before = window.Editor!.Document.ToJson();
        Task output = window.CopyCurrentAsync(async _ => { entered.TrySetResult(); await release.Task; });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(window.ApplyOutputStylePreset(new() { Padding = 20, BackgroundColor = null, BorderWidth = 0, BorderColor = "#000000" }));
            Assert.Equal(before, window.Editor.Document.ToJson());
        }
        finally { release.TrySetResult(); await output; }
    });
}
