using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G02：截图完整入口与覆盖层状态。按钮/热键入口、隐藏自家窗口、冻结、方向键 1 物理像素、
/// Shift 调整大小、R 重选、双击确认、Esc/失焦取消分别记录；原生消息与物理输入严格区分。
/// </summary>
public sealed class G02CaptureStateTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task OverlayArrowShiftReselectAndEscapeKeepPhysicalSelectionStates()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("overlay-states");
            var frame = SyntheticFrame();
            var overlay = new CaptureOverlayWindow(frame);
            try
            {
                var selected = overlay.SelectAsync();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual((nint)0, handle);
                G02TestSupport.PostMessage(handle, G02TestSupport.WmMousemove, 0,
                    G02TestSupport.MakeLParam(3, Math.Max(1, frame.Height - 3)));
                // Seed only the initial model state; exercise keyboard handling through the real HWND.
                // A hover candidate touching a frame edge can turn both operations into false-positive no-ops.
                var model = Field<SelectionModel>(overlay, "selection");
                var initial = new PixelRect(frame.Bounds.X + 40, frame.Bounds.Y + 40, 100, 80);
                model.Select(initial);
                Assert.Equal(initial, overlay.SelectedBounds);
                G02TestSupport.SendKey(handle, G02TestSupport.VkLeft);
                var expectedMove = new PixelRect(initial.X - 1, initial.Y, initial.Width, initial.Height);
                Assert.NotEqual(initial, expectedMove);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds == expectedMove, token);

                G02TestSupport.SendKey(handle, G02TestSupport.VkR);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds is null, token);
                model.Select(initial);
                var reselected = overlay.SelectedBounds!.Value;

                G02TestSupport.SetShiftState(true, out var previousKeyboardState);
                PixelRect expectedResize;
                try
                {
                    G02TestSupport.SendKey(handle, G02TestSupport.VkRight);
                    expectedResize = new PixelRect(reselected.X, reselected.Y,
                        reselected.Width + 1, reselected.Height);
                    Assert.NotEqual(reselected, expectedResize);
                    await G02TestSupport.UntilAsync(() => overlay.SelectedBounds == expectedResize, token);
                }
                finally { G02TestSupport.RestoreKeyboardState(previousKeyboardState); }

                nint reselectHandle = handle;
                G02TestSupport.SendKey(handle, G02TestSupport.VkEscape);
                Assert.Null(await selected.WaitAsync(TimeSpan.FromSeconds(3), token));
                Assert.False(G02TestSupport.IsWindow(reselectHandle));

                G02TestSupport.WriteJson(Path.Combine(directory, "overlay-states.json"), new
                {
                    stage = "G02",
                    kind = "覆盖层方向键/Shift/R/Esc 状态",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    inputMode = "PostMessage 原生 WM_KEYDOWN/WM_KEYUP 仅投递到本应用覆盖层 HWND；" +
                        "Shift 通过本测试线程 SetKeyboardState 模拟并恢复；初始与 R 后选区白盒设置在帧内，" +
                        "移动/调整/R/Esc 均走实际 HWND 消息；未注入全局输入、未移动全局指针。",
                    initial,
                    moved = expectedMove,
                    reselected,
                    resized = expectedResize,
                    reselectClearedSelection = true,
                    escapeReturnedNull = true,
                    overlayHandleReleased = true,
                    limitations = new[]
                    {
                        "Shift 状态由 SetKeyboardState 设置于测试线程，不是物理键盘按住；真实键盘/IME 仍待验。",
                        "箭头与 R 为原生窗口消息，不是物理鼠标或物理键盘输入。"
                    }
                });
                log?.Invoke($"G02 状态：initial={initial}，move={expectedMove}，resize={expectedResize}");
            }
            finally { overlay.Close(); }
        }, ct, log);
    }

    [Fact]
    public async Task OverlayDoubleClickConfirmsAFrozenPhysicalPixelSelection()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("overlay-double-click");
            var frame = SyntheticFrame();
            var overlay = new CaptureOverlayWindow(frame);
            try
            {
                var selected = overlay.SelectAsync();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual((nint)0, handle);
                G02TestSupport.PostMessage(handle, G02TestSupport.WmMousemove, 0,
                    G02TestSupport.MakeLParam(3, Math.Max(1, frame.Height - 3)));
                G02TestSupport.SendKey(handle, G02TestSupport.VkRight);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds is { IsEmpty: false }, token);
                var beforeDoubleClick = overlay.SelectedBounds!.Value;
                var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                };
                typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.GetSetMethod(true)!.Invoke(doubleClick, [2]);
                overlay.RaiseEvent(doubleClick);
                var result = await selected.WaitAsync(TimeSpan.FromSeconds(3), token);
                Assert.NotNull(result);
                Assert.Equal(beforeDoubleClick, result.Bounds);
                Assert.Equal(frame.Crop(result.Bounds).Bgra32, result.Bgra32);
                G02TestSupport.WriteJson(Path.Combine(directory, "overlay-double-click.json"), new
                {
                    stage = "G02",
                    kind = "覆盖层双击确认",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    inputMode = "WPF 路由事件合成 MouseDownEvent 并显式 ClickCount=2（DependencyObject.RaiseEvent），" +
                        "未使用 SetCursorPos/SendInput；不是物理鼠标双击，也不是原生消息。",
                    bounds = new { result.Bounds.X, result.Bounds.Y, result.Bounds.Width, result.Bounds.Height },
                    doubleClickConfirmedCurrentSelection = true,
                    frozenCropEqualsResult = true,
                    limitation = "原生两次 WM_LBUTTONDOWN 在本机首次即被 WPF 视为多击，未能稳定构造 ClickCount=1→2；" +
                        "因此使用事件级 ClickCount=2 验证处理器，物理双击仍待人工执行。"
                });
                log?.Invoke($"G02 双击确认：bounds={result.Bounds}，冻结裁切逐字节一致");
            }
            finally { overlay.Close(); }
        }, ct, log);
    }

    [Fact]
    public async Task OverlayLostFocusClosesWithoutDeliveringAnImage()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("overlay-lost-focus");
            var frame = SyntheticFrame();
            var overlay = new CaptureOverlayWindow(frame);
            Window? other = null;
            try
            {
                var selected = overlay.SelectAsync();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual((nint)0, handle);
                other = new Window
                {
                    Width = 240, Height = 160, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Topmost = true, ShowInTaskbar = false, Background = Brushes.DarkSlateGray,
                    Left = frame.Bounds.X + 8, Top = frame.Bounds.Y + 8
                };
                other.Show();
                other.Activate();
                nint otherHandle = new WindowInteropHelper(other).Handle;
                G02TestSupport.SetForegroundWindow(otherHandle);
                var wait = Stopwatch.StartNew();
                while (overlay.IsVisible && wait.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(20, token);
                bool realDeactivation = !overlay.IsVisible;
                if (overlay.IsVisible)
                {
                    typeof(CaptureOverlayWindow).GetField("hasActivated", PrivateInstance)!.SetValue(overlay, true);
                    var deactivated = (EventHandler?)typeof(Window).GetField("Deactivated", PrivateInstance)?.GetValue(overlay);
                    Assert.NotNull(deactivated);
                    deactivated.Invoke(overlay, EventArgs.Empty);
                }
                var result = await selected.WaitAsync(TimeSpan.FromSeconds(3), token);
                Assert.Null(result);
                Assert.False(G02TestSupport.IsWindow(handle));
                G02TestSupport.WriteJson(Path.Combine(directory, "overlay-lost-focus.json"), new
                {
                    stage = "G02",
                    kind = "覆盖层失焦取消",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    realForegroundSwitch = realDeactivation,
                    eventFallback = !realDeactivation,
                    resultNull = true,
                    overlayHandleReleased = true,
                    inputMode = "自有 WPF 窗口 Show/Activate/SetForegroundWindow；未发送全局键鼠输入。",
                    limitation = realDeactivation
                        ? "真实前台窗口切换触发 Deactivated；仍非物理点击其他应用。"
                        : "本会话前台切换被系统拒绝，改用 WPF Activated/Deactivated 事件验证处理器；真实失焦待人工执行。"
                });
                log?.Invoke($"G02 失焦：real={realDeactivation}，selected==null，HWND 已释放");
            }
            finally
            {
                overlay.Close();
                other?.Close();
            }
        }, ct, log);
    }

    [Fact]
    public async Task ButtonEntryHidesOwnWindowsFreezesAndRestoresOnEscape()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("capture-entry-button");
            string data = Path.Combine(directory, "local-data");
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            {
                CaptureHotkeyEnabled = false, PinVisibilityHotkeyEnabled = false,
                PinTopmostHotkeyEnabled = false, PinRecoverHotkeyEnabled = false,
                HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false
            });
            var virtualBounds = new DisplayGeometryService().GetVirtualBounds();
            var fixture = new Window
            {
                Title = "SnapFusion G02 owned capture fixture", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, Left = virtualBounds.X, Top = virtualBounds.Y,
                Width = virtualBounds.Width, Height = virtualBounds.Height, Topmost = true,
                ShowInTaskbar = false, Background = new SolidColorBrush(Color.FromRgb(36, 104, 172))
            };
            var provider = new OwnedCaptureVerifier(virtualBounds, new PixelColor(36, 104, 172, 255));
            WorkbenchWindow? window = null;
            PinManagementView? management = null;
            try
            {
                fixture.Show();
                nint fixtureHandle = new WindowInteropHelper(fixture).Handle;
                Assert.True(G02TestSupport.SetWindowPos(fixtureHandle, new nint(-1), virtualBounds.X, virtualBounds.Y,
                    virtualBounds.Width, virtualBounds.Height, G02TestSupport.SwpNoactivate));
                await G02TestSupport.Settle(token);
                Assert.Equal(virtualBounds, G02TestSupport.WindowRect(fixtureHandle));
                provider.Prepare = () => G02TestSupport.SetWindowPos(fixtureHandle, new nint(-1), 0, 0, 0, 0, 0x0013);
                window = new WorkbenchWindow(false, data, provider) { Topmost = true, ShowActivated = false };
                window.Show();
                await G02TestSupport.Settle(token);
                await window.PersistenceReady;
                window.SetImage(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                    new byte[] { 12, 34, 56, 255 }, 4));
                object originalEditor = window.Editor!;
                window.NavigateTo(WorkbenchPage.Pins);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                management = window.PinsPage!;
                Assert.True(management.IsVisible);
                window.NavigateTo(WorkbenchPage.Home);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                provider.WindowsHidden = () => !window.IsVisible && !management.IsVisible;
                Assert.True(window.IsVisible && window.CurrentPage == WorkbenchPage.Home && !management.IsVisible);

                Descendants<Button>(window).Single(button => Equals(button.Content, "区域 / 窗口截图"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CaptureOverlayWindow? overlay = null;
                var overlayWatch = Stopwatch.StartNew();
                while (overlayWatch.Elapsed < TimeSpan.FromSeconds(10))
                {
                    overlay = Field<CaptureOverlayWindow?>(window, "overlay");
                    if (overlay is { IsReadyForInitialPresentation: true }) break;
                    await Task.Delay(50, token);
                }
                Assert.True(overlay is { IsReadyForInitialPresentation: true },
                    $"覆盖层未出现：status={Field<TextBlock>(window, "status").Text}；verifiedFrames={provider.VerifiedFrames}；" +
                    $"allWindowsHidden={provider.AllWindowsHidden}；workbenchVisible={window.IsVisible}；managementVisible={management.IsVisible}；" +
                    $"firstMismatch={provider.FirstMismatch}；error={provider.LastError?.GetType().Name}:{provider.LastError?.Message}");
                nint overlayHandle = new WindowInteropHelper(overlay).Handle;
                Assert.False(window.IsVisible);
                Assert.False(management.IsVisible);
                Assert.True(provider.AllWindowsHidden);
                Assert.Null(provider.FirstMismatch);
                Assert.Equal(1, provider.VerifiedFrames);
                var frozen = Field<CaptureFrame>(overlay, "frozenFrame");
                var center = new PixelPoint(virtualBounds.X + virtualBounds.Width / 2, virtualBounds.Y + virtualBounds.Height / 2);
                Assert.Equal(new PixelColor(36, 104, 172, 255), frozen.GetPixel(center));

                fixture.Background = new SolidColorBrush(Color.FromRgb(36, 172, 104));
                await G02TestSupport.Settle(token);
                Assert.Equal(new PixelColor(36, 104, 172, 255), frozen.GetPixel(center));

                G02TestSupport.SendKey(overlayHandle, G02TestSupport.VkEscape);
                await window.PendingCommand.WaitAsync(TimeSpan.FromSeconds(5), token);
                Assert.Null(Field<CaptureOverlayWindow?>(window, "overlay"));
                Assert.True(window.IsVisible && window.CurrentPage == WorkbenchPage.Home && !management.IsVisible);
                Assert.Same(originalEditor, window.Editor);
                Assert.False(G02TestSupport.IsWindow(overlayHandle));

                G02TestSupport.WriteJson(Path.Combine(directory, "capture-entry-button.json"), new
                {
                    stage = "G02",
                    kind = "真实按钮入口→隐藏→冻结→Esc→恢复",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    inputMode = "真实 WPF 按钮 Click 路由事件 + 本应用自有全屏纯色夹具 + 真实 GDI 采集；" +
                        "取消键为投递到本应用覆盖层 HWND 的原生 WM_KEYDOWN/WM_KEYUP。未移动全局指针、未使用物理键鼠。",
                    workbenchHidden = true,
                    pinManagementHidden = true,
                    providerSawWindowsHidden = provider.AllWindowsHidden,
                    capturedFrameVerified = provider.VerifiedFrames,
                    frozenPixelsSurvivedSourceChange = true,
                    escapeRestoredWindows = true,
                    originalEditorPreserved = true,
                    overlayReleased = true,
                    limitation = "取消使用原生消息而非物理 Esc；完整物理热键/鼠标入口仍待人工执行。"
                });
                log?.Invoke("G02 按钮入口：隐藏、冻结、Esc 恢复与编辑器保留均通过");
            }
            finally
            {
                if (window is not null) await window.CloseSessionAsync();
                fixture.Close();
            }
        }, ct, log, 40);
    }

    [Fact]
    public async Task RegisteredHotkeyNativeHookStartsCaptureAndEscapeRestores()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("capture-entry-hotkey");
            string data = Path.Combine(directory, "local-data");
            uint? freeKey = null;
            foreach (uint key in Enumerable.Range(0x7C, 12).Select(value => (uint)value))
            {
                using var probe = new HotkeyService();
                if (probe.TrySet(new Hotkey(7, key))) { freeKey = key; break; }
            }
            Assert.NotNull(freeKey);
            new AppSettingsStore(Path.Combine(data, "config.json")).Save(new AppSettings
            {
                CaptureHotkeyEnabled = true, CaptureModifiers = 7, CaptureKey = freeKey.Value,
                PinVisibilityHotkeyEnabled = false, PinTopmostHotkeyEnabled = false,
                PinRecoverHotkeyEnabled = false, HistoryEnabled = false, RestorePins = false, SourceAppEnabled = false
            });
            var provider = new SyntheticCaptureProvider();
            WorkbenchWindow? window = null;
            try
            {
                window = new WorkbenchWindow(false, data, provider) { ShowActivated = false };
                window.Show();
                await G02TestSupport.Settle(token);
                await window.PersistenceReady;
                var service = Field<HotkeyService>(window, "hotkeys");
                Assert.Equal(new Hotkey(7, freeKey.Value), service.Current);
                var source = (HwndSource)typeof(HotkeyService).GetField("source", PrivateInstance)!.GetValue(service)!;
                int id = (int)typeof(HotkeyService).GetField("currentId", PrivateInstance)!.GetValue(service)!;
                object originalEditor = window.Editor!;

                Assert.True(G02TestSupport.PostMessage(source.Handle, G02TestSupport.WmHotkey, id, 0));
                await G02TestSupport.UntilAsync(() => Field<CaptureOverlayWindow?>(window, "overlay") is { IsReadyForInitialPresentation: true }, token, 10);
                var overlay = Field<CaptureOverlayWindow>(window, "overlay");
                nint overlayHandle = new WindowInteropHelper(overlay).Handle;
                Assert.False(window.IsVisible);
                Assert.Equal(1, provider.Captures);
                G02TestSupport.SendKey(overlayHandle, G02TestSupport.VkEscape);
                await G02TestSupport.UntilAsync(() => window.IsVisible, token, 5);
                Assert.True(window.IsVisible);
                Assert.Same(originalEditor, window.Editor);
                Assert.False(G02TestSupport.IsWindow(overlayHandle));

                await window.CloseSessionAsync();
                using var after = new HotkeyService();
                Assert.True(after.TrySet(new Hotkey(7, freeKey.Value)));
                Assert.True(after.TrySet(null));

                G02TestSupport.WriteJson(Path.Combine(directory, "capture-entry-hotkey.json"), new
                {
                    stage = "G02",
                    kind = "已注册热键钩子→截图→Esc→恢复",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    hotkey = new { modifiers = 7, key = freeKey.Value },
                    registrationOwned = true,
                    nativeWmHotkeyDelivered = true,
                    workbenchHidden = true,
                    captureInvoked = provider.Captures,
                    escapeRestored = true,
                    editorPreserved = true,
                    registrationReleased = true,
                    inputMode = "向 HotkeyService 自有 HwndSource 投递 WM_HOTKEY 原生消息，未模拟物理按键；" +
                        "该方法验证注册后的消息钩子与截图接线，不等同于系统级物理热键投递。",
                    limitation = "物理全局热键仍待人工执行；本机未使用 SendInput。"
                });
                log?.Invoke($"G02 热键入口：WM_HOTKEY 触发截图并 Esc 恢复，key={freeKey.Value}");
            }
            finally
            {
                if (window is not null) await window.CloseSessionAsync();
            }
        }, ct, log, 40);
    }

    private sealed class OwnedCaptureVerifier(PixelRect bounds, PixelColor expected) : ICaptureProvider
    {
        private readonly GdiCaptureProvider inner = new();
        public Func<bool> WindowsHidden { get; set; } = () => false;
        public Action? Prepare { get; set; }
        public bool AllWindowsHidden { get; private set; } = true;
        public int VerifiedFrames { get; private set; }
        public string? FirstMismatch { get; private set; }
        public Exception? LastError { get; private set; }

        public async Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            try
            {
                AllWindowsHidden &= WindowsHidden();
                Prepare?.Invoke();
                var frame = await inner.CaptureAsync(new CaptureRequest(bounds), cancellationToken);
                if (frame.Bounds != bounds) FirstMismatch ??= $"bounds {frame.Bounds} != {bounds}";
                for (int y = 0; y < frame.Height && FirstMismatch is null; y += 3)
                    for (int x = 0; x < frame.Width && FirstMismatch is null; x += 3)
                    {
                        var pixel = frame.GetPixel(new PixelPoint(frame.Bounds.X + x, frame.Bounds.Y + y));
                        if (pixel != expected) FirstMismatch = $"({frame.Bounds.X + x},{frame.Bounds.Y + y}) {pixel} != {expected}";
                    }
                VerifiedFrames++;
                return frame;
            }
            catch (Exception error)
            {
                LastError = error;
                throw;
            }
        }
    }

    private sealed class SyntheticCaptureProvider : ICaptureProvider
    {
        public int Captures { get; private set; }
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cursor = G02TestSupport.Cursor();
            const int width = 64, height = 48;
            byte[] pixels = new byte[width * height * 4];
            for (int offset = 0; offset < pixels.Length; offset += 4)
            {
                pixels[offset] = (byte)(offset / 4 % 251);
                pixels[offset + 1] = (byte)(offset / 4 / 251 % 251);
                pixels[offset + 2] = 180;
                pixels[offset + 3] = 255;
            }
            Captures++;
            return Task.FromResult(new CaptureFrame(new PixelPoint(cursor.X - width / 2, cursor.Y - height / 2),
                width, height, width * 4, pixels));
        }
    }

    private static CaptureFrame SyntheticFrame()
    {
        var cursor = G02TestSupport.Cursor();
        var virtualBounds = new DisplayGeometryService().GetVirtualBounds();
        const int width = 640, height = 480;
        int left = Math.Clamp(cursor.X - width / 2, virtualBounds.X, Math.Max(virtualBounds.X, virtualBounds.Right - width));
        int top = Math.Clamp(cursor.Y - height / 2, virtualBounds.Y, Math.Max(virtualBounds.Y, virtualBounds.Bottom - height));
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                pixels[offset] = (byte)x;
                pixels[offset + 1] = (byte)y;
                pixels[offset + 2] = (byte)(x + y);
                pixels[offset + 3] = 255;
            }
        return new CaptureFrame(new PixelPoint(left, top), width, height, width * 4, pixels);
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
