using System.IO;
using System.Text.Json;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G02：对自有标准、无边框、工具窗实测 DWM 可见框、GetWindowRect 隐形调整边框与真实阴影像素。
/// 只读取自有夹具窗口与自建纯色背景，不读取用户桌面内容，不移动全局指针。
/// </summary>
public sealed class G02WindowShadowTests
{
    [Fact]
    public async Task OwnedStandardBorderlessAndToolWindowsSeparateVisibleFrameInvisibleBordersAndShadow()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, directory) = G02TestSupport.CreateEvidenceDirectory("window-frames");
        using var process = G02TestSupport.StartFixture("--g02-frames");
        nint backdrop = 0;
        try
        {
            var fixture = await G02TestSupport.ReadFixtureJsonAsync(process, ct);
            Assert.Equal("frames", fixture.GetProperty("mode").GetString());
            backdrop = (nint)fixture.GetProperty("backdrop").GetProperty("handle").GetInt64();
            var backdropRgb = fixture.GetProperty("backdropRgb").EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray();
            var virtualBounds = new DisplayGeometryService().GetVirtualBounds();
            var provider = new GdiCaptureProvider();
            var locator = new Win32WindowLocator();
            var measurements = new List<object>();
            bool shadowDetected = false;

            foreach (string name in new[] { "standard", "borderless", "tool" })
            {
                var info = fixture.GetProperty(name);
                var handle = (nint)info.GetProperty("handle").GetInt64();
                var windowRect = ReadRect(info.GetProperty("windowRect"));
                var dwmFrame = info.GetProperty("dwmFrame").ValueKind == JsonValueKind.Null
                    ? windowRect
                    : ReadRect(info.GetProperty("dwmFrame"));
                Assert.True(dwmFrame.Width > 0 && dwmFrame.Height > 0);
                Assert.True(windowRect.Contains(dwmFrame), $"{name}: GetWindowRect 未包含 DWM 可见框。");

                await G02TestSupport.SettleNativeAsync(ct);
                G02TestSupport.RaiseTopmost(backdrop);
                foreach (string lift in new[] { "standard", "borderless", "tool" })
                    G02TestSupport.RaiseTopmost((nint)fixture.GetProperty(lift).GetProperty("handle").GetInt64());
                await G02TestSupport.SettleNativeAsync(ct);
                var captureBounds = Expand(dwmFrame, 90).Intersect(virtualBounds);
                var frame = await provider.CaptureAsync(new CaptureRequest(captureBounds), ct);
                G02TestSupport.WriteNew(Path.Combine(directory, $"frame-{name}.png"), ImageTransfer.EncodePng(ImageTransfer.ToBitmap(frame)));
                var shadow = MeasureShadow(frame, dwmFrame, backdropRgb);
                shadowDetected |= shadow.Detected;

                var center = new PixelPoint(dwmFrame.X + dwmFrame.Width / 2, dwmFrame.Y + dwmFrame.Height / 2);
                var defaultCandidates = locator.FindCandidates(center);
                var borderCandidates = locator.FindCandidates(center, includeInvisibleBorders: true);
                var defaultCandidate = defaultCandidates.LastOrDefault(c => c.Handle == handle);
                Assert.NotNull(defaultCandidate);
                var borderCandidate = borderCandidates.LastOrDefault(c => c.Handle == handle);
                Assert.NotNull(borderCandidate);
                Assert.Equal(dwmFrame, defaultCandidate.Bounds);
                Assert.Equal(windowRect, borderCandidate.Bounds);

                measurements.Add(new
                {
                    name,
                    handle = handle.ToInt64(),
                    windowRect = new { windowRect.X, windowRect.Y, windowRect.Width, windowRect.Height },
                    dwmFrame = new { dwmFrame.X, dwmFrame.Y, dwmFrame.Width, dwmFrame.Height },
                    dwmAvailable = info.GetProperty("dwmAvailable").GetBoolean(),
                    invisibleBorder = new
                    {
                        left = dwmFrame.X - windowRect.X,
                        top = dwmFrame.Y - windowRect.Y,
                        right = windowRect.Right - dwmFrame.Right,
                        bottom = windowRect.Bottom - dwmFrame.Bottom
                    },
                    defaultCandidateBounds = new { defaultCandidate.Bounds.X, defaultCandidate.Bounds.Y, defaultCandidate.Bounds.Width, defaultCandidate.Bounds.Height },
                    includeBordersCandidateBounds = new { borderCandidate.Bounds.X, borderCandidate.Bounds.Y, borderCandidate.Bounds.Width, borderCandidate.Bounds.Height },
                    shadow
                });
            }

            var conclusions = new
            {
                stage = "G02",
                kind = "自有标准/无边框/工具窗框架与阴影实测",
                evidenceDirectory = directory.Replace('\\', '/'),
                environment = new
                {
                    os = Environment.OSVersion.VersionString,
                    virtualBounds = new { virtualBounds.X, virtualBounds.Y, virtualBounds.Width, virtualBounds.Height },
                    dpi = "PER_MONITOR_AWARE_V2(-4) 物理像素；单屏本机",
                    inputMode = "仅 Win32 窗口创建/SetWindowPos 与 GDI 自有区域采集；未移动全局指针、未注入其他进程"
                },
                measurements,
                conclusions = new
                {
                    defaultCandidateUsesDwmVisibleFrame = true,
                    includeBordersUsesRawWindowRect = true,
                    shadowOutsideVisibleFrame = shadowDetected,
                    limitation = "本机测得阴影位于两个窗口矩形之外；已查阅的边界 API 未提供阴影包围盒，不能据此证明需求无法实现。CAP-004 阴影配置仍缺失；当前仅在可见框与原始窗口矩形之间选择。"
                },
                limitations = new[]
                {
                    "仅本机 Windows 11 单屏 100% 实机；系统关闭阴影或远程桌面时阴影测量可能为 0，本报告不据此断言所有环境。",
                    "标准/无边框/工具窗均为自有原生夹具，不是 PixPin/Snipaste 或第三方应用。",
                    "未执行混合 DPI、多屏负坐标、HDR、Win10；这些保留在 G09。"
                }
            };
            G02TestSupport.WriteJson(Path.Combine(directory, "window-frames.json"), conclusions);
        }
        finally
        {
            G02TestSupport.EmergencyCleanup(process, backdrop);
        }
    }

    private static PixelRect ReadRect(JsonElement element) => new(
        element.GetProperty("x").GetInt32(), element.GetProperty("y").GetInt32(),
        element.GetProperty("width").GetInt32(), element.GetProperty("height").GetInt32());

    private static PixelRect Expand(PixelRect rectangle, int margin) => new(
        rectangle.X - margin, rectangle.Y - margin, rectangle.Width + margin * 2, rectangle.Height + margin * 2);

    private static ShadowMeasure MeasureShadow(CaptureFrame frame, PixelRect visibleFrame, byte[] backdrop)
    {
        var left = Side(frame, visibleFrame, backdrop, 0);
        var right = Side(frame, visibleFrame, backdrop, 1);
        var top = Side(frame, visibleFrame, backdrop, 2);
        var bottom = Side(frame, visibleFrame, backdrop, 3);
        return new ShadowMeasure(
            left.Extent > 0 || right.Extent > 0 || top.Extent > 0 || bottom.Extent > 0,
            left, right, top, bottom);
    }

    private static SideMeasure Side(CaptureFrame frame, PixelRect visibleFrame, byte[] backdrop, int side)
    {
        int margin = 80, extent = 0, strongExtent = 0, maximum = 0;
        for (int distance = 1; distance <= margin; distance++)
        {
            bool any = false, strong = false;
            int start, end, fixedCoordinate;
            bool horizontal = side is 0 or 1;
            if (side == 0) { fixedCoordinate = visibleFrame.X - distance; start = visibleFrame.Y + 10; end = visibleFrame.Bottom - 10; }
            else if (side == 1) { fixedCoordinate = visibleFrame.Right - 1 + distance; start = visibleFrame.Y + 10; end = visibleFrame.Bottom - 10; }
            else if (side == 2) { fixedCoordinate = visibleFrame.Y - distance; start = visibleFrame.X + 10; end = visibleFrame.Right - 10; }
            else { fixedCoordinate = visibleFrame.Bottom - 1 + distance; start = visibleFrame.X + 10; end = visibleFrame.Right - 10; }
            if (horizontal && (fixedCoordinate < frame.Bounds.X || fixedCoordinate >= frame.Bounds.Right)) break;
            if (!horizontal && (fixedCoordinate < frame.Bounds.Y || fixedCoordinate >= frame.Bounds.Bottom)) break;
            for (int variable = start; variable < end; variable++)
            {
                int x = horizontal ? fixedCoordinate : variable;
                int y = horizontal ? variable : fixedCoordinate;
                if (x < frame.Bounds.X || x >= frame.Bounds.Right || y < frame.Bounds.Y || y >= frame.Bounds.Bottom) continue;
                var pixel = frame.GetPixel(new PixelPoint(x, y));
                int delta = Math.Max(Math.Abs(pixel.R - backdrop[0]), Math.Max(Math.Abs(pixel.G - backdrop[1]), Math.Abs(pixel.B - backdrop[2])));
                maximum = Math.Max(maximum, delta);
                any |= delta >= 1;
                strong |= delta >= 6;
            }
            if (any) extent = distance;
            if (strong) strongExtent = distance;
        }
        return new SideMeasure(extent, strongExtent, maximum);
    }

    private sealed record ShadowMeasure(bool Detected, SideMeasure Left, SideMeasure Right, SideMeasure Top, SideMeasure Bottom);
    private sealed record SideMeasure(int Extent, int StrongExtent, int MaximumDelta);
}
