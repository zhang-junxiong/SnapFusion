using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

public sealed class ScrollCaptureDriverTests
{
    [Fact]
    public Task OwnWindowsRequireAnExplicitDiagnosticOverrideAndRegionMustStayInClient() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow();
        try
        {
            fixture.Show(); await Settle();
            Assert.Equal(ScrollCaptureErrorCode.OwnWindow, Assert.Throws<ScrollCaptureException>(() => ScrollTarget.Create(fixture.CaptureBounds)).Code);
            var target = ScrollTarget.Create(fixture.CaptureBounds, allowOwnProcess: true);
            Assert.Equal((uint)Environment.ProcessId, target.ProcessId);
            Assert.Equal(new WindowInteropHelper(fixture).Handle, target.Hwnd);
            Assert.True(target.ClientBounds.Contains(target.Bounds));
            var escaped = new PixelRect(target.ClientBounds.X - 4, target.Bounds.Y, target.Bounds.Width + 8, target.Bounds.Height);
            Assert.Equal(ScrollCaptureErrorCode.InvalidRegion, Assert.Throws<ScrollCaptureException>(() => ScrollTarget.Create(escaped, allowOwnProcess: true)).Code);
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task ManualCaptureReadsActualOwnPixelsAndNeverScrollsTheTarget() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow();
        try
        {
            fixture.Show(); await Settle();
            var driver = new ScrollCaptureDriver(); var target = ScrollTarget.Create(fixture.CaptureBounds, true);
            var frame = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
            Assert.Equal(target.Bounds, frame.Bounds); Assert.Equal(0, fixture.CurrentOffset);
            AssertColor(ScrollFixtureWindow.HeaderColor, frame.GetPixel(new PixelPoint(frame.Bounds.X + 8, frame.Bounds.Y + 8)));
            AssertColor(ScrollFixtureWindow.FooterColor, frame.GetPixel(new PixelPoint(frame.Bounds.X + 8, frame.Bounds.Bottom - 8)));
            fixture.ScrollTo(120); await Settle();
            var second = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
            Assert.Equal(120, fixture.CurrentOffset);
            Assert.NotEqual(frame.Bgra32, second.Bgra32);
            AssertColor(ScrollFixtureWindow.HeaderColor, second.GetPixel(new PixelPoint(second.Bounds.X + 8, second.Bounds.Y + 8)));
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task DeliveredWheelOutsideWpfMouseRouteReportsNoMovementAndManualCaptureCanContinue() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow();
        try
        {
            // A nonactivating window away from the real pointer deliberately exercises the
            // unsupported WPF route. Do not synthesize mouse moves, focus, or a wheel handler.
            nint handle = new WindowInteropHelper(fixture).EnsureHandle();
            PixelRect position = FixturePositionAwayFromCursor(ScrollNative.WindowBounds(handle).Width,
                ScrollNative.WindowBounds(handle).Height);
            Assert.True(SetWindowPos(handle, 0, position.X, position.Y, 0, 0, 0x0001 | 0x0004 | 0x0010));
            fixture.Show(); await Settle();
            var geometry = new DisplayGeometryService();
            Assert.False(ScrollNative.WindowBounds(handle).Contains(geometry.GetCursorPosition()));
            Assert.False(fixture.IsActive);
            var driver = new ScrollCaptureDriver(); var target = ScrollTarget.Create(fixture.ViewportBounds, true);
            var first = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
            await using var session = await ScrollWorkerSession.StartAsync(first, detectFixedBands: false,
                cancellationToken: TestContext.Current.CancellationToken);
            PixelPoint cursor = geometry.GetCursorPosition();
            nint foreground = GetForegroundWindow();
            var result = await driver.AutoStepAsync(target, -360, TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.Message);
            Assert.Equal(cursor, geometry.GetCursorPosition()); Assert.Equal(foreground, GetForegroundWindow());
            await Settle();
            Assert.Equal(0, fixture.CurrentOffset);
            var after = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
            Assert.Equal(first.Bgra32, after.Bgra32);
            var stationary = await session.AppendAsync(after, TestContext.Current.CancellationToken);
            Assert.False(stationary.Accepted); Assert.True(stationary.CanContinue);
            Assert.Equal(1, stationary.FrameCount); Assert.Equal(first.Height, stationary.Height);
            Assert.Contains("没有移动", stationary.Message); Assert.Contains("手动", stationary.Message);
            // Explicit own-fixture scrolling represents the user taking the manual fallback.
            fixture.ScrollTo(80); await Settle();
            Assert.Equal(80, fixture.CurrentOffset);
            var manual = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
            var continued = await session.AppendAsync(manual, TestContext.Current.CancellationToken);
            Assert.True(continued.Accepted, continued.Message); Assert.Equal(2, continued.FrameCount);
            Assert.True(continued.Height > first.Height);
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task DirectedWheelActuallyScrollsStandardNativeRichEditWithoutMovingCursorOrFocus() => OnSta(async () =>
    {
        using var fixture = new NativeRichEditFixture(FixturePositionAwayFromCursor(420, 380));
        await Settle();
        var geometry = new DisplayGeometryService();
        var driver = new ScrollCaptureDriver(); var target = ScrollTarget.Create(fixture.CaptureBounds, true);
        Assert.Equal(fixture.EditHandle, target.InputHwnd);
        Assert.Equal(0, fixture.FirstVisibleLine);
        PixelPoint scrollBefore = fixture.ScrollPosition;
        var first = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
        PixelPoint cursor = geometry.GetCursorPosition(); nint foreground = GetForegroundWindow();
        var result = await driver.AutoStepAsync(target, -360, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Message);
        Assert.Equal(cursor, geometry.GetCursorPosition()); Assert.Equal(foreground, GetForegroundWindow());
        await Settle();
        PixelPoint scrollAfter = fixture.ScrollPosition;
        // Rich Edit can move a few physical pixels without making another logical line
        // uppermost. Query its document pixel origin rather than a line index.
        string diagnostic = $"scrollBefore={scrollBefore}; scrollAfter={scrollAfter}; " + fixture.DescribeScrollState();
        Assert.True(scrollAfter.Y > scrollBefore.Y,
            "The system Rich Edit control received the wheel but did not scroll its own content. " + diagnostic);
        Assert.Equal(scrollBefore.X, scrollAfter.X);
        var after = await driver.CaptureAsync(target, TestContext.Current.CancellationToken);
        Assert.NotEqual(first.Bgra32, after.Bgra32);
        Assert.Equal(first.Bounds, after.Bounds);
        int changedPixels = 0;
        for (int y = 0; y < first.Height; y++)
            for (int x = 0; x < first.Width; x++)
            {
                int beforeIndex = y * first.Stride + x * 4, afterIndex = y * after.Stride + x * 4;
                if (!first.Bgra32.AsSpan(beforeIndex, 4).SequenceEqual(after.Bgra32.AsSpan(afterIndex, 4))) changedPixels++;
            }
        Assert.True(changedPixels > 0, "The document origin moved but captured content did not change. " + diagnostic);
        Assert.Equal(cursor, geometry.GetCursorPosition()); Assert.Equal(foreground, GetForegroundWindow());
        TestContext.Current.TestOutputHelper!.WriteLine($"Rich Edit actual scroll: changedPixels={changedPixels}; " + diagnostic);
    });

    [Fact]
    public Task MovingOrClosingTargetInvalidatesTheSession() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow();
        try
        {
            fixture.Show(); await Settle();
            var driver = new ScrollCaptureDriver(); var target = ScrollTarget.Create(fixture.CaptureBounds, true);
            fixture.Left += 20; await Settle();
            var moved = await Assert.ThrowsAsync<ScrollCaptureException>(() => driver.CaptureAsync(target, TestContext.Current.CancellationToken));
            Assert.Equal(ScrollCaptureErrorCode.TargetChanged, moved.Code);
            var step = await driver.AutoStepAsync(target, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(step.Success); Assert.Equal(ScrollCaptureErrorCode.TargetChanged, step.ErrorCode);
            fixture.Close();
            var closed = Assert.Throws<ScrollCaptureException>(() => driver.Validate(target));
            Assert.Equal(ScrollCaptureErrorCode.TargetUnavailable, closed.Code);
        }
        finally { fixture.Close(); }
    });

    [Fact]
    public Task AnotherOwnWindowCoveringTheSampledRegionIsRejected() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow(); Window? cover = null;
        try
        {
            fixture.Show(); await Settle();
            var target = ScrollTarget.Create(fixture.CaptureBounds, true);
            cover = new Window { Left = fixture.Left + 140, Top = fixture.Top + 130, Width = 140, Height = 120,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true,
                ShowActivated = false, ShowInTaskbar = false, Background = Brushes.Magenta };
            cover.Show(); await Settle();
            var error = await Assert.ThrowsAsync<ScrollCaptureException>(() => new ScrollCaptureDriver().CaptureAsync(target, TestContext.Current.CancellationToken));
            Assert.Equal(ScrollCaptureErrorCode.TargetCovered, error.Code);
        }
        finally { cover?.Close(); fixture.Close(); }
    });

    [Fact]
    public Task CancellationNeverSendsAWheelOrReturnsAnImage() => OnSta(async () =>
    {
        var fixture = new ScrollFixtureWindow(); using var cancellation = new CancellationTokenSource();
        try
        {
            fixture.Show(); await Settle();
            var target = ScrollTarget.Create(fixture.CaptureBounds, true); var driver = new ScrollCaptureDriver();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => driver.CaptureAsync(target, cancellation.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => driver.AutoStepAsync(target, cancellationToken: cancellation.Token));
            Assert.Equal(0, fixture.CurrentOffset);
        }
        finally { fixture.Close(); }
    });

    [Theory]
    [InlineData(-32768, -32768)]
    [InlineData(-1920, 1080)]
    [InlineData(32767, 32767)]
    public void WheelCoordinatesPreserveSignedPhysicalPixels(int x, int y)
    {
        uint encoded = unchecked((uint)ScrollCaptureDriver.EncodeWheelPoint(new PixelPoint(x, y)));
        Assert.Equal(x, (short)(encoded & 0xffff)); Assert.Equal(y, (short)(encoded >> 16));
    }

    [Fact]
    public void WheelCoordinatesOutsideSignedMessageRangeAreExplicitlyRejected()
    {
        var error = Assert.Throws<ScrollCaptureException>(() => ScrollCaptureDriver.EncodeWheelPoint(new PixelPoint(32768, 0)));
        Assert.Equal(ScrollCaptureErrorCode.WheelCoordinateLimit, error.Code);
    }

    private static void AssertColor(Color expected, SnapFusion.Core.Capture.PixelColor actual)
    { Assert.Equal(expected.R, actual.R); Assert.Equal(expected.G, actual.G); Assert.Equal(expected.B, actual.B); }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(100, TestContext.Current.CancellationToken);
    }

    private static PixelRect FixturePositionAwayFromCursor(int width, int height)
    {
        var geometry = new DisplayGeometryService(); PixelPoint cursor = geometry.GetCursorPosition();
        foreach (var display in geometry.GetDisplays())
        {
            PixelRect area = display.WorkingArea;
            if (area.Width < width + 16 || area.Height < height + 16) continue;
            foreach (int x in new[] { area.X + 8, area.Right - width - 8 })
                foreach (int y in new[] { area.Y + 8, area.Bottom - height - 8 })
                {
                    var rectangle = new PixelRect(x, y, width, height);
                    if (!rectangle.Contains(cursor)) return rectangle;
                }
        }
        throw new InvalidOperationException("The interactive desktop cannot fit this test fixture away from the existing pointer.");
    }

    /// <summary>Unmodified Windows Rich Edit window procedure; no wheel hook or scroll adapter.</summary>
    private sealed class NativeRichEditFixture : IDisposable
    {
        private nint module;
        private nint root;
        public nint EditHandle { get; private set; }
        public int FirstVisibleLine => checked((int)SendMessageW(EditHandle, 0x00CE, 0, 0));
        public PixelPoint ScrollPosition
        {
            get
            {
                var position = new NativePoint();
                // EM_GETSCROLLPOS returns the pixel coordinates of the virtual document origin.
                if (SendMessagePointW(EditHandle, 0x04DD, 0, ref position) != 1)
                    throw new InvalidOperationException("The system Rich Edit control did not return its scroll position.");
                return new PixelPoint(position.X, position.Y);
            }
        }
        internal string DescribeScrollState()
        {
            bool wheelRead = SystemParametersInfoW(0x0068, 0, out uint wheelLines, 0);
            var scroll = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 0x17 };
            bool hasScroll = GetScrollInfo(EditHandle, 1, ref scroll);
            return $"wheelRead={wheelRead}; wheelLines={wheelLines}; lineCount={SendMessageW(EditHandle, 0x00BA, 0, 0)}; " +
                $"textLength={SendMessageW(EditHandle, 0x000E, 0, 0)}; firstLine={FirstVisibleLine}; scrollRead={hasScroll}; " +
                $"scrollMin={scroll.Minimum}; scrollMax={scroll.Maximum}; page={scroll.Page}; position={scroll.Position}; " +
                $"ctrl={GetAsyncKeyState(0x11)}; shift={GetAsyncKeyState(0x10)}; alt={GetAsyncKeyState(0x12)}; " +
                $"focus={GetFocus() == EditHandle}; foregroundRoot={GetForegroundWindow() == root}; style=0x{GetWindowLongPtrW(EditHandle, -16):X}.";
        }
        public PixelRect CaptureBounds
        {
            get
            {
                PixelRect area = ScrollNative.ClientBounds(EditHandle);
                return PixelRect.FromEdges(area.X + 2, area.Y + 2, area.Right - 2, area.Bottom - 2);
            }
        }

        public NativeRichEditFixture(PixelRect bounds)
        {
            try
            {
                module = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "Msftedit.dll"));
                root = CreateWindowExW(0x08000000 | 0x00000080 | 0x00000008, "STATIC", "SnapFusion own native scroll fixture",
                    0x80000000 | 0x02000000, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0, 0, 0, 0);
                if (root == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                EditHandle = CreateWindowExW(0, "RICHEDIT50W", string.Empty,
                    0x40000000 | 0x10000000 | 0x00200000 | 0x0004 | 0x0040 | 0x0800,
                    8, 8, bounds.Width - 16, bounds.Height - 16, root, 0, 0, 0);
                if (EditHandle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                string text = string.Join("\r\n", Enumerable.Range(0, 240).Select(i => $"Own fixture line {i:D3} - local scroll evidence."));
                if (!SetWindowTextW(EditHandle, text)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                ShowWindow(root, 4); // SW_SHOWNOACTIVATE; no SetFocus/SetForegroundWindow calls.
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if (root != 0) { DestroyWindow(root); root = 0; EditHandle = 0; }
            if (module != 0) { NativeLibrary.Free(module); module = 0; }
        }
    }

    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run(); SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true, Name = "SnapFusion own scrolling fixture test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessagePointW(nint hwnd, uint message, nuint wParam, ref NativePoint point);
    [StructLayout(LayoutKind.Sequential)] private struct ScrollInfo
    { public uint Size, Mask; public int Minimum, Maximum; public uint Page; public int Position, TrackPosition; }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(nint hwnd, int bar, ref ScrollInfo info);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out uint value, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
}
