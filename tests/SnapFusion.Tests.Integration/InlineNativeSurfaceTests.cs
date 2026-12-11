using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public Task OrdinaryQuickSurfacePresentsFrozenPixelsAndOwnsAdjacentGapAndToolbarCorners() => OnSta(async () =>
    {
        var scene = NewNativeSurfaceBackdrop();
        var session = NativeSurfaceSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        using var pointer = new NativeSurfacePointer();
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint own = new WindowInteropHelper(window).Handle, behind = new WindowInteropHelper(scene).Handle;
            await pointer.MoveAsync(new(session.OutputBounds.X + 50, session.OutputBounds.Y + 30), own);
            var roi = session.Selection; var bar = window.ToolbarBounds;
            Assert.True(bar.Y > roi.Bottom || bar.Bottom < roi.Y, "The fixture must expose a genuine toolbar gap.");
            // The middle resize handle extends into the gap. Sample the bridge itself.
            int x = Math.Clamp(roi.X + roi.Width / 4, bar.X + 20, bar.Right - 20);
            var gap = new PixelPoint(x, bar.Y > roi.Bottom ? (roi.Bottom + bar.Y) / 2 : (bar.Bottom + roi.Y) / 2);
            var corner = new PixelPoint(bar.X + 1, bar.Y + 1);
            var image = new PixelPoint(roi.X + roi.Width / 2, roi.Y + roi.Height / 2);
            Assert.Equal(own, NativeSurfaceAt(gap));
            Assert.Equal(own, NativeSurfaceAt(corner));
            Assert.Equal(own, NativeSurfaceAt(image));
            await WaitForOwnedScreenPixel(gap, 0x002F2826, own);
            await WaitForOwnedScreenPixel(corner, 0x002F2826, own);
            await WaitForOwnedScreenPixel(image, 0x00AC6824, own);
            Assert.Equal(behind, NativeSurfaceAt(new(roi.Right + 30, roi.Y + 10)));

            // Range handles and the short bridge are owned; unrelated desktop
            // outside the selection and toolbar remains outside this HWND.
            await NativeClick(window, "调整范围");
            bar = window.ToolbarBounds;
            int handleOffset = Math.Max(2, (int)Math.Round(window.Scale * 2));
            var handle = new PixelPoint(roi.X + roi.Width / 2, bar.Y > roi.Bottom ? roi.Bottom + handleOffset : roi.Y - handleOffset);
            Assert.Equal(own, NativeSurfaceAt(handle));
            // The outer pixels include the antialiased teal stroke. Sample the white center.
            var handleCenter = new PixelPoint(handle.X, bar.Y > roi.Bottom ? roi.Bottom : roi.Y);
            await WaitForOwnedScreenPixel(handleCenter, 0x00FFFFFF, own);
            Assert.Equal(own, NativeSurfaceAt(new(bar.X + 1, bar.Y + 1)));
            await NativeClick(window, "文字");
            Assert.Contains("文字工具", window.StatusText);
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }
    });

    [Fact]
    public Task OrdinaryQuickRangeExpansionShowsOnlyFrozenPixelsBeforeAndAfterRelease() => OnSta(async () =>
    {
        var scene = NewNativeSurfaceBackdrop();
        var session = NativeSurfaceSession();
        var original = session.Selection;
        var window = new QuickEditWindow(session, NoOutputServices());
        using var pointer = new NativeSurfacePointer();
        int moves = 0;
        window.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler((_, args) =>
        {
            if (++moves <= 12) ReportState($"move {moves}: local={args.GetPosition(window)}");
        }), true);
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await pointer.MoveAsync(new(original.X + 50, original.Y + 30), new WindowInteropHelper(window).Handle);
            await NativeClick(window, "调整范围");
            var target = new PixelPoint(original.X - 20, original.Y - 30);
            await NativeMouse(window, 0x0201, ImagePoint(window, 1, 1), 1);
            await NativeMouse(window, 0x0200, Local(target), 1);
            // A captured native window receives real queued WM_MOUSEMOVE after its
            // geometry changes. Keep the physical cursor at this already-owned
            // drag target while awaiting presentation, just as an actual drag does.
            await pointer.MoveAsync(target, new WindowInteropHelper(window).Handle);
            Assert.True(window.IsMouseCaptured);
            Assert.Equal(original, session.Selection);
            ReportState("after controlled expansion");
            // The toolbar can be directly above the image near the bottom of a monitor.
            var newlyExposed = new PixelPoint(original.X - 12, original.Y + 15);
            nint own = new WindowInteropHelper(window).Handle;
            try { await WaitForOwnedScreenPixel(newlyExposed, 0x00AC6824, own); } // Frozen source before release, never the live magenta desktop.
            catch { ReportState("pending pixel failure"); throw; }
            await NativeMouse(window, 0x0202, Local(target), 0);
            await window.PreviewReady;
            Assert.Equal(new PixelRect(target.X, target.Y, original.Width + 20, original.Height + 30), session.OutputBounds);
            await WaitForOwnedScreenPixel(newlyExposed, 0x00AC6824, own);
            session.Document.Undo();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PreviewReady;
            Assert.Equal(original, session.OutputBounds);
            Assert.False(session.Document.CanUndo);
            var released = new PixelPoint(original.X - 15, original.Y + 20);
            await WaitForOwnedScreenPixel(released, 0x00FF00FF, new WindowInteropHelper(scene).Handle);

            Point Local(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
                (point.Y - window.WindowBounds.Y) / window.Scale);
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }

        void ReportState(string stage)
        {
            G02TestSupport.GetCursorPos(out var cursor);
            var extension = Descendants<FrozenRangePreview>(window).SingleOrDefault();
            var toolbar = Descendants<Border>(window).FirstOrDefault(border => border.CornerRadius.TopLeft == 10);
            string actualToolbar = toolbar is { IsVisible: true } ? $"{toolbar.PointToScreen(new())}/{toolbar.ActualWidth},{toolbar.ActualHeight}" : "not visible";
            TestContext.Current.TestOutputHelper?.WriteLine($"NativeSurface {stage}; cursor={cursor.X},{cursor.Y}; window={window.WindowBounds}; toolbar={window.ToolbarBounds}; actualToolbar={actualToolbar}; extension={extension?.Visibility}/{extension?.RenderSize}; captured={window.IsMouseCaptured}");
        }
    });

    [Fact]
    public Task MovingOutputRevealsTheDesktopAtEachVacatedPosition() => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        var source = BuildCoordinateFrame();
        var frame = new CaptureFrame(new(work.X + (work.Width - source.Width) / 2,
            work.Y + (work.Height - source.Height) / 2), source.Width, source.Height, source.Stride, source.Bgra32);
        var initial = new PixelRect(frame.Origin.X + 70, frame.Origin.Y + 20, 100, 60);
        var scene = NewNativeSurfaceBackdrop();
        var window = new QuickEditWindow(new CaptureSession(frame, initial), NoOutputServices());
        using var pointer = new NativeSurfacePointer();
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint own = new WindowInteropHelper(window).Handle, behind = new WindowInteropHelper(scene).Handle;
            for (int step = 1; step <= 2; step++)
            {
                var previous = window.Session.OutputBounds;
                var expected = new PixelRect(initial.X - 30 * step, initial.Y, initial.Width, initial.Height);
                var start = new PixelPoint(previous.X + 50, previous.Y + 30);
                var end = new PixelPoint(start.X - 30, start.Y);
                var vacated = new PixelPoint(previous.Right - 12, previous.Y + 18);
                var exposed = new PixelPoint(expected.X + 15, expected.Y + 18);
                var color = frame.GetPixel(exposed);
                await pointer.MoveAsync(start, own);
                await NativeMouse(window, 0x0201, Client(start), 1);
                Assert.True(window.IsMouseCaptured);
                await pointer.MoveAsync(end, own);
                await NativeMouse(window, 0x0200, Client(end), 1);
                await WaitForOwnedScreenPixel(vacated, 0x00FF00FF, behind);
                await WaitForOwnedScreenPixel(exposed, (uint)(color.R | color.G << 8 | color.B << 16), own);
                await NativeMouse(window, 0x0202, Client(end), 0);
                await window.PreviewReady;
                Assert.Equal(expected, window.Session.OutputBounds);
                await WaitForOwnedScreenPixel(vacated, 0x00FF00FF, behind);
                AssertFrozenRangeExport(window, expected);
            }
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }

        Point Client(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
            (point.Y - window.WindowBounds.Y) / window.Scale);
    });

    [Fact]
    public Task ContinuousRangeDragPresentsFrozenEdgesWithoutWhiteTrails() => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        int width = Math.Min(960, work.Width - 64), height = Math.Min(480, work.Height - 64);
        var origin = new PixelPoint(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2);
        var pixels = new byte[width * height * 4];
        MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(0xff2468acu);
        var frame = new CaptureFrame(origin, width, height, width * 4, pixels);
        var initial = new PixelRect(origin.X + 48, origin.Y + 48, width - 256, height / 2);
        var scene = NewNativeSurfaceBackdrop();
        var window = new QuickEditWindow(new CaptureSession(frame, initial), NoOutputServices());
        if (!window.AllowsTransparency) window.Background = Brushes.White;
        using var pointer = new NativeSurfacePointer();
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint own = new WindowInteropHelper(window).Handle;
            var bridge = window.InputBridgeBounds;
            Assert.False(bridge.IsEmpty);
            var gap = new PixelPoint(Math.Min(bridge.Right, initial.Right) - 28, bridge.Y + bridge.Height / 2);
            var bridgeVisual = Assert.IsType<System.Windows.Shapes.Rectangle>(window.InputHitTest(Client(gap)));
            bridgeVisual.Fill = Brushes.White;
            await WaitForOwnedScreenPixel(gap, 0x00ffffff, own);
            var start = new PixelPoint(initial.X + initial.Width / 2, initial.Y + initial.Height / 2);
            int row = initial.Y + initial.Height / 4;
            var strip = new PixelRect(initial.X - 8, row, initial.Width + 144, 1);
            await WaitForOwnedScreenPixel(new(start.X, row), 0x00ac6824, own);
            await pointer.MoveAsync(start, own);
            await NativeMouse(window, 0x0201, Client(start), 1);
            Assert.True(window.IsMouseCaptured);
            int placements = window.NativePlacementCount;
            var provider = new GdiCaptureProvider();
            var sendMs = new List<double>();
            var edgeErrors = new List<int>();
            var gapColors = new List<uint>();
            int coveredGapSamples = 0, whiteSamples = 0;
            var trajectory = Stopwatch.StartNew();
            for (int move = 1; move <= 32; move++)
            {
                // Replay the same physical trajectory on slower and faster implementations.
                var remaining = TimeSpan.FromMilliseconds(16 * move) - trajectory.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, TestContext.Current.CancellationToken);
                int dx = 4 * move;
                var point = new PixelPoint(start.X + dx, start.Y);
                await pointer.MoveAsync(point, own);
                long began = Stopwatch.GetTimestamp();
                SendNativeMouse(window, 0x0200, Client(point), 1);
                sendMs.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
                if (move % 2 != 0) continue;
                // One observation per pair of inputs, while the button is down; never wait
                // for the expected edge to arrive. Exclude handles, toolbar and pointer.
                await Dispatcher.Yield(DispatcherPriority.Background);
                var scan = await provider.CaptureAsync(new CaptureRequest(strip), TestContext.Current.CancellationToken);
                int lastFrozen = -1;
                for (int x = 0; x < scan.Width; x++)
                {
                    int b = 4 * x;
                    if (scan.Bgra32[b] == 0xac && scan.Bgra32[b + 1] == 0x68 && scan.Bgra32[b + 2] == 0x24)
                        lastFrozen = x;
                    if (scan.Bgra32[b] >= 250 && scan.Bgra32[b + 1] >= 250 && scan.Bgra32[b + 2] >= 250)
                        whiteSamples++;
                }
                edgeErrors.Add(initial.Right + dx - 1 - (strip.X + lastFrozen));
                if (NativeSurfaceAt(gap) == own) coveredGapSamples++;
                nint dc = GetSurfaceScreenDC(0);
                Assert.NotEqual(0, dc);
                try { gapColors.Add(GetSurfacePixel(dc, gap.X, gap.Y)); }
                finally { ReleaseSurfaceScreenDC(0, dc); }
            }
            int duringDrag = window.NativePlacementCount - placements;
            var metrics = new { moves = sendMs.Count, sendMs, placements = duringDrag, whiteSamples, coveredGapSamples,
                gapColorRefs = gapColors, rightEdgeLagPixels = edgeErrors };
            string report = System.Text.Json.JsonSerializer.Serialize(metrics);
            TestContext.Current.TestOutputHelper?.WriteLine(report);
            string? evidence = Environment.GetEnvironmentVariable("SNAPFUSION_DRAG_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(evidence))
                await System.IO.File.WriteAllTextAsync(evidence, report, TestContext.Current.CancellationToken);
            var end = new PixelPoint(start.X + 128, start.Y);
            await NativeMouse(window, 0x0202, Client(end), 0);
            await window.PreviewReady;
            Assert.Equal(new PixelRect(initial.X + 128, initial.Y, initial.Width, initial.Height), window.Session.OutputBounds);
            Assert.Equal(0, coveredGapSamples);
            Assert.Equal(0x00ff00ffu, gapColors[^1]);
            Assert.Equal(0, whiteSamples);
            Assert.InRange(duringDrag, 0, 1);
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }

        Point Client(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
            (point.Y - window.WindowBounds.Y) / window.Scale);
    });

    [Fact]
    public Task LargeRangeDragReversesAcrossViewportsAndRestoresDesktop() => OnSta(async () =>
    {
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        int width = Math.Min(960, work.Width - 16), height = Math.Min(320, work.Height - 16);
        var origin = new PixelPoint(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2);
        // Flat, contrasting 32-pixel stripes expose a stale bitmap after the window changes origin.
        var data = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            data[4 * i] = (byte)(i % width / 32 % 2 == 0 ? 42 : 138);
            data[4 * i + 1] = 96;
            data[4 * i + 2] = 40;
            data[4 * i + 3] = 255;
        }
        var frame = new CaptureFrame(origin, width, height, width * 4, data);
        var initial = new PixelRect(origin.X + 48, origin.Y + 64, 160, 96);
        var scene = NewNativeSurfaceBackdrop();
        var window = new QuickEditWindow(new CaptureSession(frame, initial), NoOutputServices());
        if (!window.AllowsTransparency) window.Background = Brushes.White;
        using var pointer = new NativeSurfacePointer();
        try
        {
            _ = window.RunAsync();
            await window.PreviewReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            nint own = new WindowInteropHelper(window).Handle, behind = new WindowInteropHelper(scene).Handle;
            var start = new PixelPoint(initial.X + 80, initial.Y + 48);
            int row = initial.Y + 24;
            var strip = new PixelRect(initial.X - 4, row, initial.Width + 336 + 8, 1);
            var provider = new GdiCaptureProvider();
            await pointer.MoveAsync(start, own);
            await NativeMouse(window, 0x0201, Client(start), 1);
            for (int move = 1; move <= 28; move++)
            {
                int dx = 24 * Math.Min(move, 28 - move);
                var point = new PixelPoint(start.X + dx, start.Y);
                await pointer.MoveAsync(point, own);
                SendNativeMouse(window, 0x0200, Client(point), 1);
                Assert.True(window.IsMouseCaptured);
                await Dispatcher.Yield(DispatcherPriority.Background);
                var scan = await provider.CaptureAsync(new CaptureRequest(strip), TestContext.Current.CancellationToken);
                for (int x = 0; x < scan.Width; x++)
                {
                    int b = x * 4;
                    Assert.False(scan.Bgra32[b] >= 250 && scan.Bgra32[b + 1] >= 250 && scan.Bgra32[b + 2] >= 250,
                        $"White pixel at screen ({strip.X + x}, {row}), move {move}, offset {dx}.");
                }
                if (move == 14)
                {
                    await CheckPixels(dx, initial.X + 30);
                }
                if (move == 28)
                {
                    await CheckPixels(dx, initial.X + 336 + 30);
                }
            }
            await NativeMouse(window, 0x0202, Client(start), 0);
            await window.PreviewReady;
            Assert.Equal(initial, window.Session.OutputBounds);
            await CheckPixels(0, initial.X + 336 + 30);

            async Task CheckPixels(int dx, int vacatedX)
            {
                foreach (int x in new[] { initial.X + dx + 4, initial.Right + dx - 5 })
                {
                    var point = new PixelPoint(x, row);
                    var color = frame.GetPixel(point);
                    await WaitForOwnedScreenPixel(point, (uint)(color.R | color.G << 8 | color.B << 16), own);
                }
                await WaitForOwnedScreenPixel(new(vacatedX, row), 0x00ff00ff, behind);
            }
        }
        finally { window.CancelSession(); await window.CleanupTask; scene.Close(); }

        Point Client(PixelPoint point) => new((point.X - window.WindowBounds.X) / window.Scale,
            (point.Y - window.WindowBounds.Y) / window.Scale);
    });

    [Fact]
    public Task FailedInitialSurfaceCreationClosesItsHwndAndSession() => OnSta(async () =>
    {
        var session = InputSession();
        var window = new QuickEditWindow(session, NoOutputServices());
        nint created = 0;
        window.SourceInitialized += (_, _) =>
        {
            created = new WindowInteropHelper(window).Handle;
            throw new InvalidOperationException("owned native initialization failure");
        };
        var error = Assert.Throws<InvalidOperationException>(() => { _ = window.RunAsync(TestContext.Current.CancellationToken); });
        Assert.Equal("owned native initialization failure", error.Message);
        await window.CleanupTask;
        Assert.NotEqual(0, created);
        Assert.False(G02TestSupport.IsWindow(created));
        Assert.False(window.IsVisible);
        Assert.Equal(CaptureSessionState.Closed, session.State);
    });

    private static CaptureSession NativeSurfaceSession()
    {
        // Real pointer moves must stay on the display, regardless of the preceding test's cursor position.
        var work = new DisplayGeometryService().GetDisplays().First(display => display.IsPrimary).WorkingArea;
        var source = BuildFrame();
        var origin = new PixelPoint(work.X + (work.Width - source.Width) / 2, work.Y + (work.Height - source.Height) / 2);
        var frame = new CaptureFrame(origin, source.Width, source.Height, source.Stride, source.Bgra32);
        return new CaptureSession(frame, new PixelRect(origin.X + 20, origin.Y + 30, 100, 60));
    }

    private static Window NewNativeSurfaceBackdrop()
    {
        var bounds = new DisplayGeometryService().GetVirtualBounds();
        var scene = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.Magenta };
        scene.Show();
        Assert.True(G02TestSupport.SetWindowPos(new WindowInteropHelper(scene).Handle, new nint(-1),
            bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010));
        return scene;
    }

    private static nint NativeSurfaceAt(PixelPoint point) => GetSurfaceRoot(G02TestSupport.WindowFromPoint(
        new G02TestSupport.NativePoint { X = point.X, Y = point.Y }), 2); // GA_ROOT includes owned native child adorners.

    private sealed class NativeSurfacePointer : IDisposable
    {
        private readonly PixelPoint original = Read();
        private PixelPoint? last;
        public async Task MoveAsync(PixelPoint target, nint owner)
        {
            PixelPoint previous = last ?? original;
            if (Read() != previous) throw new InvalidOperationException("User moved the pointer; owned native drag stopped.");
            Assert.True(NativeSurfaceAt(target) == owner || GetSurfaceCapture() == owner,
                "The editor must own the target or hold mouse capture during a drag.");
            if (target == previous) return;
            Assert.True(SetSurfaceCursorPos(target.X, target.Y));
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                PixelPoint current = Read();
                if (current == target)
                {
                    last = target;
                    Assert.True(NativeSurfaceAt(target) == owner || GetSurfaceCapture() == owner);
                    return;
                }
                if (current != previous) throw new InvalidOperationException("User moved the pointer during the owned drag.");
                Assert.True(elapsed.Elapsed < TimeSpan.FromMilliseconds(500), "The owned pointer move was not observed.");
                await Dispatcher.Yield(DispatcherPriority.Input);
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        }
        public void Dispose()
        {
            // Do not overwrite a user's intervening mouse movement.
            if (last is { } expected && Read() == expected) SetSurfaceCursorPos(original.X, original.Y);
        }
        private static PixelPoint Read()
        {
            Assert.True(G02TestSupport.GetCursorPos(out var current));
            return new(current.X, current.Y);
        }
    }

    private static async Task WaitForOwnedScreenPixel(PixelPoint point, uint expected, nint owner)
    {
        var elapsed = Stopwatch.StartNew();
        uint actual;
        nint actualOwner;
        do
        {
            actualOwner = NativeSurfaceAt(point);
            nint dc = GetSurfaceScreenDC(0);
            Assert.NotEqual(0, dc);
            try { actual = GetSurfacePixel(dc, point.X, point.Y); }
            finally { ReleaseSurfaceScreenDC(0, dc); }
            if (actualOwner == owner && actual == expected) return;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            G02TestSupport.DwmFlush();
            await Task.Delay(1, TestContext.Current.CancellationToken);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Fail($"Owned pixel {point} expected owner {owner:X}/COLORREF {expected:X6}, got {actualOwner:X}/{actual:X8} after {elapsed.ElapsedMilliseconds} ms.");
    }

    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern nint GetSurfaceScreenDC(nint window);
    [DllImport("user32.dll", EntryPoint = "GetCapture")] private static extern nint GetSurfaceCapture();
    [DllImport("user32.dll", EntryPoint = "GetAncestor")] private static extern nint GetSurfaceRoot(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int ReleaseSurfaceScreenDC(nint window, nint dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint GetSurfacePixel(nint dc, int x, int y);
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSurfaceCursorPos(int x, int y);
}
