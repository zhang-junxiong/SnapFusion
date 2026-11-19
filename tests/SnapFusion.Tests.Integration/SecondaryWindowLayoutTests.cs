using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using SnapFusion.Capture.Windows;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.History;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task ChildImageInitialDpiEventDoesNotResizeWindow() => OnSta(async () =>
    {
        var content = new Grid();
        var window = new Window { Content = content, Width = 960, Height = 650, MinWidth = 800, MinHeight = 530, ShowActivated = false };
        var sizing = new WindowWorkArea(window, error => throw error);
        int childEvents = 0;
        window.DpiChanged += (_, args) => { if (args.OriginalSource is Image) childEvents++; };
        try
        {
            window.Show(); await SecondaryIdle();
            sizing.Apply(new(0, 0, 683, 360), 1);
            content.Children.Add(new Image { Source = Fixture(64, 48) });
            await SecondaryIdle();
            Assert.True(childEvents > 0);
            Assert.Equal(683, window.Width); Assert.Equal(360, window.Height);
            Assert.Equal(683, window.MinWidth); Assert.Equal(360, window.MinHeight);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("history", 900, 640)]
    [InlineData("settings", 620, 480)]
    [InlineData("pins", 800, 530)]
    public Task SecondaryWindowsUseWorkAreaAndRestoreTheirOwnMinimum(string kind, int minimumWidth, int minimumHeight) => WithSecondary(kind, async window =>
    {
        var sizing = SecondarySizing(window); window.Width = 2000; window.Height = 2000;
        sizing.Apply(new(0, 0, 1366, 720), 2);
        await SecondaryIdle();
        Assert.Equal(683, window.Width); Assert.Equal(360, window.Height);
        Assert.Equal(Math.Min(minimumWidth, 683), window.MinWidth); Assert.Equal(360, window.MinHeight);
        sizing.Apply(new(0, 0, 2560, 1400), 1);
        await SecondaryIdle();
        Assert.Equal(minimumWidth, window.MinWidth); Assert.Equal(minimumHeight, window.MinHeight);
    }, show: false);

    [Theory]
    [InlineData("history")]
    [InlineData("settings")]
    [InlineData("pins")]
    public Task SecondaryWindowProcessesWorkAreaNotificationAndDropsQueuedWorkOnClose(string kind) => WithSecondary(kind, async window =>
    {
        object content = window.Content; nint handle = new WindowInteropHelper(window).Handle;
        var geometry = new DisplayGeometryService(); var display = geometry.GetDisplays().Single(d => d.Handle == SecondaryMonitor(handle, 2));
        double scale = geometry.GetDpiForWindow(handle) / 96d;
        double minimumWidth = window.MinWidth, minimumHeight = window.MinHeight;
        SecondarySizing(window).Apply(new(0, 0, 1366, 720), 2);
        Assert.Equal(360, window.MinHeight);
        window.Width = 4000; window.Height = 3000;
        SecondaryMessage(handle, 0x001A, 0, 0); await SecondaryIdle();
        Assert.InRange(window.Width, 1, display.WorkingArea.Width / scale);
        Assert.InRange(window.Height, 1, display.WorkingArea.Height / scale); Assert.Same(content, window.Content);
        Assert.Equal(minimumWidth, window.MinWidth); Assert.Equal(minimumHeight, window.MinHeight);
        SecondaryMessage(handle, 0x001A, 0, 0); window.Close(); await SecondaryIdle(); Assert.False(window.IsVisible);
    });

    private static WindowWorkArea SecondarySizing(Window window) => window switch
    { HistoryWindow history => history.WorkAreaSizing, PinManagementWindow pins => pins.WorkAreaSizing, SettingsWindow settings => settings.WorkAreaSizing, _ => throw new ArgumentException() };
    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")] private static extern nint SecondaryMonitor(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SecondaryMessage(nint window, int message, nint wParam, nint lParam);

    [Theory]
    [InlineData("history", 960, 516)]
    [InlineData("history", 683, 360)]
    [InlineData("settings", 960, 516)]
    [InlineData("settings", 683, 360)]
    [InlineData("pins", 960, 516)]
    [InlineData("pins", 683, 360)]
    public Task SecondaryWindowKeepsContentAndCommandsReachable(string kind, int width, int height) => WithSecondary(kind, async window =>
    {
        window.MinWidth = 0; window.MinHeight = 0; window.Width = width; window.Height = height; await SecondaryIdle();
        FrameworkElement body = kind switch
        {
            "history" => Descendants<ListBox>(window).Single(),
            "pins" => Descendants<DataGrid>(window).Single(),
            _ => Descendants<TabControl>(window).Single()
        };
        Assert.InRange(body.ActualHeight, 80, height);
        if (kind == "history")
        {
            var frame = (Border)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(Field<Image>((HistoryWindow)window, "preview")));
            Assert.InRange(frame.ActualWidth, 160, width);
            Assert.InRange(frame.ActualHeight, 80, height);
            AssertSecondaryVisible(frame, window);
        }
        string[] labels = kind switch
        {
            "history" => ["搜索", "刷新", "打开编辑", "保存标签", "永久删除内部副本"],
            "pins" => ["设置分组", "锁定", "关闭所选…", "保存所选布局…", "应用布局", "删除布局…"],
            _ => ["保存设置", "取消"]
        };
        foreach (string label in labels)
        {
            var button = Descendants<Button>(window).Single(b => Equals(b.Content, label));
            button.BringIntoView(); await SecondaryIdle(); AssertSecondaryVisible(button, window);
        }
    });

    [Fact]
    public Task SettingsLongFailureKeepsInputsAndRetryVisible() => OnSta(async () =>
    {
        string failure = string.Join('\n', Enumerable.Repeat("配置保存未完成，请检查本地存储后重试。", 30));
        var window = new SettingsWindow(new AppSettings(), _ => Task.FromResult<string?>(failure))
        { ShowActivated = false, MinHeight = 0, Width = 683, Height = 360 };
        try
        {
            window.Show(); await SecondaryIdle();
            window.WorkAreaSizing.Apply(new(0, 0, 683, 360), 1); await SecondaryIdle();
            Assert.Equal(360, window.ActualHeight);
            var save = Descendants<Button>(window).Single(b => Equals(b.Content, "保存设置"));
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await SecondaryIdle();
            Assert.Contains(Descendants<TextBlock>(window), t => t.Text == failure);
            Assert.True(save.IsEnabled); AssertSecondaryVisible(save, window);
            Assert.InRange(Descendants<TabControl>(window).Single().ActualHeight, 80, 360);
        }
        finally { window.Close(); }
    });

    private static Task WithSecondary(string kind, Func<Window, Task> action, bool show = true) => OnSta(async () =>
    {
        using var directory = new TestDirectory();
        var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        using var pins = new PinManager();
        if (kind == "history") await service.ReadAsync(r => { r.Save(ImageTransfer.EncodePng(Fixture(64, 48)), new HistoryMetadata()); return true; }, TestContext.Current.CancellationToken);
        if (show && kind == "pins") pins.Create(Fixture(64, 48)).Topmost = false;
        Window window = kind switch
        {
            "history" => new HistoryWindow(service, (_, _) => { }, _ => { }, log),
            "pins" => new PinManagementWindow(pins, new PinLayoutStore(Path.Combine(directory.Path, "layouts.json"))),
            _ => new SettingsWindow(new AppSettings(), _ => Task.FromResult<string?>("未修改设置"))
        };
        window.ShowActivated = false;
        try
        {
            if (show)
            {
                window.Show(); await SecondaryIdle();
                if (kind == "history") await Until(() => Descendants<ListBox>(window).Single().Items.Count == 1 && Descendants<Button>(window).Single(b => Equals(b.Content, "打开编辑")).IsEnabled);
            }
            await action(window);
        }
        finally { window.Close(); }
    });
    private static async Task SecondaryIdle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(30, TestContext.Current.CancellationToken); }
    private static void AssertSecondaryVisible(FrameworkElement item, Window window)
    {
        void Within(FrameworkElement root)
        {
            Rect bounds = item.TransformToAncestor(root).TransformBounds(new Rect(item.RenderSize));
            Assert.True(bounds.Left >= -.5 && bounds.Top >= -.5 && bounds.Right <= root.ActualWidth + .5 && bounds.Bottom <= root.ActualHeight + .5,
                $"{item.GetType().Name} {bounds} outside {root.GetType().Name} {root.ActualWidth}x{root.ActualHeight}");
        }
        Within((FrameworkElement)window.Content);
        for (DependencyObject? parent = VisualTreeHelper.GetParent(item); parent is not null && parent != window; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollContentPresenter presenter) Within(presenter);
    }
}
