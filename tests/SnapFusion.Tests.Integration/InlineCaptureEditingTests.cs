using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task InlineEditingDrawsOnTheFrozenRegionAndCopiesTheComposedOutput() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        BitmapSource? copied = null;
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (image, _) => { copied = image; return Task.CompletedTask; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Click(window, "矩形");
        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        window.CommitRectangle(new Point(left + 6 / window.Scale, top + 6 / window.Scale), new Point(left + 46 / window.Scale, top + 36 / window.Scale));

        Assert.Single(session.Document.Items);
        var annotation = session.Document.Items[0];
        Assert.Equal(AnnotationKind.Rectangle, annotation.Kind);
        Assert.Equal(6, annotation.Bounds.X);
        Assert.Equal(40, annotation.Bounds.Width);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await window.PreviewReady;
        SaveEvidence(window, "inline-edit.png");

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "复制")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Copied, outcome.Kind);
        Assert.NotNull(copied);
        Assert.Equal(region.Width, copied!.PixelWidth);
        Assert.Equal(region.Height, copied.PixelHeight);

        var pixels = new byte[copied.PixelWidth * copied.PixelHeight * 4];
        copied.CopyPixels(pixels, copied.PixelWidth * 4, 0);
        bool hasAnnotationColour = false, hasFrozenColour = false;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            byte b = pixels[index], g = pixels[index + 1], r = pixels[index + 2];
            if (r > 180 && g < 90 && b < 90) hasAnnotationColour = true;
            if (b > 140 && g > 80 && r < 60) hasFrozenColour = true;
        }
        Assert.True(hasAnnotationColour, "合成输出里没有矩形标注的红色描边。");
        Assert.True(hasFrozenColour, "合成输出丢失了冻结帧的原始像素。");
    });

    [Fact]
    public Task FailedSaveKeepsTheSessionAndTheDrawing() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>("目标文件被占用，当前编辑已保留，可重试。")
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Click(window, "矩形");
        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        window.CommitRectangle(new Point(left + 4 / window.Scale, top + 4 / window.Scale), new Point(left + 30 / window.Scale, top + 24 / window.Scale));

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "保存…")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Assert.True(window.IsVisible, "保存失败后快捷编辑窗口不应关闭。");
        Assert.Single(session.Document.Items);
        Assert.NotEqual(CaptureSessionState.Closed, session.State);
        var finished = await Task.WhenAny(outcomeTask, Task.Delay(500, TestContext.Current.CancellationToken));
        Assert.NotSame(outcomeTask, finished);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "关闭")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Cancelled, outcome.Kind);
    });

    [Theory]
    [InlineData("矩形", AnnotationKind.Rectangle)]
    [InlineData("椭圆", AnnotationKind.Ellipse)]
    [InlineData("箭头", AnnotationKind.Arrow)]
    [InlineData("画笔", AnnotationKind.Pen)]
    [InlineData("马赛克", AnnotationKind.Mosaic)]
    public Task EveryQuickToolAddsItsAnnotationFromTheToolbar(string label, AnnotationKind kind) => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == label)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        window.CommitRectangle(new Point(left + 8 / window.Scale, top + 8 / window.Scale), new Point(left + 52 / window.Scale, top + 40 / window.Scale));

        Assert.Single(session.Document.Items);
        Assert.Equal(kind, session.Document.Items[0].Kind);
        Assert.Equal(8, session.Document.Items[0].Bounds.X);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "复制")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Copied, outcome.Kind);
    });

    [Fact]
    public Task TextToolTypesInPlaceAndCommitsWithoutDisturbingTheSession() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "文字")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        window.StartText(new Point(left + 10 / window.Scale, top + 12 / window.Scale));

        // The inline text editor is the only text box hosted directly by the window canvas.
        var editor = Descendants<TextBox>(window).Single(box => box.Parent is Canvas);
        editor.Text = "标注文本 R T M";
        // Enter commits the text; letters typed before it must not switch tools or cancel the session.
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Enter)
        { RoutedEvent = UIElement.KeyDownEvent });

        Assert.Single(session.Document.Items);
        var text = session.Document.Items[0];
        Assert.Equal(AnnotationKind.Text, text.Kind);
        Assert.Equal("标注文本 R T M", text.Text);
        Assert.True(text.Bounds.Width >= 1 && text.Bounds.Height >= 1);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "复制")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Copied, outcome.Kind);
    });

    [Fact]
    public Task SelectingMovingDeletingAndRedoingWorksThroughTheRealToolbar() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        Click(window, "矩形");
        window.CommitRectangle(new Point(left + 10 / window.Scale, top + 10 / window.Scale), new Point(left + 50 / window.Scale, top + 40 / window.Scale));
        Assert.Single(session.Document.Items);
        double originalX = session.Document.Items[0].Bounds.X;

        // Switch to the select tool and drag the existing annotation.
        Click(window, "选择/移动");
        window.BeginMove(new Point(left + 20 / window.Scale, top + 20 / window.Scale));
        window.ContinueMove(new Point(left + 32 / window.Scale, top + 26 / window.Scale));
        window.EndMove();
        Assert.Equal(originalX + 12, session.Document.Items[0].Bounds.X, 1);
        Assert.Equal(16, session.Document.Items[0].Bounds.Y, 1);

        // Undo and redo travel through the document history.
        Click(window, "撤销");
        Assert.Equal(originalX, session.Document.Items[0].Bounds.X, 1);
        Click(window, "重做");
        Assert.Equal(originalX + 12, session.Document.Items[0].Bounds.X, 1);

        // Delete removes the selected object and can be undone.
        window.BeginMove(new Point(left + 22 / window.Scale, top + 22 / window.Scale));
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Delete)
        { RoutedEvent = UIElement.PreviewKeyDownEvent });
        Assert.Empty(session.Document.Items);
        Click(window, "撤销");
        Assert.Single(session.Document.Items);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "关闭")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Cancelled, outcome.Kind);
    });

    [Fact]
    public Task PropertyRowFollowsTheActiveToolAndAppliesToNewAnnotations() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Click(window, "文字");
        Assert.True(Descendants<ComboBox>(window).Single(box => AutomationProperties.GetName(box) == "字号").IsVisible);
        Assert.False(Descendants<ComboBox>(window).Single(box => AutomationProperties.GetName(box) == "线宽").IsVisible);

        Click(window, "矩形");
        var thickness = Descendants<ComboBox>(window).Single(box => AutomationProperties.GetName(box) == "线宽");
        Assert.True(thickness.IsVisible);
        Assert.False(Descendants<ComboBox>(window).Single(box => AutomationProperties.GetName(box) == "字号").IsVisible);

        // A legal value typed into the property field reaches the next annotation.
        thickness.Text = "7";
        await CommitPropertyField(window, thickness);
        Assert.Equal(7, window.CurrentThickness);

        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        window.CommitRectangle(new Point(left + 8 / window.Scale, top + 8 / window.Scale), new Point(left + 52 / window.Scale, top + 40 / window.Scale));
        Assert.Equal(7, session.Document.Items[0].StrokeWidth);

        // An illegal value is reported in place and does not change the annotation defaults.
        thickness.Text = "0";
        await CommitPropertyField(window, thickness);
        Assert.Contains("1 到 64", window.StatusText);
        Assert.Equal(7, window.CurrentThickness);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "关闭")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Cancelled, outcome.Kind);
    });

    [Fact]
    public Task AdjustingTheRangeCropsTheExportAndKeepsAnnotationsAnchored() => OnSta(async () =>
    {
        var frame = BuildFrame();
        var region = new PixelRect(20, 30, 120, 80);
        var session = new CaptureSession(frame, region);
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => Task.CompletedTask,
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        var outcomeTask = window.RunAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        double left = (region.X - window.WindowBounds.X) / window.Scale;
        double top = (region.Y - window.WindowBounds.Y) / window.Scale;
        Click(window, "矩形");
        window.CommitRectangle(new Point(left + 4 / window.Scale, top + 4 / window.Scale), new Point(left + 30 / window.Scale, top + 24 / window.Scale));
        var annotation = session.Document.Items[0];
        Assert.Equal(4, annotation.Bounds.X);

        // Drag the top-left range handle inwards; the export range shrinks inside the frozen region.
        Click(window, "调整范围");
        window.BeginRangeDrag(new Point(left, top));
        window.ContinueRangeDrag(new Point(left + 10 / window.Scale, top + 8 / window.Scale));
        window.EndRangeDrag();

        Assert.Equal(10, session.Crop.X);
        Assert.Equal(8, session.Crop.Y);
        Assert.Equal(region.Width - 10, session.Crop.Width);
        Assert.Equal(region.Height - 8, session.Crop.Height);
        // The annotation keeps its anchor and stays in the document even when it leaves the range.
        Assert.Equal(4, session.Document.Items[0].Bounds.X);
        Assert.Equal(4, session.Document.Items[0].Bounds.Y);

        BitmapSource composed = window.Compose();
        Assert.Equal(region.Width - 10, composed.PixelWidth);
        Assert.Equal(region.Height - 8, composed.PixelHeight);
        // The physical origin follows the exported range.
        Assert.Equal(region.X + 10, session.OutputOrigin.X);
        Assert.Equal(region.Y + 8, session.OutputOrigin.Y);

        // Undo restores the full range.
        Click(window, "撤销");
        Assert.Equal(0, session.Crop.X);
        Assert.Equal(0, session.Crop.Y);
        Assert.Equal(region.Width, session.Crop.Width);
        Assert.Equal(region.Height, session.Crop.Height);

        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "关闭")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var outcome = await outcomeTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(InlineEditOutcomeKind.Cancelled, outcome.Kind);
    });

    private static void Click(Window window, string name) =>
        Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Moves the real keyboard focus away from the property field so its lost-focus commit runs.</summary>
    private static async Task CommitPropertyField(Window window, ComboBox box)
    {
        box.Focus();
        await Dispatcher.Yield(DispatcherPriority.Input);
        Descendants<Button>(window).First(button => AutomationProperties.GetName(button) == "选择/移动").Focus();
        await Dispatcher.Yield(DispatcherPriority.Input);
        await Task.Delay(30, TestContext.Current.CancellationToken);
    }

    private static void SaveEvidence(Window window, string fileName)
    {
        string root = FindProjectRoot();
        string directory = Path.Combine(root, "artifacts", "verification", "inline-editing", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        bitmap.Freeze();
        using var stream = File.Create(Path.Combine(directory, fileName));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }

    private static CaptureFrame BuildFrame()
    {
        const int width = 200, height = 120;
        var buffer = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                buffer[index] = 172;      // B
                buffer[index + 1] = 104;  // G
                buffer[index + 2] = 36;   // R
                buffer[index + 3] = 255;
            }
        }
        return new CaptureFrame(new PixelPoint(0, 0), width, height, width * 4, buffer);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T item) yield return item;
            foreach (var next in Descendants<T>(child)) yield return next;
        }
    }

    private static Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            nint previousDpi = G02TestSupport.SetThreadDpiAwarenessContext(-4);
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(); }
                    catch (Exception error) { failure = error; }
                    finally
                    {
                        try { await CleanupInlineFixturesAsync(); }
                        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }));
                Dispatcher.Run();
            }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            finally
            {
                G02TestSupport.SetThreadDpiAwarenessContext(previousDpi);
                if (failure is null) completion.TrySetResult(); else completion.TrySetException(failure);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }
}



