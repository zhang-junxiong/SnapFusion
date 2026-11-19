using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G02：延时/弹窗策略、取色与屏幕边缘、放大镜小帧，以及受限/HDR 固定提示的可理解反馈。
/// 不伪造 HDR 或受保护内容检测；无法验证的硬件项如实记录。
/// </summary>
public sealed class G02CaptureExtrasTests
{
    [Fact]
    public async Task TinyEdgeFrameKeepsColourPickMagnifierAndPixelSelectionInside()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("edge-colour");
            var virtualBounds = new DisplayGeometryService().GetVirtualBounds();
            var origin = new PixelPoint(virtualBounds.X, virtualBounds.Y);
            const int width = 5, height = 5;
            byte[] pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int offset = (y * width + x) * 4;
                    pixels[offset] = (byte)(x * 40);
                    pixels[offset + 1] = (byte)(y * 40);
                    pixels[offset + 2] = (byte)(x * 20 + y * 20);
                    pixels[offset + 3] = 255;
                }
            var frame = new CaptureFrame(origin, width, height, width * 4, pixels);
            var overlay = new CaptureOverlayWindow(frame, magnifierScale: 24, pickColor: true);
            try
            {
                var selected = overlay.SelectAsync();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual((nint)0, handle);
                var initial = Assert.IsType<PixelRect>(overlay.SelectedBounds);
                Assert.Equal(1, initial.Width);
                Assert.Equal(1, initial.Height);
                Assert.True(frame.Bounds.Contains(initial.Origin));
                G02TestSupport.SendKey(handle, G02TestSupport.VkRight);
                G02TestSupport.SendKey(handle, G02TestSupport.VkDown);
                var expected = new PixelRect(Math.Min(initial.X + 1, frame.Bounds.Right - 1),
                    Math.Min(initial.Y + 1, frame.Bounds.Bottom - 1), 1, 1);
                await G02TestSupport.UntilAsync(() => overlay.SelectedBounds == expected, token);
                var color = frame.GetPixel(expected.Origin);
                Assert.Contains(Descendants<TextBlock>(overlay), text => text.Text.Contains(color.Hex, StringComparison.Ordinal));
                G02TestSupport.SendKey(handle, G02TestSupport.VkReturn);
                var result = await selected.WaitAsync(TimeSpan.FromSeconds(3), token);
                Assert.NotNull(result);
                Assert.Equal(expected, result.Bounds);
                Assert.Equal(color, result.GetPixel(result.Origin));
                G02TestSupport.WriteJson(Path.Combine(directory, "edge-colour.json"), new
                {
                    stage = "G02",
                    kind = "屏幕边缘 5×5 冻结帧取色/倍率/方向键",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    origin = new { origin.X, origin.Y },
                    magnifierScale = 24,
                    expected,
                    hex = color.Hex,
                    confirmationOnePixel = true,
                    inputMode = "覆盖层构造 + 原生 WM_KEYDOWN/WM_KEYUP；未移动全局指针、未读取用户桌面。",
                    limitation = "帧为合成 5×5 像素，仅验证边缘钳制与取色路径，不是 4K/200% 或真实吸管硬件验收。"
                });
                log?.Invoke($"G02 边缘取色：{color.Hex} @ ({expected.X},{expected.Y})");
            }
            finally { overlay.Close(); }
        }, ct, log);
    }

    [Fact]
    public async Task AllBlackFrameAddsAnUnderstandableOverlayWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("all-black-warning");
            var origin = G02TestSupport.Cursor();
            const int size = 64;
            byte[] pixels = new byte[size * size * 4];
            for (int offset = 3; offset < pixels.Length; offset += 4) pixels[offset] = 255;
            var frame = new CaptureFrame(new PixelPoint(origin.X - size / 2, origin.Y - size / 2), size, size, size * 4, pixels,
                [new CaptureWarning(CaptureWarningCode.AllBlackFrame, "截图全部为黑色：可能是黑色画面、受保护内容或桌面会话不可用，请核对。")]);
            var overlay = new CaptureOverlayWindow(frame);
            try
            {
                var selected = overlay.SelectAsync();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(overlay).Handle;
                Assert.Contains(Descendants<TextBlock>(overlay), text => text.Text.Contains("当前截图全黑", StringComparison.Ordinal));
                G02TestSupport.SendKey(handle, G02TestSupport.VkEscape);
                Assert.Null(await selected.WaitAsync(TimeSpan.FromSeconds(3), token));
                G02TestSupport.WriteJson(Path.Combine(directory, "all-black-warning.json"), new
                {
                    stage = "G02",
                    kind = "全黑帧可理解提示",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    warningVisible = true,
                    limitation = "使用合成全黑帧触发 AllBlackFrame；真实受保护内容/黑屏场景未执行，不能据此宣称硬件检测通过。"
                });
                log?.Invoke("G02 全黑帧：覆盖层显示可理解提示");
            }
            finally { overlay.Close(); }
        }, ct, log);
    }

    [Fact]
    public async Task ProviderAlwaysExplainsColorAndProtectedContentLimitsWithoutClaimingHdrDetection()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        var (_, directory) = G02TestSupport.CreateEvidenceDirectory("provider-warnings");
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var fixture = new Window
            {
                Width = 120, Height = 80, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                Left = 200, Top = 200, Background = Brushes.White
            };
            try
            {
                fixture.Show();
                await G02TestSupport.Settle(token);
                nint handle = new WindowInteropHelper(fixture).Handle;
                G02TestSupport.RaiseTopmost(handle);
                await G02TestSupport.Settle(token);
                var bounds = G02TestSupport.WindowRect(handle);
                var frame = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(bounds), token);
                Assert.Contains(frame.Warnings, warning => warning.Code == CaptureWarningCode.ColorFidelityLimited);
                Assert.Contains(frame.Warnings, warning => warning.Code == CaptureWarningCode.ProtectedContentMayBeMissing);
                Assert.DoesNotContain(frame.Warnings, warning => warning.Code == CaptureWarningCode.AllBlackFrame);
                G02TestSupport.WriteJson(Path.Combine(directory, "provider-warnings.json"), new
                {
                    stage = "G02",
                    kind = "GDI 8 位 SDR/受保护内容固定提示",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    warnings = frame.Warnings.Select(warning => new { code = warning.Code.ToString(), warning.Message }).ToArray(),
                    limitation = "提示为固定说明，不是 HDR/受保护内容检测结论；未执行 HDR、RDP 或 DRM 场景。"
                });
                log?.Invoke("G02 受限提示：GDI 警告存在且未伪造 HDR 检测");
            }
            finally { fixture.Close(); }
        }, ct, log);
    }

    [Fact]
    public async Task CountdownStaysNonActivatingAndAnOwnedPopupAppearsInTheFrozenCapture()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var (_, directory) = G02TestSupport.CreateEvidenceDirectory("countdown-popup");
            var countdown = new CaptureCountdownWindow(3);
            Window? popup = null;
            try
            {
                var elapsed = Stopwatch.StartNew();
                var finished = countdown.WaitAsync(token);
                await Task.Delay(300, token);
                Assert.True(countdown.IsVisible);
                Assert.False(countdown.IsActive);
                Assert.False(countdown.ShowActivated);
                popup = new Window
                {
                    Width = 120, Height = 80, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                    Left = 240, Top = 240, Background = new SolidColorBrush(Color.FromRgb(20, 160, 80))
                };
                popup.Show();
                bool popupDidNotActivate = !popup.IsActive;
                Assert.True(popupDidNotActivate);
                Assert.False(countdown.IsActive);
                Assert.True(await finished.WaitAsync(TimeSpan.FromSeconds(6), token));
                Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(3));
                nint popupHandle = new WindowInteropHelper(popup).Handle;
                G02TestSupport.RaiseTopmost(popupHandle);
                await G02TestSupport.Settle(token);
                var popupBounds = G02TestSupport.WindowRect(popupHandle);
                var capture = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(popupBounds), token);
                var center = new PixelPoint(popupBounds.X + popupBounds.Width / 2, popupBounds.Y + popupBounds.Height / 2);
                Assert.Equal(new PixelColor(20, 160, 80, 255), capture.GetPixel(center));
                G02TestSupport.WriteJson(Path.Combine(directory, "countdown-popup.json"), new
                {
                    stage = "G02",
                    kind = "延时期间弹出窗口与冻结采集",
                    evidenceDirectory = directory.Replace('\\', '/'),
                    delaySeconds = 3,
                    popupDidNotActivate,
                    countdownNonActivating = true,
                    popupCaptured = true,
                    inputMode = "CaptureCountdownWindow + 自有 WPF 弹出窗口 + GDI 自有区域采集；未使用物理菜单。",
                    limitation = "自有弹出窗口不是系统菜单；真实菜单/右键菜单捕获策略仍待人工执行。3/5/10 秒与取消由 CaptureExtrasTests 覆盖。"
                });
                log?.Invoke("G02 延时：非激活倒计时期间自有弹窗可显示并被冻结采集");
            }
            finally
            {
                countdown.Close();
                popup?.Close();
            }
        }, ct, log);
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
}
