using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

internal static class NestedOutputPump
{
    internal static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    internal static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = duration };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }
}

public sealed partial class AdvancedToolsWindowTests
{
    [Fact]
    public Task QrPickerNestedDispatcherCannotCompleteCleanupBeforePickerReturns() => OnSta(async () =>
    {
        var window = await GeneratedQrWindow(); bool? finishedInsidePicker = null; int writes = 0;
        try
        {
            await window.SaveGeneratedToAsync(() =>
            {
                window.Close(); NestedOutputPump.Drain(); finishedInsidePicker = window.CleanupTask.IsCompleted;
                return "unused.png";
            }, (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(false, finishedInsidePicker); Assert.Equal(0, writes); await window.CleanupTask;
        }
        finally { window.Close(); await window.CleanupTask; }
    });
}

public sealed partial class ComparisonTests
{
    [Fact]
    public Task DifferencePickerNestedDispatcherCannotCompleteCleanupBeforePickerReturns() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var window = await ReadyExportWindow(directory.Path);
        bool? finishedInsidePicker = null; int writes = 0;
        try
        {
            await window.SaveDifferenceToAsync(() =>
            {
                window.Close(); NestedOutputPump.Drain(); finishedInsidePicker = window.CleanupTask.IsCompleted;
                return Path.Combine(directory.Path, "unused.png");
            }, (_, _, _) => { writes++; return Task.CompletedTask; });
            Assert.Equal(false, finishedInsidePicker); Assert.Equal(0, writes); await window.CleanupTask;
        }
        finally { window.Close(); await window.CleanupTask; }
    });
}

public sealed partial class HistoryWindowTests
{
    [Fact]
    public Task HistorySynchronousCommandNestedDispatcherCannotCompleteCleanupBeforeCommandReturns() => OnSta(async () =>
    {
        using var directory = new TestDirectory(); var log = new SafeDiagnosticsLog(Path.Combine(directory.Path, "logs"));
        await using var service = new HistoryService(Path.Combine(directory.Path, "history"), log, _ => { });
        await service.ReadAsync(repository => repository.Save(ImageTransfer.EncodePng(Fixture(32, 24))));
        var window = new HistoryWindow(service, (_, _) => { }, _ => { }, log) { ShowActivated = false };
        bool? finishedInsideCommand = null;
        try
        {
            await ReadyDeliveryHistory(window);
            Func<Task> action = () =>
            {
                window.Close(); NestedOutputPump.Drain(); finishedInsideCommand = window.CleanupTask.IsCompleted;
                return Task.CompletedTask;
            };
            await (Task)typeof(HistoryView).GetMethod("GuardAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.View, [action])!;
            Assert.Equal(false, finishedInsideCommand); await window.CleanupTask;
        }
        finally { window.Close(); await window.CleanupTask; }
    });
}

public sealed partial class WorkbenchPersistenceTests
{
    [Theory]
    [InlineData("qr")]
    [InlineData("comparison")]
    [InlineData("pin")]
    public Task OwnedPickerNestedDispatcherKeepsMainWindowUntilPickerReturns(string kind) => OnSta(async () =>
    {
        WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
        Task? exit = null; bool? retainedInsidePicker = null; int writes = 0;
        try
        {
            await ShowReadyAsync(window); nint handle = new WindowInteropHelper(window).Handle;
            string? Choose()
            {
                exit = window.CloseSessionAsync();
                NestedOutputPump.PumpFor(TimeSpan.FromMilliseconds(200));
                retainedInsidePicker = !exit.IsCompleted && IsWindow(handle);
                return Path.Combine(directory, "unused.png");
            }
            Task Save(System.Windows.Media.Imaging.BitmapSource _, string __, CancellationToken ___)
            { writes++; return Task.CompletedTask; }
            if (kind == "qr")
            {
                await (Task)typeof(WorkbenchWindow).GetMethod("OpenAdvancedToolsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                var tools = ExitField<AdvancedToolsWindow>(window, "advancedWindow");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Descendants<TabControl>(tools).Single().SelectedIndex = 2;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Descendants<TextBox>(tools).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "用于生成二维码的文本").Text = "owned nested picker fixture";
                Descendants<Button>(tools).Single(button => Equals(button.Content, "生成二维码")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await tools.PendingOperation; await tools.SaveGeneratedToAsync(Choose, Save);
            }
            else if (kind == "comparison")
            {
                await (Task)typeof(WorkbenchWindow).GetMethod("OpenComparisonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                var comparison = ExitField<ComparisonWindow>(window, "comparisonWindow");
                await comparison.SetImageAsync(true, Fixture()); await comparison.SetImageAsync(false, Fixture()); await comparison.PendingOperation;
                await comparison.SaveDifferenceToAsync(Choose, Save);
            }
            else
            {
                var pin = window.Pins.Create(Fixture()); pin.Topmost = false;
                await window.SavePinnedImageAsync(pin.GetImage(), Choose, Save);
            }
            Assert.Equal(true, retainedInsidePicker); Assert.Equal(0, writes); Assert.NotNull(exit);
            await exit; Assert.False(IsWindow(handle)); Assert.False(File.Exists(Path.Combine(directory, "unused.png")));
        }
        finally { if (exit is not null) await exit; await window.CloseSessionAsync(); }
    });
}
