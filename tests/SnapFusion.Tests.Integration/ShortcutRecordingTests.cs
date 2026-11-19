using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Reflection;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class ShortcutRecordingTests
{
    [Fact]
    public Task AltCombinationUsesTheSystemKeyInsteadOfIgnoringIt() => CheckRecordedShortcut(new AppSettings(), (dialog, host, record) =>
    {
        RaiseKey(host, Key.LeftAlt);
        RaiseKey(host, Key.K, system: true);
    }, 1, 0x4B);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReleasedOrCancelledModifierDoesNotLeakIntoTheNextCombination(bool cancel) => CheckRecordedShortcut(new AppSettings(), (dialog, host, record) =>
    {
        RaiseKey(host, Key.LeftCtrl);
        if (cancel)
        {
            RaiseKey(host, Key.Escape);
            record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else RaiseKey(host, Key.LeftCtrl, release: true);
        RaiseKey(host, Key.K);
    }, 0, 0x4B);

    [Fact]
    public Task ResetRestoresTheProductDefaultInsteadOfThePreviouslySavedBinding() => CheckRecordedShortcut(
        new AppSettings { CaptureModifiers = 2, CaptureKey = 0x4B }, (dialog, host, record) =>
        {
            Descendants<Button>(dialog).Single(button => AutomationProperties.GetName(button) == "重置截图快捷键")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, new AppSettings().CaptureModifiers, new AppSettings().CaptureKey);

    [Fact]
    public Task ReservedF12KeepsRecordingOpenForAValidReplacement() => CheckRecordedShortcut(new AppSettings(), (dialog, host, record) =>
    {
        RaiseKey(host, Key.F12);
        Assert.Contains(Descendants<TextBlock>(dialog), text => text.Text.StartsWith("F12 为系统保留键"));
        RaiseKey(host, Key.K);
    }, 0, 0x4B);

    [Fact]
    public Task SettingsDescriptionsResolveNewThemeResourcesWithoutReopening() => OnSta(async () =>
    {
        var dialog = new SettingsWindow(new AppSettings(), _ => Task.FromResult<string?>(null)) { ShowActivated = false };
        try
        {
            var light = new SolidColorBrush(Colors.DarkSlateGray);
            dialog.Resources["MutedForegroundBrush"] = light;
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var hint = Descendants<TextBlock>(dialog).Single(text => text.Text == "保存后生效 · Ctrl+Tab 切换分类");
            Assert.Same(light, hint.Foreground);
            var dark = new SolidColorBrush(Colors.LightGray);
            dialog.Resources["MutedForegroundBrush"] = dark;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Same(dark, hint.Foreground);
        }
        finally { dialog.Close(); }
    });

    private static Task CheckRecordedShortcut(AppSettings initial, Action<SettingsWindow, Border, Button> interaction,
        uint expectedModifiers, uint expectedKey) => OnSta(async () =>
    {
        AppSettings? applied = null;
        var dialog = new SettingsWindow(initial, changed => { applied = changed; return Task.FromResult<string?>(null); }, 1)
        { ShowActivated = false };
        try
        {
            dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var record = Descendants<Button>(dialog).Single(button => AutomationProperties.GetName(button) == "录制截图快捷键");
            var host = Ancestors(record).OfType<Border>().First(border => border.Focusable);
            record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            interaction(dialog, host, record);
            Descendants<Button>(dialog).Single(button => Equals(button.Content, "保存设置")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.NotNull(applied);
            Assert.Equal(expectedModifiers, applied.CaptureModifiers);
            Assert.Equal(expectedKey, applied.CaptureKey);
        }
        finally { dialog.Close(); }
    });

    private static void RaiseKey(Border host, Key key, bool release = false, bool system = false)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host)!, 0, key)
        { RoutedEvent = release ? Keyboard.PreviewKeyUpEvent : Keyboard.PreviewKeyDownEvent };
        if (system)
        {
            typeof(KeyEventArgs).GetMethod("MarkSystem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(args, null);
            Assert.Equal(Key.System, args.Key);
            Assert.Equal(key, args.SystemKey);
        }
        host.RaiseEvent(args);
    }

    [Fact]
    public Task ShortcutRecorderCapturesCombinationAndSavesIt() => OnSta(async () =>
    {
        AppSettings? applied = null;
        var dialog = new SettingsWindow(new AppSettings(), changed => { applied = changed; return Task.FromResult<string?>(null); }, 1)
        { ShowActivated = false };
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var hotkeyTab = Descendants<TabItem>(dialog).Single(tab => Equals(tab.Header, "快捷键"));
            Assert.True(hotkeyTab.IsSelected);

            var record = Descendants<Button>(dialog).Single(button => AutomationProperties.GetName(button) == "录制截图快捷键");
            record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var host = Ancestors(record).OfType<Border>().First(border => border.Focusable);
            Assert.True(host.IsKeyboardFocusWithin || host.IsFocused);

            var source = PresentationSource.FromVisual(dialog);
            Assert.NotNull(source);
            host.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.A) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Assert.Contains(Descendants<TextBlock>(dialog), text => text.Text == "A");

            SaveEvidence(dialog);
            Descendants<Button>(dialog).Single(button => Equals(button.Content, "保存设置")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.NotNull(applied);
            Assert.Equal((uint)0x41, applied!.CaptureKey);
        }
        finally { dialog.Close(); }
    });

    private static void SaveEvidence(Window window)
    {
        string root = FindProjectRoot();
        string directory = Path.Combine(root, "artifacts", "handoff", "UI2", "shortcut-recording");
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        bitmap.Freeze();
        using var stream = File.Create(Path.Combine(directory, "hotkeys-tab.png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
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

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject root)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(root); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static string FindProjectRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }

    private static Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(); completion.TrySetResult(); }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }));
                Dispatcher.Run();
            }
            catch (Exception error) { completion.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}

