using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData("pin")]
    [InlineData("save")]
    [InlineData("advanced")]
    public Task ExpandedQuickRangeKeepsOutputPixelsEditableHistoryAndAdvancedUndoPaired(string action) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var workbench = new WorkbenchWindow(false, directory) { ShowActivated = false };
        QuickEditWindow? quick = null;
        try
        {
            await ShowReadyAsync(workbench);
            var frozen = InlineOutputSession().Source;
            var initial = new PixelRect(frozen.Origin.X + 10, frozen.Origin.Y + 8, 20, 16);
            var session = new CaptureSession(frozen, initial);
            var document = session.Document;
            document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(4, 3, 8, 8), Color = "#EF4444" });
            string path = Path.Combine(directory, "expanded-inline-save.png");
            quick = new QuickEditWindow(session, workbench.CreateQuickEditServices(session, () => quick,
                confirm: () => true, chooseFile: _ => path)) { Owner = workbench };
            var completed = quick.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await quick.PreviewReady;
            Invoke("调整范围");
            Point Client(PixelPoint point) => new((point.X - quick.WindowBounds.X) / quick.Scale,
                (point.Y - quick.WindowBounds.Y) / quick.Scale);
            PixelPoint target = new(initial.X - 6, initial.Y - 6);
            quick.BeginRangeDrag(Client(initial.Origin));
            quick.ContinueRangeDrag(Client(target));
            quick.EndRangeDrag();
            await quick.PreviewReady;
            var expanded = new PixelRect(target.X, target.Y, initial.Width + 6, initial.Height + 6);
            Assert.Equal(expanded, session.OutputBounds);
            Assert.Same(document, session.Document);
            var original = ImageTransfer.ToBitmap(session.Region);
            var expected = new AnnotationRenderer(original).Render(document);
            Assert.Equal(ImageTransfer.EncodePng(expected), ImageTransfer.EncodePng(quick.Compose()));
            if (action != "advanced")
                Descendants<CheckBox>(workbench).Single(box => box.Content is string text && text.StartsWith("下次输出")).IsChecked = true;
            Invoke(action == "pin" ? "贴图" : action == "save" ? "保存…" : "高级编辑");
            var outcome = await completed.WaitAsync(TimeSpan.FromSeconds(10));
            await quick.CleanupTask;
            if (action == "advanced")
            {
                Assert.Equal(InlineEditOutcomeKind.Advanced, outcome.Kind);
                Assert.Same(document, outcome.Document); Assert.Same(document, workbench.Editor!.Document);
                Assert.Equal(original.PixelWidth, outcome.Original!.PixelWidth);
                Assert.Equal(ImageTransfer.EncodePng(expected), ImageTransfer.EncodePng(workbench.Editor.Export()));
                document.Undo();
                Assert.Equal(initial, session.OutputBounds);
                Assert.Equal(initial.Width, workbench.Editor.Export().PixelWidth);
                document.Undo(); Assert.Empty(document.Items); Assert.False(document.CanUndo);
            }
            else
            {
                Assert.Equal(action == "pin" ? InlineEditOutcomeKind.Pinned : InlineEditOutcomeKind.Saved, outcome.Kind);
                if (action == "pin")
                    Assert.Equal(ImageTransfer.EncodePng(expected), ImageTransfer.EncodePng(Assert.Single(workbench.Pins.Windows).GetImage()));
                else Assert.Equal(ImageTransfer.EncodePng(expected), await File.ReadAllBytesAsync(path));
                await workbench.History.DrainAsync();
                var entry = await workbench.History.ReadAsync(repo => repo.Get(session.Id));
                Assert.True(entry!.HasEditableData);
                var editable = await workbench.History.ReadAsync(repo => repo.ReadEditable(session.Id));
                Assert.NotNull(editable);
                BitmapSource restoredOriginal = ImageTransfer.LoadPng(editable.OriginalPng);
                var restoredDocument = AnnotationDocument.FromJson(editable.AnnotationsJson);
                Assert.Equal(session.Region.Width, restoredOriginal.PixelWidth);
                Assert.Equal(session.Region.Height, restoredOriginal.PixelHeight);
                Assert.Equal(restoredOriginal.PixelWidth, restoredDocument.ImageWidth);
                Assert.Equal(restoredOriginal.PixelHeight, restoredDocument.ImageHeight);
                Assert.Equal(ImageTransfer.EncodePng(original), editable.OriginalPng);
                Assert.Equal(ImageTransfer.EncodePng(expected), ImageTransfer.EncodePng(new AnnotationRenderer(restoredOriginal).Render(restoredDocument)));
            }
            void Invoke(string name) => Descendants<Button>(quick).Single(button => AutomationProperties.GetName(button) == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally
        {
            if (quick is not null) { quick.CancelSession(); await quick.CleanupTask; }
            workbench.SetImage(Fixture()); await workbench.CloseSessionAsync();
        }
    });
}
