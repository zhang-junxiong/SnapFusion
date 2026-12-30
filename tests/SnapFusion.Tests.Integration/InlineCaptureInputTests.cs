using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task InitialShowActivatesAndAcceptsKeyboardWithoutASecondActivation() => OnSta(async () =>
    {
        int copies = 0;
        var window = new QuickEditWindow(InputSession(), new QuickEditServices
        {
            CopyAsync = (_, _) => { copies++; return Task.CompletedTask; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            Task<InlineEditOutcome> outcome = window.RunAsync(TestContext.Current.CancellationToken);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await window.PreviewReady;
            // Do not call Ready(), Activate() or click a tool: initial Show must establish
            // focus itself so shortcuts work immediately after selection release.
            Assert.True(window.IsActive);
            Assert.Same(window, Keyboard.FocusedElement);
            bool routed = false;
            window.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
                routed |= args.Key == Key.Enter), true);
            // Enter is the specified immediate-copy shortcut. Bare T is not a
            // Quick shortcut and must not be mistaken for a focus diagnostic.
            NativeKey(window, 0x0D);
            Assert.True(routed, "The native Enter must reach the initially focused Quick window.");
            Assert.Equal(InlineEditOutcomeKind.Copied,
                (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
            Assert.Equal(1, copies);
            Assert.False(window.IsVisible);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task HiddenNativePlacementPreparesDpiAndFrozenPreviewBeforeShow() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        bool observed = false, previewPresent = false, contextReady = false;
        double firstScale = 0, actualScale = 0;
        window.SourceInitialized += (_, _) =>
        {
            observed = true;
            firstScale = window.Scale;
            actualScale = new DisplayGeometryService().GetDpiForWindow(new WindowInteropHelper(window).Handle) / 96d;
            Assert.False(window.IsVisible);
            Assert.False(IsWindowVisibleForStartup(new WindowInteropHelper(window).Handle));
            // EnsureHandle prepares Content before Show attaches it to the Window's
            // visual tree. Inspect the prepared root, then verify attachment below.
            var root = Assert.IsAssignableFrom<DependencyObject>(window.Content);
            previewPresent = Descendants<Image>(root).Single().Source is not null;
            var fields = Descendants<ComboBox>(root).ToArray();
            contextReady = fields.Single(item => AutomationProperties.GetName(item) == "线宽").Visibility == Visibility.Collapsed &&
                fields.Single(item => AutomationProperties.GetName(item) == "字号").Visibility == Visibility.Collapsed &&
                fields.Single(item => AutomationProperties.GetName(item) == "字体").Visibility == Visibility.Collapsed;
        };
        try
        {
            _ = window.RunAsync(); await Ready(window);
            Assert.True(observed);
            Assert.Equal(actualScale, firstScale);
            Assert.True(previewPresent, "The first HWND layout must already contain the frozen image.");
            Assert.True(contextReady, "The first HWND measure must only include the active tool's property controls.");
            Assert.True(IsWindowVisibleForStartup(new WindowInteropHelper(window).Handle));
            Assert.NotNull(Descendants<Image>(window).Single().Source);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisibleForStartup(nint window);

    [Fact]
    public Task EveryQuickToolHasACompleteMouseTargetBeforeAnyThemeApplicationExists() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            var outputButtons = new[] { "贴图", "复制", "保存…" }.Select(name =>
                Descendants<Button>(window).Single(item => AutomationProperties.GetName(item) == name)).ToArray();
            Assert.All(outputButtons, button =>
            {
                Assert.Equal(outputButtons[0].ActualWidth, button.ActualWidth);
                Assert.Equal(outputButtons[0].ActualHeight, button.ActualHeight);
            });
            foreach (string name in new[] { "选择/移动", "矩形", "椭圆", "箭头", "画笔", "文字", "马赛克", "调整范围" })
            {
                var button = Descendants<Button>(window).Single(item => AutomationProperties.GetName(item) == name);
                // Test a blank part of the button as well as the icon centre: the whole
                // control must receive input even when a vector glyph has an empty centre.
                foreach (Point local in new[] { new Point(button.ActualWidth / 2, button.ActualHeight / 2), new Point(3, 3) })
                {
                    var target = window.InputHitTest(button.TranslatePoint(local, window)) as DependencyObject;
                    bool hitsButton = false;
                    for (var current = target; current is not null; current = VisualTreeHelper.GetParent(current))
                        if (ReferenceEquals(current, button)) { hitsButton = true; break; }
                    Assert.True(hitsButton, $"{name} at {local} hit {InputAncestors(target)} instead of the full button.");
                }
            }
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task NativeToolbarClicksLeaveRangeModeAndKeepTheSelectedObjectForProperties() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Ready(window);
            await NativeClick(window, "调整范围");
            await NativeClick(window, "矩形");
            await NativeDrag(window, ImagePoint(window, 12, 15), ImagePoint(window, 65, 55));
            var item = Assert.Single(session.Document.Items);
            await NativeClick(window, "选择/移动");
            await NativeMouse(window, 0x0201, ImagePoint(window, 30, 30), 1);
            await NativeMouse(window, 0x0202, ImagePoint(window, 30, 30), 0);
            Assert.Equal(item.Id, window.Selected?.Id);
            await NativeClick(window, "颜色 蓝 #2563EB");
            Assert.Equal(item.Id, window.Selected?.Id);
            Assert.Equal("#2563EB", session.Document.Items[0].Color);
            await NativeClick(window, "删除对象");
            Assert.Empty(session.Document.Items);
            await NativeClick(window, "撤销");
            Assert.Single(session.Document.Items);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PropertyEnterCommitsHexAndWidthWithoutCopyingOrDeletingTheObject() => OnSta(async () =>
    {
        int copies = 0;
        var session = InputSession();
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => { copies++; return Task.CompletedTask; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "矩形");
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 70, 55));
            await NativeClick(window, "选择/移动");
            window.SelectAt(new Point(30, 30));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var color = Descendants<TextBox>(window).Single(box => AutomationProperties.GetName(box) == "颜色值");
            var thickness = Descendants<ComboBox>(window).Single(box => AutomationProperties.GetName(box) == "线宽");
            Point widthSlot = thickness.TranslatePoint(new Point(), window);
            Assert.False(color.IsVisible);
            await NativeClick(window, "自定义颜色");
            Assert.Equal(widthSlot, thickness.TranslatePoint(new Point(), window));
            await NativeClickElement(window, color); color.Text = "#123abc";
            NativeKey(window, 0x0D);
            Assert.Equal("#123ABC", Assert.Single(session.Document.Items).Color);
            Assert.False(color.IsVisible);
            Assert.Equal(0, copies); Assert.True(window.IsVisible);
            thickness.Focus(); thickness.Text = "13";
            NativeKey(window, 0x0D);
            Assert.Equal(13, Assert.Single(session.Document.Items).StrokeWidth);
            Assert.Equal(0, copies);
            NativeKey(window, 0x2E);
            Assert.Single(session.Document.Items);
            thickness.Text = "8";
            NativeKey(window, 0x1B);
            Assert.Equal("13", thickness.Text);
            Assert.Equal(13, Assert.Single(session.Document.Items).StrokeWidth);
            Assert.True(window.IsVisible);
            thickness.IsDropDownOpen = true;
            NativeKey(window, 0x0D);
            Assert.Equal(0, copies); Assert.True(window.IsVisible);
            thickness.IsDropDownOpen = false;
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData("矩形")]
    [InlineData("画笔")]
    public Task NativeClickOnAnnotationDoesNotReportMoveOrCreateAnUndoStep(string toolName) => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, toolName);
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 70, 54));
            var original = Assert.Single(session.Document.Items);
            int revision = session.Revision;
            await NativeClick(window, "选择/移动");
            Point point = ImagePoint(window, 40, 33);
            await NativeMouse(window, 0x0201, point, 1);
            await NativeMouse(window, 0x0202, point, 0);
            Assert.Equal(original.Id, window.Selected?.Id);
            Assert.Equal(original.Bounds, session.Document.Items[0].Bounds);
            Assert.Equal(original.Points, session.Document.Items[0].Points);
            Assert.Equal(revision, session.Revision);
            Assert.Contains("已选中标注", window.StatusText);
            Assert.DoesNotContain("已移动", window.StatusText);
            await NativeClick(window, "撤销");
            Assert.Empty(session.Document.Items);
            Assert.False(session.Document.CanUndo);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    private static CaptureFrame BuildCoordinateFrame()
    {
        var source = BuildFrame();
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
        {
            int index = y * source.Stride + x * 4;
            source.Bgra32[index] = (byte)x;
            source.Bgra32[index + 1] = (byte)y;
        }
        return source;
    }

    private static void AssertFrozenRangeExport(QuickEditWindow window, PixelRect shifted)
    {
        var exported = window.Compose();
        Assert.Equal(shifted.Width, exported.PixelWidth);
        Assert.Equal(shifted.Height, exported.PixelHeight);
        var pixels = new byte[shifted.Width * shifted.Height * 4];
        exported.CopyPixels(pixels, shifted.Width * 4, 0);
        Assert.Equal(window.Session.Source.Crop(shifted).Bgra32, pixels);
    }

    [Fact]
    public Task DefaultMoveRoutesBlankAndObjectDragsAndExportsTheFrozenRange() => OnSta(async () =>
    {
        var initial = new PixelRect(20, 30, 100, 60);
        var session = new CaptureSession(BuildCoordinateFrame(), initial);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var move = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "选择/移动");
            Assert.Equal("已选择", AutomationProperties.GetItemStatus(move));
            window.BeginMove(ImagePoint(window, 50, 30));
            window.ContinueMove(ImagePoint(window, 40, 22));
            window.EndMove();
            var shifted = new PixelRect(10, 22, initial.Width, initial.Height);
            Assert.Equal(shifted, session.OutputBounds);
            Assert.Empty(session.Document.Items);
            AssertFrozenRangeExport(window, shifted);

            Click(window, "撤销");
            Assert.Equal(initial, session.OutputBounds);
            Assert.False(session.Document.CanUndo);
            Click(window, "矩形");
            window.CommitRectangle(ImagePoint(window, 24, 22), ImagePoint(window, 61, 47));
            var drawn = Assert.Single(session.Document.Items);
            Click(window, "选择/移动");
            window.BeginMove(ImagePoint(window, 41, 35));
            window.ContinueMove(ImagePoint(window, 48, 40));
            window.EndMove();
            var moved = Assert.Single(session.Document.Items);
            Assert.Equal(drawn.Id, moved.Id);
            Assert.Equal(drawn.Bounds with { X = drawn.Bounds.X + 7, Y = drawn.Bounds.Y + 5 }, moved.Bounds);
            Assert.Equal(initial, session.OutputBounds);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task DefaultMoveDragsBlankOutputAndGivesAnnotationsPriority() => OnSta(async () =>
    {
        var session = InputSession(width: 100, height: 60, BuildCoordinateFrame());
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            var move = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "选择/移动");
            Assert.Equal("已选择", AutomationProperties.GetItemStatus(move));
            var initial = session.OutputBounds;
            await NativeDrag(window, ImagePoint(window, 50, 30), ImagePoint(window, 40, 22));
            var shifted = session.OutputBounds;
            Assert.InRange(shifted.X, initial.X - 11, initial.X - 9);
            Assert.InRange(shifted.Y, initial.Y - 9, initial.Y - 7);
            Assert.Equal(initial.Width, shifted.Width);
            Assert.Equal(initial.Height, shifted.Height);
            Assert.Empty(session.Document.Items);
            AssertFrozenRangeExport(window, shifted);
            await NativeClick(window, "撤销");
            Assert.Equal(initial, session.OutputBounds);
            Assert.False(session.Document.CanUndo);

            await NativeClick(window, "矩形");
            await NativeDrag(window, ImagePoint(window, 15, 15), ImagePoint(window, 45, 37));
            var drawn = Assert.Single(session.Document.Items);
            await NativeClick(window, "选择/移动");
            await NativeDrag(window, ImagePoint(window, 29, 26), ImagePoint(window, 38, 32));
            var moved = Assert.Single(session.Document.Items);
            Assert.Equal(drawn.Id, moved.Id);
            Assert.InRange(moved.Bounds.X - drawn.Bounds.X, 8, 10);
            Assert.InRange(moved.Bounds.Y - drawn.Bounds.Y, 5, 7);
            Assert.Equal(initial, session.OutputBounds);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task NativeRangeTranslationUsesTheOriginalCropForEveryMove() => OnSta(async () =>
    {
        var session = InputSession();
        session.Document.Crop(new ImageCrop(10, 10, 80, 50));
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "调整范围");
            var start = ImagePoint(window, 50, 35);
            await NativeMouse(window, 0x0201, start, 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 55, 38), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 56, 39), 1);
            await NativeMouse(window, 0x0202, ImagePoint(window, 57, 40), 0);
            Assert.InRange(session.Crop.X, 16, 18);
            Assert.InRange(session.Crop.Y, 14, 16);
            Assert.Equal(80, session.Crop.Width);
            await NativeClick(window, "撤销");
            Assert.Equal(new ImageCrop(10, 10, 80, 50), session.Crop);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task NativeEdgeDragAdjustsTheSelectionWithoutSwitchingTheAnnotationTool() => OnSta(async () =>
    {
        var session = InputSession(height: 90);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Ready(window);
            await NativeClick(window, "矩形");
            await NativeDrag(window, ImagePoint(window, 15, 15), ImagePoint(window, 60, 45));
            var annotation = Assert.Single(session.Document.Items);
            var bounds = session.OutputBounds;
            var toolbar = window.ToolbarBounds;

            await NativeMouse(window, 0x0201, ImagePoint(window, 149, 45), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 169, 45), 1);
            Assert.Equal(toolbar, window.ToolbarBounds);
            await NativeMouse(window, 0x0202, ImagePoint(window, 170, 45), 0);

            Assert.Equal(bounds.Origin, session.OutputBounds.Origin);
            Assert.Equal(bounds.Height, session.OutputBounds.Height);
            Assert.InRange(session.OutputBounds.Width, bounds.Width + 19, bounds.Width + 21);
            Assert.Equal(annotation.Id, Assert.Single(session.Document.Items).Id);
            Assert.Equal(annotation.Bounds, session.Document.Items[0].Bounds);
            await NativeDrag(window, ImagePoint(window, 45, 20), ImagePoint(window, 90, 55));
            Assert.Equal(2, session.Document.Items.Count);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 30)]
    public Task TinyCaptureRangeDoesNotThrowOrCreateInvalidBounds(int width, int height) => OnSta(async () =>
    {
        var session = InputSession(width, height);
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "调整范围");
            await NativeDrag(window, ImagePoint(window, 0, 0), ImagePoint(window, width + 5, height + 5));
            Assert.InRange(session.Crop.Width, 1, width);
            Assert.InRange(session.Crop.Height, 1, height);
            Assert.True(window.IsVisible);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task EscapeCancelsTheNativeGestureAndDoesNotCloseOrCommitOnRelease() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "矩形");
            await NativeMouse(window, 0x0201, ImagePoint(window, 10, 12), 1);
            await NativeMouse(window, 0x0200, ImagePoint(window, 60, 50), 1);
            NativeKey(window, 0x1B);
            Assert.False(window.IsMouseCaptured); Assert.True(window.IsVisible);
            await NativeMouse(window, 0x0202, ImagePoint(window, 80, 60), 0);
            Assert.Empty(session.Document.Items);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task TextCommitKeepsTheClickedImageOrigin() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "文字");
            await NativeMouse(window, 0x0201, ImagePoint(window, 35, 24), 1);
            await NativeMouse(window, 0x0202, ImagePoint(window, 35, 24), 0);
            var text = Descendants<TextBox>(window).Single(box => box.Parent is Canvas);
            text.Text = "A";
            NativeKey(window, 0x0D);
            var item = Assert.Single(session.Document.Items);
            Assert.InRange(item.Bounds.X, 34, 36);
            Assert.InRange(item.Bounds.Y, 23, 25);
            Assert.True(window.IsVisible);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(1800, 900, 100, 100, 1920, 1040, 1)]
    [InlineData(0, 0, 1920, 1080, 1920, 1040, 1)]
    [InlineData(1250, 600, 30, 30, 1280, 680, 2)]
    [InlineData(-100, 200, 90, 90, 1024, 728, 1.5)]
    public void ToolbarBoundsRemainInsideTheWorkArea(int x, int y, int width, int height, int workWidth, int workHeight, double scale)
    {
        var work = new PixelRect(x < 0 ? -1024 : 0, 0, workWidth, workHeight);
        var bounds = QuickEditWindow.CalculateToolbarBounds(new(x, y, width, height), work,
            (int)(760 * scale), (int)(130 * scale), (int)(8 * scale), (int)(8 * scale));
        Assert.True(work.Contains(bounds));
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
    }

    [Fact]
    public Task SlowOutputIsExclusiveAndCancellationWaitsForItsCleanup() => OnSta(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var session = InputSession();
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = async (_, token) =>
            {
                calls++; started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { await cleanup.Task; }
            },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            var outcome = window.RunAsync(); await Ready(window);
            await NativeClick(window, "矩形");
            await NativeClick(window, "复制"); await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            NativeKey(window, 0x0D);
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 60, 50));
            Assert.Empty(session.Document.Items); Assert.Equal(1, calls);
            window.CancelSession();
            Assert.False(outcome.IsCompleted); Assert.False(window.CleanupTask.IsCompleted);
            cleanup.TrySetResult();
            Assert.Equal(InlineEditOutcomeKind.Cancelled, (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
            await window.CleanupTask;
        }
        finally { cleanup.TrySetResult(); window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeactivationDiscardsAnUntouchedCaptureButKeepsAnEditedCapture(bool hasAnnotation) => OnSta(async () =>
    {
        var session = new CaptureSession(BuildFrame(), new PixelRect(20, 30, 120, 80));
        var window = new QuickEditWindow(session, NoOutputServices());
        try
        {
            var outcome = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (hasAnnotation)
            {
                Click(window, "矩形");
                window.CommitRectangle(ImagePoint(window, 12, 14), ImagePoint(window, 67, 54));
            }

            window.HandleDeactivation();
            if (!hasAnnotation)
            {
                Assert.Equal(InlineEditOutcomeKind.Cancelled,
                    (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
                Assert.False(window.IsVisible);
                return;
            }

            Assert.True(window.IsVisible);
            Assert.False(outcome.IsCompleted);
            Assert.False(window.Topmost);
            Assert.True(window.CanResumeEditing);
            var original = Assert.Single(session.Document.Items);
            Assert.True(session.Document.CanUndo);

            window.CommitRectangle(ImagePoint(window, 50, 40), ImagePoint(window, 100, 72));
            Assert.Equal(2, session.Document.Items.Count);
            window.Undo();
            Assert.Equal(original, Assert.Single(session.Document.Items));
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task EscapeCancelsOnlyThePendingOutputAndLeavesTheEditedCaptureRetryable() => OnSta(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var session = new CaptureSession(BuildFrame(), new PixelRect(20, 30, 120, 80));
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = async (_, token) =>
            {
                if (++attempts != 1) return;
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            var outcome = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Click(window, "矩形");
            window.CommitRectangle(ImagePoint(window, 12, 14), ImagePoint(window, 67, 54));
            var original = Assert.Single(session.Document.Items);
            Click(window, "复制");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
            { RoutedEvent = UIElement.PreviewKeyDownEvent });
            await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(window.IsVisible);
            Assert.False(outcome.IsCompleted);
            Assert.False(window.IsOutputPending);
            Assert.Equal(original, Assert.Single(session.Document.Items));
            Assert.True(session.Document.CanUndo);

            Click(window, "复制");
            Assert.Equal(InlineEditOutcomeKind.Copied,
                (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
            Assert.Equal(2, attempts);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task ChangedRevisionSurvivesAnOlderOutputAndAdvancedRejectionKeepsUndo() => OnSta(async () =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool accept = false;
        var session = InputSession();
        var window = new QuickEditWindow(session, new QuickEditServices
        {
            CopyAsync = (_, _) => { outputStarted.TrySetResult(); return release.Task; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null),
            ConfirmAdvancedAsync = _ => Task.FromResult(accept)
        });
        try
        {
            var outcome = window.RunAsync(); await Ready(window);
            await NativeClick(window, "复制");
            await outputStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            session.Document.Add(new AnnotationObject { Kind = AnnotationKind.Rectangle, Bounds = new(10, 12, 20, 25) });
            release.TrySetResult(); await window.CleanupTask;
            Assert.False(outcome.IsCompleted); Assert.True(window.IsVisible);
            await NativeClick(window, "高级编辑"); await window.CleanupTask;
            Assert.False(outcome.IsCompleted); Assert.True(session.Document.CanUndo);
            accept = true;
            await NativeClick(window, "高级编辑");
            var result = await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(InlineEditOutcomeKind.Advanced, result.Kind);
            Assert.Same(session.Document, result.Document);
            Assert.Equal(session.Selection.Origin, result.Origin);
            Assert.Equal(session.Id, result.SessionId);
            Assert.NotNull(result.Original); Assert.Null(result.Composed);
            Assert.True(result.Document!.CanUndo);
            result.Document.Undo(); Assert.Empty(result.Document.Items);
        }
        finally { release.TrySetResult(); window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task ACommittedOutputIsNotReportedAsCancelledWhenCancellationArrivesLate() => OnSta(async () =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new QuickEditWindow(InputSession(), new QuickEditServices
        {
            CopyAsync = (_, _) => { outputStarted.TrySetResult(); return release.Task; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        try
        {
            var outcome = window.RunAsync(); await Ready(window);
            await NativeClick(window, "复制");
            await outputStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            window.CancelSession();
            Assert.False(outcome.IsCompleted);
            release.TrySetResult();
            Assert.Equal(InlineEditOutcomeKind.Copied, (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
        }
        finally { release.TrySetResult(); window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RoutineCaptureLimitationsStayInDetailsAndOnlyABlackFrameShowsAWarning(bool allBlack) => OnSta(async () =>
    {
        const string color = "HDR 内容可能有色差。";
        const string protection = "受保护内容可能无法捕获。";
        const string blackFrame = "截图全部为黑色，请核对。";
        var warnings = new List<CaptureWarning>
        {
            new(CaptureWarningCode.ColorFidelityLimited, color),
            new(CaptureWarningCode.ProtectedContentMayBeMissing, protection)
        };
        if (allBlack) warnings.Add(new(CaptureWarningCode.AllBlackFrame, blackFrame));
        var frame = BuildFrame();
        var warned = new CaptureFrame(frame.Origin, frame.Width, frame.Height, frame.Stride, frame.Bgra32, warnings);
        var window = new QuickEditWindow(new CaptureSession(warned, new PixelRect(20, 30, 120, 80)), NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Click(window, "矩形");
            window.CommitRectangle(ImagePoint(window, 10, 12), ImagePoint(window, 60, 50));
            window.UpdateLayout();

            var details = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "截图说明");
            Assert.True(details.IsVisible);
            string tooltip = Assert.IsType<string>(details.ToolTip);
            Assert.Contains(color, tooltip);
            Assert.Contains(protection, tooltip);
            var description = Descendants<TextBlock>(window).Single(block => block.Text.Contains(color));
            Assert.False(description.IsVisible);
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(description.IsVisible);
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(description.IsVisible);
            var visibleWarnings = Descendants<TextBlock>(window).Where(block => block.IsVisible &&
                AutomationProperties.GetName(block) == "截图限制提示");
            if (allBlack)
                Assert.Equal(blackFrame, Assert.Single(visibleWarnings).Text);
            else
                Assert.Empty(visibleWarnings);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Theory]
    [InlineData("矩形")]
    [InlineData("马赛克")]
    public Task ChangingToolsKeepsTheReadyPreviewAndDiscoverableHistoryControls(string annotationTool) => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        try
        {
            _ = window.RunAsync();
            await Ready(window);
            var undo = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "撤销");
            var redo = Descendants<Button>(window).Single(button => AutomationProperties.GetName(button) == "重做");
            Assert.Equal("撤销（Ctrl+Z）", undo.ToolTip);
            Assert.Equal("重做（Ctrl+Y）", redo.ToolTip);
            Assert.False(undo.IsEnabled);
            Assert.False(redo.IsEnabled);

            await NativeClick(window, annotationTool);
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 80, 65));
            await window.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var preview = Descendants<Image>(window).Single();
            var image = Assert.IsAssignableFrom<ImageSource>(preview.Source);
            int revision = window.Session.Revision;
            Assert.True(undo.IsEnabled);

            await AnnotationRenderThread.RasterSlot.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                foreach (string tool in new[] { "画笔", "文字", "选择/移动" })
                {
                    await NativeClick(window, tool);
                    Assert.Equal(revision, window.Session.Revision);
                    Assert.Same(image, preview.Source);
                    Assert.False(window.IsPreviewPending);
                }
            }
            finally { AnnotationRenderThread.RasterSlot.Release(); }

            await NativeClick(window, "撤销");
            Assert.True(redo.IsEnabled);
            await NativeClick(window, "重做");
            Assert.True(undo.IsEnabled);
            Assert.False(redo.IsEnabled);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task CommittingMarksKeepsUnchangedScreenPixelsWhileRasterWorkerIsBusy() => OnSta(async () =>
    {
        var window = new QuickEditWindow(InputSession(), NoOutputServices());
        var token = TestContext.Current.CancellationToken;
        try
        {
            _ = window.RunAsync(); await Ready(window);
            await NativeClick(window, "马赛克");
            var area = window.Session.Selection;
            var corner = new PixelPoint(area.X + 125, area.Y + 15);
            var own = new WindowInteropHelper(window).Handle;
            await WaitForOwnedScreenPixel(corner, 0xac6824, own);
            await AnnotationRenderThread.RasterSlot.WaitAsync(token);
            try
            {
                await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 65, 48));
                Assert.True(window.IsPreviewPending);
                await WaitForOwnedScreenPixel(new PixelPoint(area.X + 35, area.Y + 30), 0x4f4f2f, own);
                for (int frame = 0; frame < 4; frame++)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    G02TestSupport.DwmFlush();
                    nint dc = GetSurfaceScreenDC(0);
                    try { Assert.Equal(0xac6824u, GetSurfacePixel(dc, corner.X, corner.Y)); }
                    finally { ReleaseSurfaceScreenDC(0, dc); }
                }
            }
            finally { AnnotationRenderThread.RasterSlot.Release(); }
            await Ready(window);

            await AnnotationRenderThread.RasterSlot.WaitAsync(token);
            try
            {
                await NativeClick(window, "编号");
                var point = ImagePoint(window, 95, 25);
                await NativeDrag(window, point, point);
                Assert.Equal(AnnotationKind.Number, window.Session.Document.Items.Last().Kind);
                Assert.False(window.IsPreviewPending);
                Assert.True(window.PreviewReady.IsCompletedSuccessfully);
                await NativeClick(window, "荧光笔");
                await NativeDrag(window, ImagePoint(window, 20, 62), ImagePoint(window, 125, 62));
                Assert.Equal(AnnotationKind.Highlighter, window.Session.Document.Items.Last().Kind);
                Assert.False(window.IsPreviewPending);
                var pixels = PolishImagePixels(window, "highlight-committed");
                Assert.NotEqual(172, pixels[(62 * 150 + 50) * 4]);
                Assert.Equal(172, pixels[(30 * 150 + 35) * 4]);
            }
            finally { AnnotationRenderThread.RasterSlot.Release(); }
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task PendingPrivacyPreviewHidesOldPixelsAndOutputCanCancelBeforeTheRenderSlotIsFree() => OnSta(async () =>
    {
        int copies = 0;
        var window = new QuickEditWindow(InputSession(), new QuickEditServices
        {
            CopyAsync = (_, _) => { copies++; return Task.CompletedTask; },
            PinAsync = (_, _, _) => Task.CompletedTask,
            SaveAsync = (_, _) => Task.FromResult<string?>(null)
        });
        await AnnotationRenderThread.RasterSlot.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            var outcome = window.RunAsync(); await Ready(window);
            await NativeClick(window, "马赛克");
            await NativeDrag(window, ImagePoint(window, 10, 12), ImagePoint(window, 80, 65));
            Assert.True(window.IsPreviewPending);
            Assert.Null(Descendants<Image>(window).Single().Source);
            var opaque = Descendants<System.Windows.Shapes.Rectangle>(window)
                .Single(shape => shape.Fill is DrawingBrush);
            Assert.True(opaque.IsVisible); Assert.Equal(1, opaque.Opacity);
            var pixels = PolishImagePixels(window, "pending-local-mask");
            Assert.Equal(new byte[] { 79, 79, 47, 255 }, pixels.Skip((30 * 150 + 40) * 4).Take(4));
            Assert.Equal(new byte[] { 172, 104, 36, 255 }, pixels.Skip((30 * 150 + 120) * 4).Take(4));
            var pendingStatus = Descendants<TextBlock>(window).Single(block => AutomationProperties.GetName(block) == "预览生成状态");
            var elapsed = Stopwatch.StartNew();
            while (!pendingStatus.IsVisible && elapsed.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.True(pendingStatus.IsVisible);
            Assert.Contains("正在生成遮挡预览", pendingStatus.Text);
            Assert.Contains("复制 / 保存会等待完成", pendingStatus.Text);
            bool responsive = false;
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => responsive = true);
            Assert.True(responsive);
            Task stalePreview = window.PreviewReady;
            await NativeClick(window, "撤销");
            await stalePreview.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(window.IsPreviewPending);
            Assert.False(pendingStatus.IsVisible);
            Assert.NotNull(Descendants<Image>(window).Single().Source);
            await NativeClick(window, "复制");
            Assert.True(window.IsOutputPending);
            window.CancelSession();
            Assert.Equal(InlineEditOutcomeKind.Cancelled, (await outcome.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Kind);
            Assert.Equal(0, copies);
        }
        finally
        {
            AnnotationRenderThread.RasterSlot.Release();
            window.CancelSession();
            await window.CleanupTask;
        }
    });

    private static CaptureSession InputSession(int width = 150, int height = 80, CaptureFrame? source = null)
    {
        var pointer = new DisplayGeometryService().GetCursorPosition();
        source ??= BuildFrame();
        var origin = new PixelPoint(pointer.X - width / 2 - 20, pointer.Y - height / 2 - 30);
        var frame = new CaptureFrame(origin, source.Width, source.Height, source.Stride, source.Bgra32);
        return new CaptureSession(frame, new PixelRect(origin.X + 20, origin.Y + 30, width, height));
    }

    private static QuickEditServices NoOutputServices() => new()
    {
        CopyAsync = (_, _) => Task.CompletedTask,
        PinAsync = (_, _, _) => Task.CompletedTask,
        SaveAsync = (_, _) => Task.FromResult<string?>(null)
    };

    private static async Task Ready(QuickEditWindow window)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await window.PreviewReady.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        // Preview completion can remeasure the contextual toolbar; wait for that layout before targeting it.
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Activate(); window.UpdateLayout();
        await WaitForNativeTarget(window, () =>
        {
            var pointer = new DisplayGeometryService().GetCursorPosition();
            return window.PointFromScreen(new Point(pointer.X, pointer.Y));
        }, "initial physical cursor");
        var pointer = new DisplayGeometryService().GetCursorPosition();
        Assert.Equal(new WindowInteropHelper(window).Handle,
            G02TestSupport.WindowFromPoint(new G02TestSupport.NativePoint { X = pointer.X, Y = pointer.Y }));
    }

    private static Point ImagePoint(QuickEditWindow window, double x, double y) => new(
        (window.Session.Selection.X - window.WindowBounds.X + x) / window.Scale,
        (window.Session.Selection.Y - window.WindowBounds.Y + y) / window.Scale);

    private static async Task NativeClick(QuickEditWindow window, string name)
    {
        window.UpdateLayout();
        var button = Descendants<Button>(window).Single(item => AutomationProperties.GetName(item) == name);
        Assert.True(button.IsVisible, name);
        await NativeClickElement(window, button);
    }

    private static async Task NativeClickElement(QuickEditWindow window, FrameworkElement element)
    {
        var point = await WaitForNativeTarget(window, element);
        var button = element as Button;
        int clicks = 0;
        RoutedEventHandler clicked = (_, _) => clicks++;
        if (button is not null) button.Click += clicked;
        try
        {
            SendNativeMouse(window, 0x0200, point, 0);
            SendNativeMouse(window, 0x0201, point, 1);
            bool? pressed = button?.IsPressed;
            SendNativeMouse(window, 0x0202, point, 0);
            if (button is not null)
            {
                string report = $"NativeClick name={AutomationProperties.GetName(button)}; clicks={clicks}; pressedAfterDown={pressed}; pressedAfterUp={button.IsPressed}; mouseOver={button.IsMouseOver}; captured={button.IsMouseCaptured}; enabled={button.IsEnabled}";
                TestContext.Current.TestOutputHelper?.WriteLine(report);
                Assert.True(clicks == 1, report);
            }
        }
        finally
        {
            if (button is not null)
            {
                button.Click -= clicked;
                if (button.IsMouseCaptured) button.ReleaseMouseCapture();
            }
        }
        window.UpdateLayout();
    }

    private static Task<Point> WaitForNativeTarget(QuickEditWindow window, FrameworkElement element) =>
        WaitForNativeTarget(window, () => element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), window),
            $"control {AutomationProperties.GetName(element)}");

    private static async Task<Point> WaitForNativeTarget(QuickEditWindow window, Func<Point> currentPoint, string description)
    {
        nint own = new WindowInteropHelper(window).Handle;
        var elapsed = Stopwatch.StartNew();
        Point client = default;
        Point screen = default;
        nint target = 0;
        do
        {
            window.UpdateLayout();
            client = currentPoint();
            screen = window.PointToScreen(client);
            target = G02TestSupport.WindowFromPoint(new G02TestSupport.NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) });
            if (target == own) return client;
            // Layered-window hit testing uses the submitted alpha surface, not just WPF's
            // freshly measured visual tree. Wait for this exact target to reach the compositor.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            G02TestSupport.DwmFlush();
            await Task.Delay(15, TestContext.Current.CancellationToken);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(3) && window.IsVisible);
        SaveEvidence(window, "native-target-timeout.png");
        string report = $"Native target was not presented after {elapsed.ElapsedMilliseconds}ms: {description}; client={client}; screen={screen}; own={DescribeNativeWindow(own)}; target={DescribeNativeWindow(target)}; WPFhit={InputAncestors(window.InputHitTest(client) as DependencyObject)}; visible={window.IsVisible}; active={window.IsActive}; captured={window.IsMouseCaptured}; windowBounds={window.WindowBounds}; toolbarBounds={window.ToolbarBounds}.";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.Fail(report);
        return client;
    }

    private static string DescribeNativeWindow(nint handle)
    {
        var name = new StringBuilder(256);
        GetInlineClassName(handle, name, name.Capacity);
        G02TestSupport.GetWindowThreadProcessId(handle, out uint processId);
        string process;
        try { using var owner = Process.GetProcessById((int)processId); process = owner.ProcessName; }
        catch (ArgumentException) { process = "exited"; }
        return $"{handle:X}/{name}/pid={processId}/{process}/exStyle={GetInlineWindowStyle(handle, -20):X}";
    }

    private static Point FixtureImageCoordinates(QuickEditWindow window, Point point) => new(
        point.X * window.Scale + window.WindowBounds.X - window.Session.Selection.X,
        point.Y * window.Scale + window.WindowBounds.Y - window.Session.Selection.Y);

    private static async Task NativeDrag(QuickEditWindow window, Point from, Point to)
    {
        Point imageFrom = FixtureImageCoordinates(window, from), imageTo = FixtureImageCoordinates(window, to);
        Point start = await WaitForNativeTarget(window, () => ImagePoint(window, imageFrom.X, imageFrom.Y), $"image drag start {imageFrom}");
        try
        {
            SendNativeMouse(window, 0x0200, start, 0);
            SendNativeMouse(window, 0x0201, start, 1);
            Point end = ImagePoint(window, imageTo.X, imageTo.Y);
            SendNativeMouse(window, 0x0200, end, 1);
            // Range expansion can move the HWND on WM_MOUSEMOVE. The physical target
            // remains the same image coordinate, so recompute its client point for release.
            SendNativeMouse(window, 0x0202, ImagePoint(window, imageTo.X, imageTo.Y), 0);
        }
        finally { if (window.IsMouseCaptured) window.ReleaseMouseCapture(); }
    }

    private static async Task NativeMouse(QuickEditWindow window, uint message, Point point, int buttons)
    {
        if (message == 0x0201)
        {
            Point image = FixtureImageCoordinates(window, point);
            point = await WaitForNativeTarget(window, () => ImagePoint(window, image.X, image.Y), $"image mouse down {image}");
        }
        SendNativeMouse(window, message, point, buttons);
    }

    private static void SendNativeMouse(Window window, uint message, Point point, int buttons)
    {
        var source = (HwndSource)PresentationSource.FromVisual(window);
        Point device = source.CompositionTarget.TransformToDevice.Transform(point);
        int packed = ((int)Math.Round(device.X) & 0xffff) | ((int)Math.Round(device.Y) << 16);
        nint handle = new WindowInteropHelper(window).Handle;
        var savedKeys = new byte[256];
        Assert.True(G02TestSupport.GetKeyboardState(savedKeys));
        var sentKeys = (byte[])savedKeys.Clone();
        sentKeys[0x01] = (byte)((sentKeys[0x01] & 0x7f) | ((buttons & 1) != 0 ? 0x80 : 0));
        string? routed = null;
        MouseButtonEventHandler observe = (_, args) => routed = $"{args.RoutedEvent.Name}: pos={args.GetPosition(window)}; handled={args.Handled}; source={InputAncestors(args.OriginalSource as DependencyObject)}";
        if (message == 0x0201) window.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, observe, true);
        try
        {
            // WM_* lParam/wParam alone do not update GetKeyState. WPF ButtonBase checks the
            // thread's VK_LBUTTON state before capturing and pressing; keep the native state in sync.
            Assert.True(G02TestSupport.SetKeyboardState(sentKeys));
            string before = InputAncestors(window.InputHitTest(point) as DependencyObject);
            SendInlineMessage(handle, message, buttons, packed);
            if (message == 0x0201)
            {
                G02TestSupport.GetCursorPos(out var cursor);
                G02TestSupport.GetWindowRect(handle, out var nativeBounds);
                Point screen = window.PointToScreen(point);
                nint cursorWindow = G02TestSupport.WindowFromPoint(cursor);
                nint targetWindow = G02TestSupport.WindowFromPoint(new G02TestSupport.NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) });
                string report = $"NativeMouse hwnd={handle:X}; dip={point}; device={device}; screen={screen}; nativeBounds={nativeBounds.Left},{nativeBounds.Top},{nativeBounds.Right},{nativeBounds.Bottom}; transform={source.CompositionTarget.TransformToDevice}; " +
                    $"cursor={cursor.X},{cursor.Y}; cursorHwnd={cursorWindow:X}; targetHwnd={targetWindow:X}; beforeHit={before}; directlyOver={InputAncestors(Mouse.DirectlyOver as DependencyObject)}; routed={routed ?? "NONE"}";
                if (window is QuickEditWindow quick) report += $"; windowBounds={quick.WindowBounds}; toolbarBounds={quick.ToolbarBounds}; selection={quick.Session.Selection}; scale={quick.Scale}; pendingPreview={quick.IsPreviewPending}";
                TestContext.Current.TestOutputHelper?.WriteLine(report);
                Assert.True(routed is not null, report);
            }
        }
        finally
        {
            G02TestSupport.SetKeyboardState(savedKeys);
            if (message == 0x0201) window.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, observe);
        }
    }

    private static string InputAncestors(DependencyObject? element)
    {
        var names = new List<string>();
        for (; element is not null && names.Count < 12; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            string name = AutomationProperties.GetName(element);
            names.Add(element.GetType().Name + (string.IsNullOrEmpty(name) ? string.Empty : $"[{name}]"));
        }
        return names.Count == 0 ? "null" : string.Join(" > ", names);
    }

    private static void NativeKey(Window window, int key)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        SendInlineMessage(handle, 0x0100, key, 1);
        SendInlineMessage(handle, 0x0101, key, unchecked((int)0xC0000001));
    }

    private static async Task CleanupInlineFixturesAsync()
    {
        // Assertion failures must not leave capture, a layered window or its asynchronous
        // preview alive when the next desktop fixture starts on another STA thread.
        var dispatcher = Dispatcher.CurrentDispatcher;
        var windows = PresentationSource.CurrentSources.OfType<HwndSource>()
            .Where(source => source.Dispatcher == dispatcher).Select(source => source.RootVisual)
            .OfType<QuickEditWindow>().ToArray();
        foreach (var window in windows)
        {
            nint handle = new WindowInteropHelper(window).Handle;
            window.CancelSession();
            await window.CleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.False(G02TestSupport.IsWindow(handle));
        }
        if (Mouse.Captured is UIElement captured) captured.ReleaseMouseCapture();
        Keyboard.ClearFocus();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        G02TestSupport.DwmFlush();
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendInlineMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetInlineClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetInlineWindowStyle(nint window, int index);
}
