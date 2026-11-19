using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

public sealed partial class WorkbenchPersistenceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SnapFusionWorkbenchTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldQueuedStyleCannotInvalidateTheCurrentSavedImageOrHistory(bool reuseHistoryId)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            using var release = new ManualResetEventSlim(); Task<bool>? blockedReader = null;
            try
            {
                await ShowReadyAsync(window); Guid firstId = Guid.NewGuid(), currentId = reuseHistoryId ? firstId : Guid.NewGuid();
                window.SetImage(Fixture(), sessionId: firstId); var old = window.Editor!;
                old.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 12, 12) });
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(old)!;
                surface.GetType().GetMethod("Select")!.Invoke(surface, [Assert.Single(old.Document.Items).Id]);
                var thickness = (ComboBox)typeof(SnapFusion.Editor.EditorView).GetField("thicknessBox", flags)!.GetValue(old)!;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                blockedReader = window.History.ReadAsync(_ => { entered.SetResult(); release.Wait(TestContext.Current.CancellationToken); return true; });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                // This is the real UI SelectionChanged -> Background ApplyStyle queue.
                thickness.SelectedItem = "8";
                Assert.Equal(3, Assert.Single(old.Document.Items).StrokeWidth);
                window.SetImage(Fixture(), sessionId: currentId);
                window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(4, 4, 12, 12) });
                var current = window.Editor; var expected = current.Export();
                await window.SaveCurrentAsync(bitmap => { ImageTransfer.Save(bitmap, Path.Combine(directory, "current.png")); return true; });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(8, Assert.Single(old.Document.Items).StrokeWidth); // Prove the old callback actually ran.
                Assert.Same(current, window.Editor);
                release.Set(); await blockedReader; await window.History.DrainAsync();
                var record = await window.History.ReadAsync(repository => repository.Get(currentId));
                Assert.NotNull(record);
                Assert.True(window.ConfirmReplace(() => false));
                Assert.Equal(ImageTransfer.EncodePng(expected), ImageTransfer.EncodePng(window.Editor!.Export()));
                // The active document must still invalidate its own output after this isolation fix.
                window.Editor.Document.RotateClockwise(); Assert.False(window.ConfirmReplace(() => false));
            }
            finally { release.Set(); if (blockedReader is not null) await blockedReader; window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("save")]
    public async Task OldDocumentCompletionDoesNotRejectAnOtherwiseCurrentOutput(string operation)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window); window.SetImage(Fixture()); var old = window.Editor!;
                Guid currentId = Guid.NewGuid(); window.SetImage(Fixture(), sessionId: currentId);
                window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 12, 12) });
                void Complete(BitmapSource bitmap)
                {
                    old.Document.RotateClockwise();
                    ImageTransfer.Save(bitmap, Path.Combine(directory, "owned-output.png"));
                }
                if (operation == "save") await window.SaveCurrentAsync(bitmap => { Complete(bitmap); return true; });
                else await window.CopyCurrentAsync(async bitmap => { await Dispatcher.Yield(); Complete(bitmap); });
                await window.History.DrainAsync();
                Assert.NotNull(await window.History.ReadAsync(repository => repository.Get(currentId)));
                Assert.True(window.ConfirmReplace(() => false));
            }
            finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData("copy", "revision")]
    [InlineData("copy", "session")]
    [InlineData("copy", "pending")]
    [InlineData("save", "pending")]
    public async Task OutputCompletionDoesNotPublishAStaleHistoryImage(string output, string change)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window); Guid id = Guid.NewGuid(); window.SetImage(Fixture(), sessionId: id);
                void Mutate()
                {
                    if (change == "session") window.SetImage(Fixture());
                    if (change == "pending")
                    {
                        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                        var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(window.Editor)!;
                        surface.GetType().GetField("cropPreview", flags)!.SetValue(surface, new SnapFusion.Editor.AnnotationRect(1, 1, 10, 10));
                    }
                    else window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(3, 3, 12, 12) });
                }
                if (output == "copy") await window.CopyCurrentAsync(async bitmap => { await Dispatcher.Yield(); Mutate(); Assert.True(bitmap.IsFrozen); });
                else await window.SaveCurrentAsync(bitmap => { Mutate(); ImageTransfer.Save(bitmap, Path.Combine(directory, "owned-save.png")); return true; });
                Assert.False(window.ConfirmReplace(() => false));
                await window.History.DrainAsync(); Assert.Null(await window.History.ReadAsync(repository => repository.Get(id)));
            }
            finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveCompletionCannotMarkNewerEditsOrAnotherSessionAsExported(bool replaceSession)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window); Guid beforeId = Guid.NewGuid(), nextId = replaceSession ? Guid.NewGuid() : beforeId;
                window.SetImage(Fixture(), sessionId: beforeId);
                window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 10, 10) });
                string savedPath = Path.Combine(directory, "owned-save.png");
                await window.SaveCurrentAsync(bitmap =>
                {
                    // A native modal dialog pumps the dispatcher. Model a completion from
                    // another owned window while the originally exported bitmap is retained.
                    if (replaceSession) window.SetImage(Fixture(), sessionId: nextId);
                    window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(3, 3, 12, 12) });
                    ImageTransfer.Save(bitmap, savedPath); return true;
                });
                Assert.True(File.Exists(savedPath));
                Assert.False(window.ConfirmReplace(() => false));
                await window.History.DrainAsync();
                Assert.Null(await window.History.ReadAsync(repository => repository.Get(nextId)));
                Assert.Null(await window.History.ReadAsync(repository => repository.Get(beforeId)));
            }
            finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData("success")]
    [InlineData("cancel")]
    [InlineData("failure")]
    public async Task SaveOnlyAcknowledgesAndRecordsSuccessfullyWrittenCurrentPixels(string result)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window); Guid id = Guid.NewGuid(); window.SetImage(Fixture(), sessionId: id);
                window.Editor!.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 10, 10) });
                bool Write(BitmapSource bitmap)
                {
                    if (result == "failure") throw new IOException("Owned failure fixture");
                    if (result == "cancel") return false;
                    ImageTransfer.Save(bitmap, Path.Combine(directory, "owned-save.png")); return true;
                }
                if (result == "failure") await Assert.ThrowsAsync<IOException>(() => window.SaveCurrentAsync(Write)); else await window.SaveCurrentAsync(Write);
                Assert.Equal(result == "success", window.ConfirmReplace(() => false));
                await window.History.DrainAsync(); var record = await window.History.ReadAsync(repository => repository.Get(id));
                if (result == "success") Assert.NotNull(record); else Assert.Null(record);
            }
            finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData("#112233")]
    [InlineData("#ZZZZZZ")]
    public async Task PropertyInputAfterExportRequiresDiscardConfirmation(string input)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings(); var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window); window.SetImage(Fixture()); var view = window.Editor!;
                var item = new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 12, 12) };
                view.Document.Add(item); item = Assert.Single(view.Document.Items);
                Descendants<Button>(window).Single(button => Equals(button.Content, "贴出当前图")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand;
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
                surface.GetType().GetMethod("Select")!.Invoke(surface, [item.Id]);
                var color = (TextBox)typeof(SnapFusion.Editor.EditorView).GetField("colorBox", flags)!.GetValue(view)!;
                color.Text = input;
                int asked = 0; Assert.False(window.ConfirmReplace(() => { asked++; return false; })); Assert.Equal(1, asked);
                Assert.Equal(input, color.Text); Assert.Equal(item, Assert.Single(view.Document.Items));
                Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.ConfirmReplace(() => throw new InvalidOperationException("Cancelled property input must not ask again.")));
            }
            finally { window.SetImage(Fixture()); await window.CloseSessionAsync(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingCropOrFailedMaskRequiresConfirmationEvenAfterLastRevisionWasExported(bool failedMask)
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            try
            {
                await ShowReadyAsync(window);
                window.SetImage(Fixture());
                var view = window.Editor!;
                if (failedMask)
                    for (int index = 0; index < SnapFusion.Editor.AnnotationDocument.MaximumObjects; index++)
                        view.Document.Add(new() { Kind = SnapFusion.Editor.AnnotationKind.Rectangle, Bounds = new(2, 2, 4, 4) });
                Descendants<Button>(window).Single(button => Equals(button.Content, "贴出当前图")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand;
                Assert.True(window.ConfirmReplace(() => throw new InvalidOperationException("Exported revision must not ask.")));
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var surface = typeof(SnapFusion.Editor.EditorView).GetField("surface", flags)!.GetValue(view)!;
                var gesture = surface.GetType().GetField("gesture", flags)!;
                if (failedMask)
                {
                    surface.GetType().GetField("preview", flags)!.SetValue(surface,
                        new SnapFusion.Editor.AnnotationObject { Kind = SnapFusion.Editor.AnnotationKind.Mosaic, Bounds = new(8, 8, 16, 16) });
                    gesture.SetValue(surface, Enum.Parse(gesture.FieldType, "Draw"));
                    Assert.False((bool)surface.GetType().GetMethod("CompleteInteraction")!.Invoke(surface, null)!);
                    Assert.Throws<InvalidOperationException>(() => view.Export());
                }
                else
                {
                    surface.GetType().GetField("cropPreview", flags)!.SetValue(surface, new SnapFusion.Editor.AnnotationRect(8, 8, 16, 16));
                    gesture.SetValue(surface, Enum.Parse(gesture.FieldType, "Crop"));
                }
                int confirmations = 0;
                Assert.False(window.ConfirmReplace(() => { confirmations++; return false; }));
                Assert.Equal(1, confirmations);
                Assert.Same(view, window.Editor);
                Assert.True(view.HasPendingEdits);
                Assert.True(window.ConfirmReplace(() => true));
                Assert.True(view.HasPendingEdits); // Asking alone never discards or commits content.
                Descendants<Button>(view).Single(button => Equals(button.Content, "取消当前操作  Esc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(view.HasPendingEdits);
                Assert.True(window.ConfirmReplace(() => throw new InvalidOperationException("Explicit cancel restores the exported state.")));
            }
            finally
            {
                window.SetImage(Fixture());
                await window.CloseSessionAsync();
            }
        });
    }

    [Fact]
    public async Task SourceApplicationRequiresOptInAndFailedOptOutStillRemovesItFromNextExport()
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            try
            {
                await ShowReadyAsync(window);
                Guid id = Guid.NewGuid();
                window.SetImage(Fixture(), sessionId: id, sourceApp: "fixture.exe");
                async Task Output() { Descendants<Button>(window).Single(button => Equals(button.Content, "贴出当前图"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingCommand; }
                await Output(); await window.History.DrainAsync();
                Assert.Null((await window.History.ReadAsync(repository => repository.Get(id)))!.SourceApp);
                Assert.Null(await window.ApplySettingsAsync(window.CurrentSettings with { SourceAppEnabled = true }));
                await Output(); await window.History.DrainAsync();
                Assert.Equal("fixture.exe", (await window.History.ReadAsync(repository => repository.Get(id)))!.SourceApp);
                using (var locked = new FileStream(Path.Combine(directory, "config.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.NotNull(await window.ApplySettingsAsync(window.CurrentSettings with { SourceAppEnabled = false }));
                    Assert.False(window.CurrentSettings.SourceAppEnabled);
                    await Output(); await window.History.DrainAsync();
                    Assert.Null((await window.History.ReadAsync(repository => repository.Get(id)))!.SourceApp);
                }
                Assert.True(new AppSettingsStore(Path.Combine(directory, "config.json")).Load().Settings.SourceAppEnabled);
            }
            finally { await window.CloseSessionAsync(); }
        });
    }

    [Fact]
    public async Task LockedRunningMarkerStillClosesWorkbenchAndPinsAndRetainsRecoveryEvidence()
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            try
            {
                await ShowReadyAsync(window);
                var pin = window.Pins.Create(Fixture());
                nint pinHandle = pin.WindowHandle;
                nint windowHandle = new WindowInteropHelper(window).Handle;
                string marker = Path.Combine(directory, "session.running");
                Assert.True(File.Exists(marker));
                using (var locked = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await window.CloseSessionAsync();
                    Assert.False(window.IsVisible);
                    Assert.False(IsWindow(windowHandle)); Assert.False(IsWindow(pinHandle));
                    Assert.Equal(0, window.Pins.Count);
                    Assert.True(File.Exists(marker));
                    Assert.False(window.History.TryEnqueue(Guid.NewGuid(), Fixture(), "capture"));
                }
                Assert.Equal("1", File.ReadAllText(marker));
            }
            finally { await window.CloseSessionAsync(); }
        });
    }

    [Fact]
    public async Task FailedSensitiveSettingsSaveRetainsSessionRestrictionAndBlocksActualLaterOutputs()
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            string config = Path.Combine(directory, "config.json");
            byte[] originalConfig = File.ReadAllBytes(config);
            var window = new WorkbenchWindow(false, directory) { ShowActivated = false };
            try
            {
                await ShowReadyAsync(window);
                Guid before = Guid.NewGuid();
                await PinOutputAsync(window, before);
                await window.History.DrainAsync();
                Assert.NotNull(await window.History.ReadAsync(repository => repository.Get(before), TestContext.Current.CancellationToken));
                using (var locked = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string? error = await window.ApplySettingsAsync(window.CurrentSettings with { SensitiveMode = true });
                    Assert.NotNull(error); Assert.Contains("未能持久保存", error);
                    Assert.True(window.CurrentSettings.SensitiveMode);
                    Assert.False(window.History.TryEnqueue(Guid.NewGuid(), Fixture(), "capture"));
                    var beforeOutput = SnapshotHistory();
                    Guid after = Guid.NewGuid();
                    await PinOutputAsync(window, after);
                    Assert.Equal(2, window.Pins.Count);
                    await window.History.DrainAsync();
                    AssertFilesEqual(beforeOutput, SnapshotHistory());
                    Assert.Null(await window.History.ReadAsync(repository => repository.Get(after), TestContext.Current.CancellationToken));
                }
                Assert.Equal(originalConfig, File.ReadAllBytes(config));
                Assert.False(new AppSettingsStore(config).Load().Settings.SensitiveMode);
            }
            finally { await window.CloseSessionAsync(); }
        });
    }

    [Fact]
    public async Task FourAvailableHotkeysCanSwapWithoutLosingAnyRegistration()
    {
        await OnSta(async () =>
        {
            WriteIsolatedSettings();
            var reservations = new List<(uint Key, HotkeyService Service)>();
            WorkbenchWindow? window = null;
            try
            {
                // Only unoccupied combinations can be reserved. No keyboard input is sent, and existing bindings are untouched.
                foreach (uint key in Enumerable.Range(0x7C, 12).OrderBy(_ => Random.Shared.Next()).Select(key => (uint)key))
                {
                    var service = new HotkeyService();
                    if (service.TrySet(new Hotkey(7, key))) reservations.Add((key, service));
                    else service.Dispose();
                    if (reservations.Count == 4) break;
                }
                if (reservations.Count != 4)
                    Assert.Skip("Four unoccupied Ctrl+Alt+Shift+F13–F24 combinations are unavailable in this session; no existing hotkey was changed.");
                uint[] keys = reservations.Select(item => item.Key).ToArray();
                foreach (var item in reservations) item.Service.TrySet(null);
                window = new WorkbenchWindow(false, directory) { ShowActivated = false };
                await ShowReadyAsync(window);
                var first = window.CurrentSettings with
                {
                    CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = keys[0],
                    PinVisibilityHotkeyEnabled = true, PinVisibilityModifiers = 7, PinVisibilityKey = keys[1],
                    PinTopmostHotkeyEnabled = true, PinTopmostModifiers = 7, PinTopmostKey = keys[2],
                    PinRecoverHotkeyEnabled = true, PinRecoverModifiers = 7, PinRecoverKey = keys[3]
                };
                Assert.Null(await window.ApplySettingsAsync(first));
                foreach (uint key in keys) AssertRegistrationIsOwned(key);
                var swapped = first with { CaptureKey = keys[1], PinVisibilityKey = keys[2], PinTopmostKey = keys[3], PinRecoverKey = keys[0] };
                Assert.Null(await window.ApplySettingsAsync(swapped));
                Assert.Equal(swapped, window.CurrentSettings);
                Assert.Equal(swapped, new AppSettingsStore(Path.Combine(directory, "config.json")).Load().Settings);
                foreach (uint key in keys) AssertRegistrationIsOwned(key);
                await window.CloseSessionAsync();
                foreach (var item in reservations) Assert.True(item.Service.TrySet(new Hotkey(7, item.Key)));
            }
            finally
            {
                if (window is not null) await window.CloseSessionAsync();
                foreach (var item in reservations) item.Service.Dispose();
            }
        });
    }

    private void WriteIsolatedSettings() => new AppSettingsStore(Path.Combine(directory, "config.json")).Save(new AppSettings
    {
        CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
        PinRecoverHotkeyEnabled = false, StartupEnabled = false, RestorePins = false, HistoryEnabled = true
    });

    private static async Task ShowReadyAsync(WorkbenchWindow window)
    {
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await window.PersistenceReady;
    }

    private static async Task PinOutputAsync(WorkbenchWindow window, Guid session)
    {
        window.SetImage(Fixture(), kind: "capture", sessionId: session);
        Descendants<Button>(window).Single(button => Equals(button.Content, "贴出当前图"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.PendingCommand;
    }

    private static void AssertRegistrationIsOwned(uint key)
    {
        using var probe = new HotkeyService();
        Assert.False(probe.TrySet(new Hotkey(7, key)));
    }

    private static BitmapSource Fixture()
    {
        const int width = 48, height = 32;
        byte[] pixels = new byte[width * height * 4];
        new Random(194).NextBytes(pixels);
        for (int index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze(); return bitmap;
    }

    private Dictionary<string, byte[]> SnapshotHistory() => Directory.GetFiles(Path.Combine(directory, "history"), "*", SearchOption.AllDirectories)
        .Where(path => Path.GetFileName(path) != "store.lock")
        .ToDictionary(path => Path.GetRelativePath(directory, path), path =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream(); stream.CopyTo(bytes); return bytes.ToArray();
        });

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
        }) { IsBackground = true, Name = "SnapFusion isolated workbench persistence test" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);

    public void Dispose()
    {
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SnapFusionWorkbenchTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
