using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed class PersistenceIntegrationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionPersistenceTests", Guid.NewGuid().ToString("N"));
    private string PinsPath => Path.Combine(directory, "pins");
    private SafeDiagnosticsLog Log => new(Path.Combine(directory, "logs"));

    [Fact]
    public async Task DefaultAndSensitivePinPolicyNeverCreateSnapshots()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            manager.Create(Fixture());
            var service = new PinSessionService(PinsPath, Log);
            await service.CheckpointAsync(manager, force: true);
            Assert.False(Directory.Exists(PinsPath));
            await service.ConfigureAsync(allowSnapshots: false, clearExisting: false);
            await service.CheckpointAsync(manager, force: true);
            Assert.Empty(await service.LoadAsync());
            Assert.False(Directory.Exists(PinsPath));
        });
    }

    [Fact]
    public async Task PinSnapshotsRoundTripTransformedPixelsOpacityVisibilityAndSafeInteraction()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            var pin = manager.Create(Fixture());
            pin.Rotate90(); pin.Mirror(); pin.SetZoom(1.5); pin.SetOpacity(.35); pin.Topmost = false;
            pin.SetPassThrough(true); pin.Hide();
            BitmapSource expectedImage = pin.GetImage();
            var expectedBounds = pin.PhysicalBounds;
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(allowSnapshots: true, clearExisting: false);
            await service.CheckpointAsync(manager, force: true);
            Assert.True(File.Exists(Path.Combine(PinsPath, "session.json")));
            manager.CloseAll();
            var loaded = Assert.Single(await service.LoadAsync());
            Assert.Equal(24, loaded.Image.PixelWidth);
            Assert.Equal(32, loaded.Image.PixelHeight);
            Assert.Equal(Pixels(expectedImage), Pixels(loaded.Image));
            var restored = PinSessionService.Restore(manager, loaded);
            Assert.Equal(Pixels(expectedImage), Pixels(restored.GetImage()));
            Assert.Equal(1.5, restored.Zoom);
            Assert.Equal(.35, restored.Opacity);
            Assert.False(restored.Topmost);
            Assert.False(restored.IsVisible);
            Assert.False(restored.IsPassThrough);
            Assert.Equal(expectedBounds.Width, restored.PhysicalBounds.Width);
            Assert.Equal(expectedBounds.Height, restored.PhysicalBounds.Height);
            await service.ConfigureAsync(allowSnapshots: false, clearExisting: false);
        });
    }

    [Fact]
    public async Task SmallZoomSnapshotRestoresActualPixelsAndPhysicalSize()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            byte[] pixels = new byte[100 * 3000 * 4]; Array.Fill(pixels, (byte)255);
            var image = BitmapSource.Create(100, 3000, 96, 96, PixelFormats.Bgra32, null, pixels, 400); image.Freeze();
            var pin = manager.Create(image); var before = pin.PhysicalBounds;
            manager.ApplyLayout([pin.Id], new("Small", new[] { new PinLayoutSlot(before.X, before.Y, .02, 1, false, true, false) }));
            before = pin.PhysicalBounds;
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(true, false);
            await service.CheckpointAsync(manager, true);
            manager.CloseAll();
            var loaded = Assert.Single(await service.LoadAsync());
            Assert.Equal(.02, loaded.State.Zoom);
            var restored = PinSessionService.Restore(manager, loaded);
            Assert.Equal(.02, restored.Zoom);
            Assert.Equal(before.Width, restored.PhysicalBounds.Width);
            Assert.Equal(before.Height, restored.PhysicalBounds.Height);
            Assert.Equal(pixels, Pixels(restored.GetImage()));
            Assert.False(restored.IsPassThrough);
            await service.ConfigureAsync(false, false);
        });
    }

    [Fact]
    public async Task DisablingSnapshotPolicyLeavesExistingFilesUnchangedAndRestoresOffscreenPinsWithinWorkArea()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            manager.Create(Fixture());
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(true, false);
            await service.CheckpointAsync(manager, true);
            var loaded = Assert.Single(await service.LoadAsync());
            manager.CloseAll();
            var offscreen = loaded with { State = loaded.State with { X = 500000, Y = 500000 } };
            var restored = PinSessionService.Restore(manager, offscreen);
            var displays = new DisplayGeometryService().GetDisplays();
            Assert.Contains(displays, display => display.WorkingArea.Contains(restored.PhysicalBounds));
            Assert.Equal(loaded.Image.PixelWidth, restored.PhysicalBounds.Width);
            Assert.Equal(loaded.Image.PixelHeight, restored.PhysicalBounds.Height);
            await service.ConfigureAsync(false, false);
            var before = SnapshotFiles(PinsPath);
            restored.Rotate90();
            await service.CheckpointAsync(manager, true);
            Assert.Empty(await service.LoadAsync());
            AssertFilesEqual(before, SnapshotFiles(PinsPath));
        });
    }

    [Fact]
    public async Task OneCorruptedPinCannotPreventAnotherValidPinRestoring()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            manager.Create(Fixture()); manager.Create(Fixture(40, 20));
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(true, false);
            await service.CheckpointAsync(manager, true);
            var manifest = JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(Path.Combine(PinsPath, "session.json")))!;
            string corrupted = Path.Combine(PinsPath, "generation-" + manifest.Generation.ToString("N"), manifest.Pins[0].Id.ToString("N") + ".png");
            byte[] bytes = File.ReadAllBytes(corrupted); bytes[^1] ^= 1; File.WriteAllBytes(corrupted, bytes);
            manager.CloseAll();
            var remaining = Assert.Single(await service.LoadAsync());
            Assert.Equal(manifest.Pins[1].Id, remaining.State.Id);
            Assert.Equal(40, remaining.Image.PixelWidth);
            Assert.Equal(20, remaining.Image.PixelHeight);
            await service.ConfigureAsync(false, false);
        });
    }

    [Theory]
    [InlineData(100000, 100000)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task OversizedFirstPinDoesNotConsumeBudgetNeededByValidLaterPin(int width, int height)
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            manager.Create(Fixture()); manager.Create(Fixture(40, 20));
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(true, false);
            await service.CheckpointAsync(manager, true);
            string path = Path.Combine(PinsPath, "session.json");
            var manifest = JsonSerializer.Deserialize<PinSessionManifest>(File.ReadAllBytes(path))!;
            var changed = manifest with { Pins = manifest.Pins.Select((pin, index) => index == 0 ? pin with { Width = width, Height = height } : pin).ToArray() };
            File.WriteAllText(path, JsonSerializer.Serialize(changed));
            manager.CloseAll();
            var good = Assert.Single(await service.LoadAsync());
            Assert.Equal(manifest.Pins[1].Id, good.State.Id);
            Assert.Equal(40, good.Image.PixelWidth); Assert.Equal(20, good.Image.PixelHeight);
            await service.ConfigureAsync(false, false);
        });
    }

    [Fact]
    public async Task PinRootJunctionCannotRedirectLoadSaveOrClearToAnotherDirectory()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager(); manager.Create(Fixture());
            string outside = Path.Combine(directory, "outside-pin-store");
            var fixtureStore = new PinSessionService(outside, Log);
            await fixtureStore.ConfigureAsync(true, false);
            await fixtureStore.CheckpointAsync(manager, true);
            await fixtureStore.ConfigureAsync(false, false);
            var expected = SnapshotFiles(outside);
            var target = new PinSessionService(PinsPath, Log);
            await target.ConfigureAsync(true, false);
            try
            {
                await CreateJunctionAsync(PinsPath, outside);
                Assert.True((File.GetAttributes(PinsPath) & FileAttributes.ReparsePoint) != 0);
                await AssertRejectedPathAsync(() => target.LoadAsync());
                await AssertRejectedPathAsync(() => target.CheckpointAsync(manager, true));
                await AssertRejectedPathAsync(() => target.ConfigureAsync(false, clearExisting: true));
                AssertFilesEqual(expected, SnapshotFiles(outside));
            }
            finally
            {
                // Remove only the verified junction itself, never traverse or recursively delete its target.
                if (Directory.Exists(PinsPath) && (File.GetAttributes(PinsPath) & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(PinsPath, recursive: false);
            }
        });
    }

    [Fact]
    public async Task SessionCleanupDeletesOnlyOwnedArtifactsAndRejectsUnsupportedManifest()
    {
        await OnSta(async () =>
        {
            using var manager = new PinManager();
            manager.Create(Fixture());
            var service = new PinSessionService(PinsPath, Log);
            await service.ConfigureAsync(true, false);
            await service.CheckpointAsync(manager, true);
            string generation = Assert.Single(Directory.GetDirectories(PinsPath, "generation-*"));
            string unknown = Path.Combine(generation, "my-photo.png");
            string nested = Path.Combine(generation, "user-folder"); Directory.CreateDirectory(nested);
            File.WriteAllText(unknown, "keep user file"); File.WriteAllText(Path.Combine(nested, "keep.txt"), "keep nested file");
            File.WriteAllText(Path.Combine(PinsPath, "unrelated.tmp"), "keep temporary file");
            Directory.CreateDirectory(Path.Combine(PinsPath, "generation-not-a-guid"));
            string manifest = Path.Combine(PinsPath, "session.json");
            string original = File.ReadAllText(manifest);
            File.WriteAllText(manifest, JsonSerializer.Serialize(new PinSessionManifest(999, Guid.NewGuid(), [])));
            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadAsync());
            File.WriteAllText(manifest, original);
            await service.ConfigureAsync(false, clearExisting: true);
            Assert.False(File.Exists(manifest));
            Assert.Equal("keep user file", File.ReadAllText(unknown));
            Assert.Equal("keep nested file", File.ReadAllText(Path.Combine(nested, "keep.txt")));
            Assert.Equal("keep temporary file", File.ReadAllText(Path.Combine(PinsPath, "unrelated.tmp")));
            Assert.True(Directory.Exists(Path.Combine(PinsPath, "generation-not-a-guid")));
            Assert.Single(Directory.GetFiles(generation, "*.png"));
        });
    }

    [Fact]
    public async Task DisabledHistoryPolicyDoesNotCreateDatabaseOrImageFiles()
    {
        await OnSta(async () =>
        {
            string historyPath = Path.Combine(directory, "history");
            await using var history = new HistoryService(historyPath, Log, _ => { });
            Assert.False(history.TryEnqueue(Guid.NewGuid(), Fixture(), "capture"));
            await history.ConfigureAsync(false, 128L * 1024 * 1024);
            Assert.False(history.TryEnqueue(Guid.NewGuid(), Fixture(), "capture"));
            await history.DrainAsync();
            Assert.False(Directory.Exists(historyPath));
        });
    }

    [Fact]
    public async Task SettingsAwaitApplyBlockDoubleSaveAndCloseUntilTransactionCompletes()
    {
        await OnSta(async () =>
        {
            var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int applyCount = 0;
            var dialog = new SettingsWindow(new AppSettings(), _ => { applyCount++; return completion.Task; }) { ShowActivated = false };
            try
            {
                dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var tabs = Assert.Single(Descendants<TabControl>(dialog));
                Assert.Equal(6, tabs.Items.Count);
                var save = Descendants<Button>(dialog).Single(button => Equals(button.Content, "保存设置"));
                var cancel = Descendants<Button>(dialog).Single(button => Equals(button.Content, "取消"));
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applyCount);
                Assert.False(save.IsEnabled); Assert.False(cancel.IsEnabled); Assert.False(tabs.IsEnabled);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applyCount);
                dialog.Close(); Assert.True(dialog.IsVisible);
                completion.SetResult("合成测试：保存未完成，输入仍保留。");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(save.IsEnabled); Assert.True(cancel.IsEnabled); Assert.True(tabs.IsEnabled);
                Assert.Contains(Descendants<TextBlock>(dialog), text => text.Text.Contains("合成测试", StringComparison.Ordinal));
            }
            finally { completion.TrySetResult("测试结束"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); dialog.Close(); }
        });
    }

    [Fact]
    public async Task SettingsRejectDuplicateHotkeysBeforeInvokingApplyAndShowSensitivePolicy()
    {
        await OnSta(async () =>
        {
            int applyCount = 0;
            var dialog = new SettingsWindow(new AppSettings(), _ => { applyCount++; return Task.FromResult<string?>(null); }) { ShowActivated = false };
            try
            {
                dialog.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var tabs = Assert.Single(Descendants<TabControl>(dialog));
                tabs.SelectedIndex = 1; dialog.UpdateLayout();
                var record = Descendants<Button>(dialog).Single(button => AutomationProperties.GetName(button) == "录制贴图显示/隐藏快捷键");
                record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var host = Ancestors(record).OfType<Border>().First(border => border.Focusable);
                var source = PresentationSource.FromVisual(dialog);
                foreach (var key in new[] { Key.LeftCtrl, Key.LeftShift, Key.A })
                    host.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Descendants<Button>(dialog).Single(button => Equals(button.Content, "保存设置")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, applyCount);
                Assert.Contains(Descendants<TextBlock>(dialog), text => text.Text.Contains("重复", StringComparison.Ordinal));
                tabs.SelectedIndex = 2; dialog.UpdateLayout();
                var sensitive = Descendants<CheckBox>(dialog).Single(item => Equals(item.Content, "敏感模式：暂停所有自动内容落盘"));
                sensitive.IsChecked = true;
                var history = Descendants<CheckBox>(dialog).Single(item => Equals(item.Content, "将已完成的输出加入本地历史"));
                Assert.False(history.IsEnabled);
                Assert.DoesNotContain(Descendants<CheckBox>(dialog), item => Equals(item.Content, "历史中记录来源应用名称"));
                tabs.SelectedIndex = 3; dialog.UpdateLayout();
                var restore = Descendants<CheckBox>(dialog).Single(item => Equals(item.Content, "下次启动时恢复退出前的贴图"));
                Assert.False(restore.IsEnabled);
            }
            finally { dialog.Close(); }
        });
    }

    private static BitmapSource Fixture(int width = 32, int height = 24)
    {
        byte[] bytes = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            bytes[offset] = (byte)(x * 7); bytes[offset + 1] = (byte)(y * 9); bytes[offset + 2] = (byte)(x + y); bytes[offset + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
        image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] bytes = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(bytes, converted.PixelWidth * 4, 0); return bytes;
    }
    private static Dictionary<string, byte[]> SnapshotFiles(string root) => Directory.Exists(root)
        ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(root, path), File.ReadAllBytes)
        : [];
    private static void AssertFilesEqual(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var pair in expected) Assert.Equal(pair.Value, actual[pair.Key]);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static IEnumerable<DependencyObject> Ancestors(DependencyObject root)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(root); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static async Task AssertRejectedPathAsync(Func<Task> action)
    {
        var error = await Record.ExceptionAsync(action);
        Assert.True(error is IOException or InvalidDataException or UnauthorizedAccessException,
            $"Expected controlled-path rejection; got {error?.GetType().Name ?? "no exception"}.");
    }
    private async Task CreateJunctionAsync(string link, string target)
    {
        string allowed = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        Assert.StartsWith(allowed, Path.GetFullPath(link), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(allowed, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoLogo"); info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:SNAPFUSION_TEST_LINK -Target $env:SNAPFUSION_TEST_TARGET | Out-Null");
        info.Environment["SNAPFUSION_TEST_LINK"] = Path.GetFullPath(link);
        info.Environment["SNAPFUSION_TEST_TARGET"] = Path.GetFullPath(target);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start isolated junction fixture helper.");
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
    }
    private static async Task OnSta(Func<Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previousDpi = SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completed.TrySetResult(); }
                catch (Exception error) { completed.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
            SetThreadDpiAwarenessContext(previousDpi);
        }) { IsBackground = true, Name = "SnapFusion synthetic persistence test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);

    public void Dispose()
    {
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionPersistenceTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}


