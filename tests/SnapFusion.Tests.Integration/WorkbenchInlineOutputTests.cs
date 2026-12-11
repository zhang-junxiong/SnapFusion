using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests
{
    [Fact]
    public Task QuickAnnotationStyleSurvivesNewCapturesAndNormalExit() => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var workbench = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(workbench);
            await EditAsync(editor =>
            {
                Descendants<Button>(editor).Single(button => AutomationProperties.GetName(button) == "矩形")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Descendants<Button>(editor).Single(button => AutomationProperties.GetName(button).Contains("#2563EB"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var width = Descendants<ComboBox>(editor).Single(box => AutomationProperties.GetName(box) == "线宽");
                width.SelectedItem = "12";
                Assert.Equal("#2563EB", editor.CurrentColor);
                Assert.Equal(12d, editor.CurrentThickness);
            });
            await EditAsync(editor =>
            {
                Assert.Equal("#2563EB", editor.CurrentColor);
                Assert.Equal(12d, editor.CurrentThickness);
            });
        }
        finally { await workbench.CloseSessionAsync(); }

        var saved = new AppSettingsStore(Path.Combine(directory, "config.json")).Load().Settings;
        Assert.Equal("#2563EB", saved.QuickAnnotationColor);
        Assert.Equal(12d, saved.QuickAnnotationWidth);

        async Task EditAsync(Action<QuickEditWindow> edit)
        {
            var session = InlineOutputSession();
            var editor = new QuickEditWindow(session, workbench.CreateQuickEditServices(session, () => workbench));
            var completion = editor.RunAsync();
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                edit(editor);
            }
            finally
            {
                editor.CancelSession();
                await completion;
                await editor.CleanupTask;
            }
        }
    });

    [Theory]
    [InlineData("copy")]
    [InlineData("pin")]
    [InlineData("save")]
    public Task InlineOutputsWriteCaptureHistoryAndKeepTheWorkbenchDocument(string action) => OnSta(async () =>
    {
        WriteIsolatedSettings();
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window);
            await window.ApplySettingsAsync(window.CurrentSettings with { SourceAppEnabled = true });
            window.SetImage(Fixture());
            var previous = window.Editor;
            var session = InlineOutputSession();
            var bitmap = ImageTransfer.ToBitmap(session.Region);
            BitmapSource? copied = null;
            string path = Path.Combine(directory, "inline-save.png");
            var services = window.CreateQuickEditServices(session, () => window, "owned-fixture.exe",
                copy: (image, _) => { copied = image; return Task.CompletedTask; }, chooseFile: _ => path);
            if (action == "copy") await services.CopyAsync(bitmap, CancellationToken.None);
            else if (action == "pin") await services.PinAsync(bitmap, session.OutputOrigin, CancellationToken.None);
            else Assert.Null(await services.SaveAsync(bitmap, CancellationToken.None));
            await window.History.DrainAsync();
            var entry = await window.History.ReadAsync(repo => repo.Get(session.Id));
            Assert.NotNull(entry);
            Assert.Equal("capture", entry.SourceKind);
            Assert.Equal("owned-fixture.exe", entry.SourceApp);
            Assert.False(entry.HasEditableData);
            Assert.Same(previous, window.Editor);
            if (action == "copy") Assert.Same(bitmap, copied);
            if (action == "pin") Assert.Single(window.Pins.Windows);
            if (action == "save") Assert.Equal(ImageTransfer.EncodePng(bitmap), await File.ReadAllBytesAsync(path));
        }
        finally { await window.CloseSessionAsync(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task InlineHistoryRetainsEditablePixelsOnlyWithOneShotConsent(bool consent) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window);
            var session = InlineOutputSession();
            session.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(2, 2, 10, 10), StrokeWidth = 8 });
            var checkbox = Descendants<CheckBox>(window).Single(box => box.Content is string text && text.StartsWith("下次输出"));
            checkbox.IsChecked = consent;
            var services = window.CreateQuickEditServices(session, () => window, copy: (_, _) => Task.CompletedTask);
            var original = ImageTransfer.ToBitmap(session.Region);
            var bitmap = new AnnotationRenderer(original).Render(session.Document);
            await services.CopyAsync(bitmap, CancellationToken.None);
            await window.History.DrainAsync();
            var entry = await window.History.ReadAsync(repo => repo.Get(session.Id));
            Assert.Equal(consent, entry!.HasEditableData);
            Assert.False(checkbox.IsChecked);
            var editable = await window.History.ReadAsync(repo => repo.ReadEditable(session.Id));
            if (consent) Assert.NotNull(editable); else Assert.Null(editable);
            Assert.Equal(ImageTransfer.EncodePng(bitmap), await window.History.ReadAsync(repo => repo.ReadPng(session.Id)));
        }
        finally { await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task InlineSavePickerCancellationDoesNotPublishHistoryOrReplaceTheEditor() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            var previous = window.Editor; var session = InlineOutputSession(); bool saved = false;
            var services = window.CreateQuickEditServices(session, () => window, chooseFile: _ => null,
                save: (_, _, _) => { saved = true; return Task.CompletedTask; });
            Assert.NotNull(await services.SaveAsync(ImageTransfer.ToBitmap(session.Region), CancellationToken.None));
            await window.History.DrainAsync();
            Assert.False(saved); Assert.Same(previous, window.Editor);
            Assert.Null(await window.History.ReadAsync(repo => repo.Get(session.Id)));
        }
        finally { await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task ApplicationExitWaitsForInlineOutputCleanup() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? output = null, exit = null;
        try
        {
            await ShowReadyAsync(window); var session = InlineOutputSession();
            var services = window.CreateQuickEditServices(session, () => window, copy: async (_, token) =>
            {
                using var registration = token.Register(() => cancelled.TrySetResult());
                entered.TrySetResult(); await release.Task; token.ThrowIfCancellationRequested();
            });
            output = services.CopyAsync(ImageTransfer.ToBitmap(session.Region), CancellationToken.None);
            await entered.Task;
            exit = window.CloseSessionAsync(); await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(exit.IsCompleted);
            release.TrySetResult(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => output);
            await exit;
            Assert.False(window.IsVisible);
        }
        finally
        {
            release.TrySetResult();
            if (output is not null) { try { await output; } catch (OperationCanceledException) { } }
            if (exit is not null) await exit; else await window.CloseSessionAsync();
        }
    });

    [Fact]
    public Task AdvancedAcceptanceTransfersTheSameEditableDocumentAndRejectedReplacementKeepsBothSessions() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            window.Editor!.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(1, 1, 10, 10) });
            var previous = window.Editor; var session = InlineOutputSession();
            session.Document.Add(new() { Kind = AnnotationKind.Text, Bounds = new(1, 1, 40, 24), Text = "test" });
            var rejected = window.CreateQuickEditServices(session, () => window, confirm: () => false);
            Assert.False(await rejected.ConfirmAdvancedAsync!(CancellationToken.None));
            Assert.Same(previous, window.Editor); Assert.Single(session.Document.Items);
            var accepted = window.CreateQuickEditServices(session, () => window, confirm: () => true);
            Assert.True(await accepted.ConfirmAdvancedAsync!(CancellationToken.None));
            Assert.Same(session.Document, window.Editor!.Document);
            Assert.True(window.Editor.Document.CanUndo);
            Assert.False(window.ConfirmReplace(() => false));
            window.Editor.Document.Undo(); Assert.Empty(window.Editor.Document.Items);
        }
        finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task AdvancedHandoffDoesNotOverwriteAnEditorThatChangedDuringConfirmation() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); window.SetImage(Fixture());
            window.Editor!.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(1, 1, 10, 10) });
            var previous = window.Editor; var session = InlineOutputSession();
            var services = window.CreateQuickEditServices(session, () => window, confirm: () =>
            {
                previous.Document.Add(new() { Kind = AnnotationKind.Ellipse, Bounds = new(12, 12, 8, 8) });
                return true;
            });
            Assert.False(await services.ConfirmAdvancedAsync!(CancellationToken.None));
            Assert.Same(previous, window.Editor); Assert.Equal(2, previous.Document.Items.Count);
        }
        finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
    });

    [Fact]
    public Task AdvancedExportOriginTracksCropUndoAndDecorativeInsets() => OnSta(async () =>
    {
        var session = InlineOutputSession();
        session.Document.Crop(new ImageCrop(8, 5, 20, 20));
        Assert.Equal(session.OutputOrigin, WorkbenchWindow.ExportOrigin(session.Selection.Origin, session.Document));
        session.Document.Undo();
        Assert.Equal(session.Selection.Origin, WorkbenchWindow.ExportOrigin(session.Selection.Origin, session.Document));
        session.Document.SetPresentation(new() { Crop = new(8, 5, 20, 20), Padding = 4, BorderWidth = 2, QuarterTurns = 1 });
        Assert.Equal(new PixelPoint(22, 29), WorkbenchWindow.ExportOrigin(session.Selection.Origin, session.Document));
        await Task.CompletedTask;
    });

    [Fact]
    public Task InlineOutputDoesNotQueueAnOlderDocumentRevision() => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        try
        {
            await ShowReadyAsync(window); var session = InlineOutputSession();
            var services = window.CreateQuickEditServices(session, () => window, copy: async (_, _) =>
            {
                await Dispatcher.Yield();
                session.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(1, 1, 10, 10) });
            });
            await services.CopyAsync(ImageTransfer.ToBitmap(session.Region), CancellationToken.None);
            await window.History.DrainAsync();
            Assert.Null(await window.History.ReadAsync(repo => repo.Get(session.Id)));
        }
        finally { await window.CloseSessionAsync(); }
    });

    private static CaptureSession InlineOutputSession()
    {
        var image = Fixture(); byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return new CaptureSession(new CaptureFrame(new PixelPoint(20, 30), image.PixelWidth, image.PixelHeight,
            image.PixelWidth * 4, pixels, []), new PixelRect(20, 30, image.PixelWidth, image.PixelHeight));
    }
}
