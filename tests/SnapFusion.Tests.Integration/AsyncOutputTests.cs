using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Fact]
    public Task OrdinaryPreferencesDoNotCancelPendingHistory() => WithWindow(async (window, directory) =>
    {
        var token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = window.History.ReadAsync(_ => { entered.SetResult(); release.Wait(token); return true; }, token);
        var id = Guid.NewGuid();
        try
        {
            await entered.Task.WaitAsync(token);
            window.SetImage(Fixture(), sessionId: id);
            await window.SaveCurrentAsync(bitmap => { ImageTransfer.Save(bitmap, Path.Combine(directory, "output.png")); return true; });
            Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { MagnifierScale = 4 }).WaitAsync(TimeSpan.FromSeconds(5), token));
        }
        finally { release.Set(); await blocker; }
        await window.History.DrainAsync();
        Assert.NotNull(await window.History.ReadAsync(r => r.Get(id), token));
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    [InlineData(AnnotationKind.Magnify)]
    public Task AsyncExportRetainsOriginalSnapshotAndFrozenPixels(AnnotationKind kind) => Sta(async () =>
    {
        var view = new EditorView(Fixture());
        view.Document.Add(new() { Kind = kind, Bounds = new(4, 4, 48, 32) });
        view.Document.RotateClockwise(); byte[] expected = Pixels(view.Export());
        await AnnotationRenderThread.RasterSlot.WaitAsync(TestContext.Current.CancellationToken);
        Task<BitmapSource> pending;
        try
        {
            pending = view.ExportAsync(TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
            view.Document.Undo(); view.Document.Delete(view.Document.Items[0].Id);
        }
        finally { AnnotationRenderThread.RasterSlot.Release(); }
        var result = await pending; Assert.True(result.IsFrozen); Assert.Equal(expected, Pixels(result));
    });

    [Theory]
    [InlineData("copy", false)]
    [InlineData("save", false)]
    [InlineData("pin", false)]
    [InlineData("copy", true)]
    [InlineData("save", true)]
    [InlineData("pin", true)]
    public Task EditingDuringQueuedOutputDoesNotAcknowledgeOrRecordNewVersion(string operation, bool replaceSession) => WithWindow(async (window, directory) =>
    {
        Guid id = Guid.NewGuid(); window.SetImage(Fixture(), new(120, 140), sessionId: id);
        var view = window.Editor!; view.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(4, 4, 32, 24) });
        byte[] expected = Pixels(view.Export()); BitmapSource? actual = null; int duplicates = 0;
        await AnnotationRenderThread.RasterSlot.WaitAsync(TestContext.Current.CancellationToken);
        Task pending;
        try
        {
            pending = operation switch
            {
                "save" => window.SaveCurrentAsync(bitmap => { actual = bitmap; ImageTransfer.Save(bitmap, Path.Combine(directory, "saved.png")); return true; }),
                "pin" => window.PinCurrentAsync(),
                _ => window.CopyCurrentAsync(bitmap => { actual = bitmap; return Task.CompletedTask; })
            };
            Assert.True(window.IsOutputPending);
            Assert.False(Buttons(window).Single(x => Equals(x.Content, "贴出当前图")).IsEnabled);
            bool dispatched = false; await window.Dispatcher.InvokeAsync(() => dispatched = true); Assert.True(dispatched);
            await window.CopyCurrentAsync(_ => { duplicates++; return Task.CompletedTask; }); Assert.Equal(0, duplicates);
            if (replaceSession) window.SetImage(Fixture(), new(300, 340));
            window.Editor!.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(4, 4, 32, 24) });
        }
        finally { AnnotationRenderThread.RasterSlot.Release(); }
        await pending;
        if (operation == "pin") { var pin = Assert.Single(window.Pins.Windows); pin.Topmost = false; actual = pin.GetImage(); }
        Assert.NotNull(actual); Assert.Equal(expected, Pixels(actual)); Assert.False(window.IsOutputPending);
        Assert.False(window.ConfirmReplace(() => false));
        await window.History.DrainAsync(); Assert.Null(await window.History.ReadAsync(repository => repository.Get(id)));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancelOrCloseBeforeRenderCannotWriteOutput(bool close) => WithWindow(async (window, _) =>
    {
        int writes = 0;
        window.SetImage(Fixture());
        await AnnotationRenderThread.RasterSlot.WaitAsync(TestContext.Current.CancellationToken);
        Task pending;
        try
        {
            pending = window.CopyCurrentAsync(_ => { writes++; return Task.CompletedTask; });
            Assert.True(window.IsOutputPending);
            if (close) await window.CloseSessionAsync();
            else Buttons(window).Single(x => Equals(x.Content, "取消输出")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pending; Assert.Equal(0, writes); Assert.False(window.IsOutputPending);
        }
        finally { AnnotationRenderThread.RasterSlot.Release(); }
        if (!close)
        {
            await window.CopyCurrentAsync(_ => { writes++; return Task.CompletedTask; });
            Assert.Equal(1, writes);
        }
    });

    [Fact]
    public Task LateCancelCannotUndoSuccessfulOutputAcknowledgement() => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); window.Editor!.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(4, 4, 32, 24) });
        await window.CopyCurrentAsync(_ => { window.CancelCurrentOutput(); return Task.CompletedTask; });
        Assert.True(window.ConfirmReplace(() => false));
    });

    [Fact]
    public Task AsyncFileSavePreservesPixelsAndCancelledSavePreservesExistingFile() => Sta(async () =>
    {
        string directory = NewDirectory(); string path = Path.Combine(directory, "saved.png");
        try
        {
            var image = Fixture();
            await ImageTransfer.SaveAsync(image, path, TestContext.Current.CancellationToken);
            Assert.Equal(Pixels(image), Pixels(ImageTransfer.LoadFile(path)));
            byte[] before = File.ReadAllBytes(path); using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageTransfer.SaveAsync(image, path, cancel.Token));
            Assert.Equal(before, File.ReadAllBytes(path)); Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }
        finally { DeleteDirectory(directory); }
    });

    private static Task WithWindow(Func<WorkbenchWindow, string, Task> action) => Sta(async () =>
    {
        string directory = NewDirectory();
        new AppSettingsStore(Path.Combine(directory, "config.json")).Save(new()
        { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, StartupEnabled = false, RestorePins = false, HistoryEnabled = true });
        var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady;
            await action(window, directory);
        }
        finally
        {
            if (window.IsVisible) { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
            DeleteDirectory(directory);
        }
    });
    private static string NewDirectory()
    { string path = Path.Combine(Path.GetTempPath(), "SnapFusion-async-output", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
    private static void DeleteDirectory(string directory)
    {
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusion-async-output")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe cleanup path");
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is Button button) yield return button; foreach (var next in Buttons(child)) yield return next; }
    }
    private static BitmapSource Fixture()
    {
        var pixels = new byte[64 * 48 * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)i; pixels[i + 1] = (byte)(i / 256); pixels[i + 2] = 50; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4); image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource image)
    { var bytes = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(bytes, image.PixelWidth * 4, 0); return bytes; }
    private static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher; SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher)); Exception? failure = null;
            dispatcher.BeginInvoke(new Action(async () => { try { await action(); } catch (Exception error) { failure = error; } finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } }));
            Dispatcher.Run(); if (failure is null) done.TrySetResult(); else done.TrySetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); await done.Task.WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
    }
}
