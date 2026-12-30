using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed class AsyncPreviewTests
{
    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    [InlineData(AnnotationKind.Magnify)]
    public Task BackgroundDrawingMatchesSynchronousPixelsIncludingTransforms(AnnotationKind kind) => Sta(async () =>
    {
        var image = Pattern(800, 450);
        var document = new AnnotationDocument(800, 450);
        document.Add(new() { Kind = AnnotationKind.Rectangle, Bounds = new(20, 20, 760, 410), StrokeWidth = 16 });
        document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, 800, 450) });
        document.Add(new() { Kind = kind, Bounds = new(16.25, 12.25, 700.5, 400.5) });
        document.SetPresentation(new() { Crop = new(8, 8, 760, 420), QuarterTurns = 1, Padding = 12, BackgroundColor = "#ABCDEF" });
        var service = new AnnotationPreviewRenderer(image);
        DrawingGroup drawing = await service.Request(document, null, null);
        Assert.True(drawing.IsFrozen);
        Assert.Equal(Pixels(new AnnotationRenderer(image).Render(document)), Flatten(drawing, document.OutputWidth, document.OutputHeight));
        // A second request can reuse frozen caches after the previous STA has ended.
        drawing = await service.Request(document, null, null);
        Assert.Equal(Pixels(new AnnotationRenderer(image).Render(document)), Flatten(drawing, document.OutputWidth, document.OutputHeight));
    });

    [Fact]
    public Task ImmediatePreviewRetainsReadyPatchesButInvalidatesDependentSamples() => Sta(async () =>
    {
        var source = Pattern(400, 300);
        var document = new AnnotationDocument(400, 300);
        var service = new AnnotationPreviewRenderer(source);
        document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(10.25, 10.25, 280.5, 270.5) });
        document.Add(new() { Kind = AnnotationKind.Magnify, Bounds = new(300, 80, 80, 80) });
        await service.Request(document, null, null);
        document.Add(new() { Kind = AnnotationKind.Number, Number = 1, Bounds = new(20, 20, 40, 40) });
        var ready = service.ImmediateLayers(document, null, null, out bool pending);
        Assert.False(pending);
        Assert.Equal(Pixels(new AnnotationRenderer(source).Render(document)), Flatten(ready, 400, 300));

        document.Replace(document.Items[0] with { Bounds = new(70.25, 10.25, 280.5, 270.5) });
        var changed = service.ImmediateLayers(document, null, null, out pending);
        Assert.True(pending);
        var pixels = Flatten(changed, 400, 300);
        // Cover fractional edges and invalidate the magnifier that sampled the previous mask.
        Assert.Equal(new byte[] { 79, 79, 47, 255 }, pixels.Skip((100 * 400 + 70) * 4).Take(4));
        Assert.Equal(new byte[] { 153, 136, 119, 255 }, pixels.Skip((100 * 400 + 330) * 4).Take(4));
        int outside = (100 * 400 + 20) * 4;
        Assert.Equal(Pixels(source).Skip(outside).Take(4), pixels.Skip(outside).Take(4));
    });

    [Fact]
    public Task SnapshotDoesNotObserveLaterDocumentOrDraftPointChanges() => Sta(async () =>
    {
        var image = Pattern(320, 240); var document = new AnnotationDocument(320, 240);
        var rectangle = new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(8, 8, 280, 200), Color = "#123456" };
        document.Add(rectangle);
        var points = new List<AnnotationPoint> { new(0, 0), new(1, 1) };
        var draft = new AnnotationObject { Kind = AnnotationKind.Line, Bounds = new(10, 10, 100, 100), Points = points };
        byte[] expected = Flatten(new AnnotationRenderer(image).PrepareDrawing(document, draft, null, default), 320, 240);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var service = new AnnotationPreviewRenderer(image, (snapshot, preview, replaced, token) =>
        { entered.Set(); release.Wait(token); return new AnnotationRenderer(image).PrepareDrawing(snapshot, preview, replaced, token); });
        Task<DrawingGroup> task = service.Request(document, draft, null);
        try
        {
            Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5))));
            document.Replace(rectangle with { Color = "#ABCDEF" }); points[1] = new(1, 0);
            release.Set(); Assert.Equal(expected, Flatten(await task, 320, 240));
        }
        finally { release.Set(); service.Cancel(); }
    });

    [Fact]
    public Task SupersededRequestsAreCancelledAndOnlyLatestPendingIsRendered() => Sta(async () =>
    {
        var image = Pattern(320, 240); var document = new AnnotationDocument(320, 240);
        var shape = new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(8, 8, 280, 200) }; document.Add(shape);
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); int calls = 0;
        var service = new AnnotationPreviewRenderer(image, (snapshot, preview, replaced, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1) { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); }
            return new AnnotationRenderer(image).PrepareDrawing(snapshot, preview, replaced, token);
        });
        var first = service.Request(document, null, null);
        try
        {
            Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5))));
            document.Replace(shape with { Color = "#123456" }); var second = service.Request(document, null, null);
            document.Replace(shape with { Color = "#ABCDEF" }); var last = service.Request(document, null, null);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            release.Set(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Equal(Pixels(new AnnotationRenderer(image).Render(document)), Flatten(await last, 320, 240));
            Assert.Equal(2, calls);
        }
        finally { release.Set(); service.Cancel(); }
    });

    [Fact]
    public Task RenderFailureDoesNotPoisonNextRequest() => Sta(async () =>
    {
        var image = Pattern(320, 240); var document = new AnnotationDocument(320, 240); int calls = 0;
        var service = new AnnotationPreviewRenderer(image, (snapshot, preview, replaced, token) =>
            Interlocked.Increment(ref calls) == 1 ? throw new IOException("synthetic") : new AnnotationRenderer(image).PrepareDrawing(snapshot, preview, replaced, token));
        await Assert.ThrowsAsync<IOException>(() => service.Request(document, null, null));
        Assert.Equal(Pixels(new AnnotationRenderer(image).Render(document)), Flatten(await service.Request(document, null, null), 320, 240));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task PendingPreviewKeepsDispatcherResponsiveAndCannotDisplayOldPixels(int nextAction) => Sta(async () =>
    {
        var image = Pattern(800, 450); using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var service = new AnnotationPreviewRenderer(image, (snapshot, preview, replaced, token) =>
        { entered.Set(); release.Wait(token); return new AnnotationRenderer(image).PrepareDrawing(snapshot, preview, replaced, token); });
        var view = new EditorView(image, service);
        var window = new Window { Content = view, Width = 900, Height = 640, ShowInTaskbar = false, ShowActivated = false };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            window.Show(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            view.Document.Add(new() { Kind = AnnotationKind.Mosaic, Bounds = new(0, 0, 800, 450) });
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5))));
            Assert.True(view.IsPreviewPending);
            bool responsive = false; await window.Dispatcher.InvokeAsync(() => responsive = true); Assert.True(responsive);
            var surface = Descendants(view).OfType<EditorSurface>().Single();
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(surface), null, new Rect(0, 0, 1, 1));
            var capture = new RenderTargetBitmap(1, 1, 96, 96, PixelFormats.Pbgra32); capture.Render(visual);
            Assert.Equal(new byte[] { 79, 79, 47, 255 }, Pixels(capture)); // DarkSlateGray, never the old source.
            if (nextAction == 2)
            {
                Task pending = view.PreviewReady;
                view.Document.Undo(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await pending; Assert.False(view.IsPreviewPending); Assert.False(view.HasPreviewError);
                var restored = new RenderTargetBitmap(1, 1, 96, 96, PixelFormats.Pbgra32); restored.Render(visual);
                Assert.NotEqual(new byte[] { 79, 79, 47, 255 }, Pixels(restored));
                return;
            }
            if (nextAction == 1)
            {
                window.Content = null;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await view.PreviewReady; Assert.False(view.IsPreviewPending);
                // Reattaching must schedule a fresh request rather than remain cancelled.
                release.Set(); window.Content = view;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            else release.Set();
            await view.PreviewReady;
            Assert.False(view.IsPreviewPending);
            Assert.DoesNotContain(Descendants(view).OfType<TextBlock>(), x => x.Visibility == Visibility.Visible && x.Text.StartsWith("正在更新预览"));
        }
        finally { release.Set(); service.Cancel(); window.Close(); }
    });

    [Fact]
    public Task PreviewFailureIsVisibleAndUndoRestoresUsableCanvas() => Sta(async () =>
    {
        var image = Pattern(800, 450);
        var service = new AnnotationPreviewRenderer(image, (_, _, _, _) => throw new IOException("synthetic"));
        var view = new EditorView(image, service);
        var window = new Window { Content = view, Width = 900, Height = 640, ShowInTaskbar = false, ShowActivated = false };
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        try
        {
            view.Document.Add(new() { Kind = AnnotationKind.Blur, Bounds = new(0, 0, 800, 450) });
            window.Show(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); await view.PreviewReady;
            Assert.True(view.HasPreviewError);
            Assert.Contains(Descendants(view).OfType<TextBlock>(), x => x.Visibility == Visibility.Visible && x.Text.StartsWith("预览暂时无法生成"));
            view.Document.Undo(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(view.HasPreviewError); Assert.False(view.IsPreviewPending);
        }
        finally { service.Cancel(); window.Close(); }
    });

    [Fact]
    public async Task ActualAppDispatchesWhileCompositing4KPreview()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SnapFusion.slnx"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-preview-" + Guid.NewGuid().ToString("N"));
        var info = new ProcessStartInfo(Path.Combine(root.FullName, "src", "SnapFusion.App", "bin", configuration, "net10.0-windows", "SnapFusion.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        info.ArgumentList.Add("--preview-perf"); info.ArgumentList.Add(directory); info.Environment["DOTNET_ROOT"] = Path.Combine(root.FullName, ".tools", "dotnet");
        try
        {
            using var process = Process.Start(info)!;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); cancellation.CancelAfter(TimeSpan.FromSeconds(45));
            try { await process.WaitForExitAsync(cancellation.Token); } catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "report.json"), TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, json); using var report = JsonDocument.Parse(json);
            Assert.True(report.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal(6, report.RootElement.GetProperty("checks").EnumerateObject().Count());
            Assert.All(report.RootElement.GetProperty("checks").EnumerateObject(), x => Assert.True(x.Value.GetBoolean(), x.Name));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static BitmapSource Pattern(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i] = (byte)(x * 7); pixels[i + 1] = (byte)(y * 11); pixels[i + 2] = (byte)(x + y); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4); image.Freeze(); return image;
    }
    private static byte[] Flatten(DrawingGroup drawing, int width, int height)
    {
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) dc.DrawDrawing(drawing);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); return Pixels(bitmap);
    }
    private static byte[] Pixels(BitmapSource source)
    {
        var image = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var descendant in Descendants(child)) yield return descendant; }
    }
    private static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher; SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Exception? failure = null;
            dispatcher.BeginInvoke(new Action(async () =>
            { try { await action(); } catch (Exception error) { failure = error; } finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); } }));
            Dispatcher.Run(); if (failure is null) done.TrySetResult(); else done.TrySetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
    }
}
