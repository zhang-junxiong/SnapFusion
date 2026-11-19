using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class ReplacementFlowTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionReplacementTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("cancel")]
    [InlineData("invalid")]
    public async Task CancelledOrInvalidFileDoesNotAskToDiscardOrChangeEditor(string outcome) => await Sta(async () =>
    {
        var window = Create();
        try
        {
            await Show(window); Dirty(window); var editor = window.Editor; string? path = null;
            if (outcome == "invalid") { path = Path.Combine(directory, "bad.png"); File.WriteAllBytes(path, [1, 2, 3]); }
            int asks = 0;
            Task Open() => window.OpenImageAsync(false, () => path, () => { asks++; return true; });
            if (outcome == "invalid") Assert.NotNull(await Record.ExceptionAsync(Open)); else await Open();
            Assert.Equal(0, asks); Assert.Same(editor, window.Editor); Assert.Single(window.Editor!.Document.Items);
        }
        finally { await Close(window); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileConfirmationUsesLatestEditorAfterSelection(bool accept) => await Sta(async () =>
    {
        var window = Create();
        try
        {
            await Show(window); string path = Path.Combine(directory, "input.png"); ImageTransfer.Save(Image(16, 12), path);
            EditorView? changed = null; int asks = 0;
            await window.OpenImageAsync(false, () => { window.SetImage(Image()); Dirty(window); changed = window.Editor; return path; }, () => { asks++; Assert.Same(changed, window.Editor); return accept; });
            Assert.Equal(1, asks);
            if (accept) { Assert.NotSame(changed, window.Editor); Assert.Equal(16, window.Editor!.Document.ImageWidth); Assert.Empty(window.Editor.Document.Items); }
            else { Assert.Same(changed, window.Editor); Assert.Single(window.Editor!.Document.Items); }
        }
        finally { await Close(window); }
    });

    [Fact]
    public async Task ImportAsPinDoesNotAskToReplaceTheEditor() => await Sta(async () =>
    {
        var window = Create();
        try
        {
            await Show(window); Dirty(window); var editor = window.Editor;
            string path = Path.Combine(directory, "pin.png"); ImageTransfer.Save(Image(16, 12), path);
            await window.OpenImageAsync(true, () => path, () => throw new InvalidOperationException("Pin import must not ask to replace the editor."));
            Assert.Same(editor, window.Editor); Assert.Equal(16, Assert.Single(window.Pins.Windows).GetImage().PixelWidth);
        }
        finally { await Close(window); }
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("failure")]
    public async Task CaptureCancellationOrFailurePreservesEditorWithoutDiscardPrompt(string outcome) => await Sta(async () =>
    {
        int captures = 0, asks = 0;
        var provider = new Provider(_ => { captures++; return outcome == "cancel" ? Task.FromCanceled<CaptureFrame>(new CancellationToken(true)) : Task.FromException<CaptureFrame>(new IOException("Owned capture failure")); });
        var window = Create(provider);
        try
        {
            await Show(window); Dirty(window); var editor = window.Editor;
            await window.CaptureAsync(false, new(0, 0, 16, 12), confirm: () => { asks++; return false; });
            Assert.Equal(1, captures); Assert.Equal(0, asks); Assert.Same(editor, window.Editor); Assert.Single(window.Editor!.Document.Items);
        }
        finally { await Close(window); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureFreezesFrameBeforeAskingToReplace(bool accept) => await Sta(async () =>
    {
        List<string> order = []; var provider = new Provider(_ => { order.Add("capture"); return Task.FromResult(Frame()); });
        var window = Create(provider);
        try
        {
            await Show(window); Dirty(window); var editor = window.Editor;
            await window.CaptureAsync(false, new(0, 0, 16, 12), confirm: () => { order.Add("confirm"); return accept; });
            Assert.Equal(new[] { "capture", "confirm" }, order);
            if (accept) { Assert.NotSame(editor, window.Editor); Assert.Equal(16, window.Editor!.Document.ImageWidth); }
            else Assert.Same(editor, window.Editor);
        }
        finally { await Close(window); }
    });

    [Fact]
    public async Task CaptureResultCannotSilentlyReplaceAnEditorChangedWhileWaiting() => await Sta(async () =>
    {
        WorkbenchWindow? window = null; EditorView? changed = null; int asks = 0;
        var provider = new Provider(async _ => { await Dispatcher.Yield(); window!.SetImage(Image()); Dirty(window); changed = window.Editor; return Frame(); });
        window = Create(provider);
        try
        {
            await Show(window);
            await window.CaptureAsync(false, new(0, 0, 16, 12), confirm: () => { asks++; return false; });
            Assert.Equal(1, asks); Assert.Same(changed, window.Editor); Assert.Single(window.Editor!.Document.Items);
        }
        finally { await Close(window); }
    });

    [Fact]
    public async Task RealOwnedPixelsAreFrozenBeforeConfirmationCanAlterTheTarget() => await Sta(async () =>
    {
        var window = Create(); var fill = new Border { Background = Brushes.Lime };
        var target = new Window { Content = fill, Width = 160, Height = 140, Left = 100, Top = 100, Topmost = true, ShowActivated = false, WindowStyle = WindowStyle.None };
        Software(target);
        try
        {
            await Show(window); Dirty(window); target.Show(); target.UpdateLayout(); await Task.Delay(100);
            var point = fill.PointToScreen(new Point(30, 30));
            await window.CaptureAsync(false, new((int)point.X, (int)point.Y, 16, 12), confirm: () => { fill.Background = Brushes.Red; target.UpdateLayout(); return true; });
            var pixels = new byte[16 * 12 * 4]; window.Editor!.Export().CopyPixels(pixels, 64, 0);
            Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixels[..4]);
        }
        finally { target.Close(); await Close(window); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ImportConfirmsLatestEditorAfterBackgroundDecode(bool accept) => Sta(async () =>
    {
        var window = Create(); var decoded = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Show(window); Dirty(window); int asks = 0, duplicates = 0;
            window.NavigateTo(WorkbenchPage.Pins);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.NavigateTo(WorkbenchPage.Home);
            window.UpdateLayout();
            var pending = window.OpenImageAsync(false, () => "owned-input", () => { asks++; return accept; }, (_, _) => decoded.Task);
            Assert.True(window.IsImportPending);
            Assert.False(Buttons(window).Single(x => Equals(x.Content, "打开图片…")).IsEnabled);
            Assert.False(Buttons(window).Single(x => Equals(x.Content, "文件贴图…")).IsEnabled);
            Assert.True(Buttons(window).Single(x => Equals(x.Content, "取消导入")).IsEnabled);
            await window.OpenImageAsync(true, () => { duplicates++; return "duplicate"; }); Assert.Equal(0, duplicates);
            bool dispatched = false; await window.Dispatcher.InvokeAsync(() => dispatched = true); Assert.True(dispatched);
            window.SetImage(Image()); Dirty(window); var latest = window.Editor;
            decoded.SetResult(Image(16, 12)); await pending;
            Assert.Equal(1, asks); Assert.False(window.IsImportPending);
            if (accept) { Assert.NotSame(latest, window.Editor); Assert.Equal(16, window.Editor!.Document.ImageWidth); }
            else { Assert.Same(latest, window.Editor); Assert.Single(window.Editor!.Document.Items); }
            Assert.True(Buttons(window).Single(x => Equals(x.Content, "打开图片…")).IsEnabled);
            Assert.False(Buttons(window).Single(x => Equals(x.Content, "取消导入")).IsEnabled);
        }
        finally { decoded.TrySetResult(Image()); await Close(window); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task CancelOrCloseDuringImportRejectsLateDecode(bool asPin, bool close) => Sta(async () =>
    {
        var window = Create(); var decoded = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Show(window); var previous = window.Editor; int asks = 0;
            var pending = window.OpenImageAsync(asPin, () => "owned-input", () => { asks++; return true; }, (_, _) => decoded.Task);
            if (close) await window.CloseSessionAsync();
            else Buttons(window).Single(x => Equals(x.Content, "取消导入")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // An uninterruptible decoder still owns the slot until it returns.
            Assert.True(window.IsImportPending);
            decoded.SetResult(Image(16, 12)); await pending;
            Assert.Same(previous, window.Editor); Assert.Equal(0, asks); Assert.Equal(0, window.Pins.Count); Assert.False(window.IsImportPending);
            if (!close)
            {
                await window.OpenImageAsync(false, () => "owned-retry", load: (_, _) => Task.FromResult(Image(16, 12)));
                Assert.Equal(16, window.Editor!.Document.ImageWidth);
            }
        }
        finally { decoded.TrySetResult(Image()); if (window.IsVisible) await Close(window); }
    });

    [Fact]
    public Task FailedBackgroundImportPreservesLatestEditAndAllowsRetry() => Sta(async () =>
    {
        var window = Create(); var decoded = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Show(window); int asks = 0;
            var pending = window.OpenImageAsync(false, () => "owned-bad", () => { asks++; return true; }, (_, _) => decoded.Task);
            window.SetImage(Image()); Dirty(window); var latest = window.Editor;
            decoded.SetException(new InvalidDataException("Owned decode failure")); await Assert.ThrowsAsync<InvalidDataException>(() => pending);
            Assert.Same(latest, window.Editor); Assert.Single(window.Editor!.Document.Items); Assert.Equal(0, asks); Assert.False(window.IsImportPending);
            await window.OpenImageAsync(true, () => "owned-pin", load: (_, _) => Task.FromResult(Image(16, 12)));
            var pin = Assert.Single(window.Pins.Windows); pin.Topmost = false;
            Assert.Equal(16, pin.GetImage().PixelWidth); Assert.Same(latest, window.Editor);
        }
        finally { decoded.TrySetResult(Image()); await Close(window); }
    });

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("bmp")]
    [InlineData("gif")]
    [InlineData("tiff")]
    public Task AsyncDecoderReturnsFrozenExactPixelsAndReleasesSource(string extension) => Sta(async () =>
    {
        Directory.CreateDirectory(directory); string path = Path.Combine(directory, "owned." + extension);
        var pixels = new byte[32 * 24 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)i; pixels[i + 1] = (byte)(i / 256); pixels[i + 2] = 90; pixels[i + 3] = 255; }
        var source = BitmapSource.Create(32, 24, 96, 96, PixelFormats.Bgra32, null, pixels, 128); source.Freeze();
        BitmapEncoder encoder = extension switch { "jpg" => new JpegBitmapEncoder(), "bmp" => new BmpBitmapEncoder(), "gif" => new GifBitmapEncoder(), "tiff" => new TiffBitmapEncoder(), _ => new PngBitmapEncoder() };
        encoder.Frames.Add(BitmapFrame.Create(source)); using (var output = File.Create(path)) encoder.Save(output);
        var reference = ImageTransfer.LoadFile(path); var actual = await ImageTransfer.LoadFileAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(actual.IsFrozen); Assert.Equal(reference.PixelWidth, actual.PixelWidth); Assert.Equal(reference.PixelHeight, actual.PixelHeight);
        var expected = new byte[pixels.Length]; var result = new byte[pixels.Length]; reference.CopyPixels(expected, 128, 0); actual.CopyPixels(result, 128, 0); Assert.Equal(expected, result);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        await Assert.ThrowsAsync<InvalidDataException>(() => ImageTransfer.LoadFileAsync(path, 1, TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageTransfer.LoadFileAsync(Path.Combine(directory, "does-not-exist.png"), cancellationToken: cancelled.Token));
    });

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is Button button) yield return button; foreach (var next in Buttons(child)) yield return next; }
    }

    private WorkbenchWindow Create(ICaptureProvider? provider = null)
    {
        new AppSettingsStore(Path.Combine(directory, "config.json")).Save(new AppSettings { CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false, StartupEnabled = false });
        var window = provider is null ? new WorkbenchWindow(false, directory) : new WorkbenchWindow(false, directory, provider);
        window.ShowActivated = false; Software(window); return window;
    }
    private static void Software(Window window) => window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
    private static async Task Show(WorkbenchWindow window) { window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PersistenceReady; window.SetImage(Image()); }
    private static async Task Close(WorkbenchWindow window) { window.SetImage(Image()); await window.CloseSessionAsync(); }
    private static void Dirty(WorkbenchWindow window) => window.Editor!.Document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(2, 2, 8, 8) });
    private static BitmapSource Image(int width = 32, int height = 24) { var pixels = new byte[width * height * 4]; Array.Fill(pixels, (byte)255); var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image; }
    private static CaptureFrame Frame() { var pixels = new byte[16 * 12 * 4]; Array.Fill(pixels, (byte)255); return new(new(0, 0), 16, 12, 64, pixels); }
    private sealed class Provider(Func<CancellationToken, Task<CaptureFrame>> run) : ICaptureProvider { public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default) => run(cancellationToken); }
    private static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new(-4)); Exception? failure = null;
            var dispatcher = Dispatcher.CurrentDispatcher; SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () => { try { await action(); } catch (Exception error) { failure = error; } finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous); if (failure is null) done.SetResult(); else done.SetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    public void Dispose() { string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionReplacementTests")) + Path.DirectorySeparatorChar; if (!Path.GetFullPath(directory).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
