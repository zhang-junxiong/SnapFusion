using System.Windows;
using System.Windows.Controls;
using SnapFusion.Core.Geometry;
using SnapFusion.Capture.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class AsyncOutputTests
{
    [Theory]
    [InlineData(0x001A)]
    [InlineData(0x007E)]
    [InlineData(0x0232)]
    public Task OwnedWorkAreaNotificationAdjustsWindowWithoutChangingDocument(int message) => WithWindow(async (window, _) =>
    {
        window.SetImage(Fixture()); await LayoutIdle(); string before = window.Editor!.Document.ToJson();
        var geometry = new DisplayGeometryService(); nint handle = new WindowInteropHelper(window).Handle;
        var display = geometry.GetDisplays().Single(d => d.Handle == WorkAreaMonitor(handle, 2));
        double scale = geometry.GetDpiForWindow(handle) / 96d;
        window.Width = 4000; window.Height = 3000;
        WorkAreaMessage(handle, message, 0, 0); await LayoutIdle();
        Assert.InRange(window.Width, 1, display.WorkingArea.Width / scale);
        Assert.InRange(window.Height, 1, display.WorkingArea.Height / scale);
        Assert.Equal(before, window.Editor.Document.ToJson()); AssertFits(window);
    });

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")] private static extern nint WorkAreaMonitor(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint WorkAreaMessage(nint window, int message, nint wParam, nint lParam);

    [Theory]
    [InlineData(1920, 1032, 2, 960, 516)]
    [InlineData(1536, 1100, 2, 768, 550)]
    [InlineData(1366, 720, 2, 683, 360)]
    [InlineData(1920, 1040, 1.25, 1120, 820)]
    public Task WorkAreaUsesDpiForSizeAndAllowsAWindowBelowOldMinimum(int pixelsWide, int pixelsHigh, double scale, int expectedWidth, int expectedHeight) => Sta(() =>
    {
        // Synthetic monitor dimensions must not be constrained by the real monitor's HWND.
        var window = new Window { Width = 1120, Height = 820, MinWidth = 840, MinHeight = 600 };
        var sizing = new WindowWorkArea(window, error => throw error);
        sizing.Apply(new PixelRect(0, 0, pixelsWide, pixelsHigh), scale);
        Assert.Equal(expectedWidth, window.Width); Assert.Equal(expectedHeight, window.Height);
        Assert.Equal(Math.Min(840, pixelsWide / scale), window.MinWidth);
        Assert.Equal(Math.Min(600, pixelsHigh / scale), window.MinHeight);
        return Task.CompletedTask;
    });

    [Fact]
    public Task LargerWorkAreaPreservesUserSizeAndRestoresNormalMinimum() => WithWindow(async (window, _) =>
    {
        await LayoutIdle(); window.ApplyWorkAreaSize(new(0, 0, 1366, 720), 2);
        window.ApplyWorkAreaSize(new(0, 0, 2560, 1400), 1); await LayoutIdle();
        Assert.Equal(840, window.MinWidth); Assert.Equal(600, window.MinHeight);
        Assert.Equal(840, window.Width); Assert.Equal(600, window.Height);
        window.Width = 1000; window.Height = 700;
        window.ApplyWorkAreaSize(new(0, 0, 2560, 1400), 1); await LayoutIdle();
        Assert.Equal(1000, window.Width); Assert.Equal(700, window.Height);
    });

    [Fact]
    public Task WorkAreaRepositionsOwnedWindowInsideAvailableBounds() => WithWindow(async (window, _) =>
    {
        await LayoutIdle(); window.Left = 2200; window.Top = 1200;
        nint handle = new WindowInteropHelper(window).Handle;
        double scale = new DisplayGeometryService().GetDpiForWindow(handle) / 96d;
        var area = new PixelRect(100, 80, 960, 516);
        window.ApplyWorkAreaSize(area, scale); await LayoutIdle();
        Assert.True(WorkAreaBounds(handle, out var actual));
        Assert.Equal(area.X, actual.Left); Assert.Equal(area.Y, actual.Top);
        Assert.Equal(area.Right, actual.Right); Assert.Equal(area.Bottom, actual.Bottom);
        Assert.Equal(960 / scale, window.ActualWidth); Assert.Equal(516 / scale, window.ActualHeight);
    });

    [StructLayout(LayoutKind.Sequential)] private struct WorkAreaRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool WorkAreaBounds(nint window, out WorkAreaRect bounds);

    [Theory]
    [InlineData(960, 516, 120)]
    [InlineData(768, 550, 120)]
    [InlineData(683, 360, 64)]
    public Task CompactWorkbenchPreservesCanvasAndEditableConsent(int width, int height, int minimumCanvas) => WithWindow(async (window, _) =>
    {
        window.SetImage(LayoutImage(640, 360));
        // Exercise layout independently of the machine's physical display settings.
        window.MinWidth = 0; window.MinHeight = 0; window.Width = width; window.Height = height;
        await LayoutIdle(); Assert.InRange(window.ActualWidth, 1, width + 1); Assert.InRange(window.ActualHeight, 1, height + 1);
        Assert.InRange(LayoutViewport(window).ActualHeight, minimumCanvas, height); AssertFits(window);
        AssertVisibleWithin(EditableChoice(window), (FrameworkElement)window.Content);
        foreach (string label in new[] { "区域 / 窗口截图", "复制  Ctrl+C", "保存…  Ctrl+S", "贴出当前图", "取消当前操作  Esc" })
        {
            var button = Buttons(window).Single(b => Equals(b.Content, label)); button.BringIntoView(); await LayoutIdle();
            AssertVisibleWithin(button, (FrameworkElement)window.Content);
        }
        var more = LayoutChildren<Expander>(window).Single(e => e.Header is string text && text.StartsWith("截图选项"));
        more.IsExpanded = true; await LayoutIdle();
        Assert.InRange(LayoutViewport(window).ActualHeight, minimumCanvas, height);
        foreach (string label in new[] { "当前屏幕", "长截图…", "录制恢复…" })
        {
            if (label.StartsWith("录制")) { window.NavigateTo(SnapFusion.App.WorkbenchPage.Recording); await LayoutIdle(); }
            var button = Buttons(window).Single(b => Equals(b.Content, label)); button.BringIntoView(); await LayoutIdle();
            AssertVisibleWithin(button, (FrameworkElement)window.Content);
            window.NavigateTo(SnapFusion.App.WorkbenchPage.Home); await LayoutIdle();
        }
        AssertVisibleWithin(EditableChoice(window), (FrameworkElement)window.Content);
    });
}
