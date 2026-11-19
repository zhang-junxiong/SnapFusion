using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G02：大量与深层子窗口下的候选枚举成本、实际覆盖层候选就绪时间，以及候选上限行为。
/// 夹具为自有独立进程；只平移自有窗口到当前指针下，不移动全局指针。
/// </summary>
public sealed class G02WindowEnumerationCostTests
{
    [Fact]
    public async Task BulkChildWindowsReportEnumerationCostAndKeepTopLevelCandidate()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await RunScenarioAsync("bulk-2000", ["--g02-bulk=2000"], ct, log);
    }

    [Fact]
    public async Task DeepChildChainReportsEnumerationCostAndKeepsTopLevelCandidate()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = helper is null ? null : helper.WriteLine;
        await RunScenarioAsync("deep-48", ["--g02-deep=48"], ct, log);
    }

    [Fact]
    public async Task OwnedNestingProbeRecordsTheObservedCreationLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, directory) = G02TestSupport.CreateEvidenceDirectory("deep-60-limit");
        using var process = G02TestSupport.StartFixture("--g02-deep=60");
        string? error = null;
        try
        {
            string? line = await process.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
            error = await process.StandardError.ReadToEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Null(line);
            await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("level 49", error, StringComparison.Ordinal);
            G02TestSupport.WriteJson(Path.Combine(directory, "nesting-limit.json"), new
            {
                stage = "G02",
                kind = "Windows 子窗口嵌套上限",
                requestedDepth = 60,
                exitCode = process.ExitCode,
                stderr = error,
                conclusion = "自有 Win32 子窗口链在第 50 层创建失败（ERROR_INVALID_PARAMETER 87）；本机未构造出 256 层祖先链；此样本不证明所有 Windows 版本的通用上限。"
            });
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            GC.KeepAlive(error);
        }
    }

    private static async Task RunScenarioAsync(string tag, string[] fixtureArguments, CancellationToken ct, Action<string>? log)
    {
        var (_, directory) = G02TestSupport.CreateEvidenceDirectory(tag);
        using var process = G02TestSupport.StartFixture(fixtureArguments);
        nint parent = 0;
        CaptureOverlayWindow? overlay = null;
        try
        {
            var fixture = await G02TestSupport.ReadFixtureJsonAsync(process, ct);
            parent = (nint)fixture.GetProperty("parent").GetProperty("handle").GetInt64();
            var target = (nint)fixture.GetProperty("target").GetProperty("handle").GetInt64();
            var point = new PixelPoint(fixture.GetProperty("point").GetProperty("x").GetInt32(),
                fixture.GetProperty("point").GetProperty("y").GetInt32());
            var pointer = G02TestSupport.Cursor();
            var virtualBounds = new DisplayGeometryService().GetVirtualBounds();
            // Keep the fixture away from the taskbar without moving the user's pointer.
            // The real overlay clamps an out-of-frame pointer to its frozen frame edge.
            int inset = Math.Min(200, Math.Min(virtualBounds.Width, virtualBounds.Height) / 4);
            var safeBounds = new PixelRect(virtualBounds.X + inset, virtualBounds.Y + inset,
                virtualBounds.Width - 2 * inset, virtualBounds.Height - 2 * inset);
            var measurePoint = new PixelPoint(Math.Clamp(pointer.X, safeBounds.X, safeBounds.Right - 1),
                Math.Clamp(pointer.Y, safeBounds.Y, safeBounds.Bottom - 1));
            G02TestSupport.MoveOwnedWindowUnderCursor(parent, target, measurePoint);
            // Activate only our fixture; a foreground always-on-top tool may otherwise stay above it.
            G02TestSupport.SetForegroundWindow(parent);
            var topWindow = await G02TestSupport.EnsureOwnedTopWindowAsync(parent, measurePoint, process.Id, ct);
            Assert.Equal(pointer, G02TestSupport.Cursor());
            log?.Invoke($"G02 {tag}：measurePoint=({measurePoint.X},{measurePoint.Y}) parent={parent} topWindow={topWindow} fixturePid={process.Id}；cursor=({pointer.X},{pointer.Y}) 保持不动");

            var locator = new Win32WindowLocator();
            var direct = new List<double>(5);
            int directCount = 0;
            for (int i = 0; i < 5; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                var found = locator.FindCandidates(measurePoint);
                stopwatch.Stop();
                direct.Add(stopwatch.Elapsed.TotalMilliseconds);
                directCount = found.Count;
                Assert.Contains(found, c => c.Handle == target);
                Assert.Contains(found, c => c.Handle == parent);
                Assert.All(found, c =>
                {
                    G02TestSupport.GetWindowThreadProcessId(c.Handle, out uint pid);
                    Assert.NotEqual((uint)Environment.ProcessId, pid);
                });
            }

            var parentBounds = G02TestSupport.WindowRect(parent);
            var captureBounds = CaptureBoundsAround(measurePoint, virtualBounds).Intersect(parentBounds).Intersect(safeBounds);
            Assert.True(parentBounds.Contains(captureBounds));
            Assert.True(captureBounds.Contains(measurePoint));
            Assert.Equal(measurePoint, new PixelPoint(Math.Clamp(pointer.X, captureBounds.X, captureBounds.Right - 1),
                Math.Clamp(pointer.Y, captureBounds.Y, captureBounds.Bottom - 1)));
            var frozen = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(captureBounds), ct);
            Assert.Equal(captureBounds, frozen.Bounds);

            double overlayMilliseconds = 0;
            int overlayCount = 0, overlayIndex = 0;
            bool topInOverlay = false, targetInOverlay = false;
            await G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
            {
                var stopwatch = Stopwatch.StartNew();
                overlay = new CaptureOverlayWindow(frozen);
                try
                {
                    var selected = overlay.SelectAsync();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await G02TestSupport.UntilAsync(() => overlay.IsLoaded, token);
                    nint handle = new WindowInteropHelper(overlay).Handle;
                    Assert.NotEqual((nint)0, handle);
                    G02TestSupport.PostMessage(handle, G02TestSupport.WmMousemove, 0,
                        G02TestSupport.MakeLParam(3, Math.Max(1, captureBounds.Height - 3)));
                    await G02TestSupport.UntilAsync(() => overlay.CandidateSnapshot.Any(c => c.Handle == target), token, 10);
                    overlayMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                    var snapshot = overlay.CandidateSnapshot;
                    overlayCount = snapshot.Count;
                    overlayIndex = overlay.CandidateIndex;
                    topInOverlay = snapshot.Any(c => c.Handle == parent);
                    targetInOverlay = snapshot.Any(c => c.Handle == target);
                    Assert.All(snapshot, c =>
                    {
                        G02TestSupport.GetWindowThreadProcessId(c.Handle, out uint pid);
                        Assert.NotEqual((uint)Environment.ProcessId, pid);
                    });
                    Assert.True(topInOverlay && targetInOverlay);
                    Assert.Equal(directCount, overlayCount);
                    Assert.Null(overlay.CandidateError);
                    Assert.Equal(pointer, G02TestSupport.Cursor());
                    Assert.True(overlayCount is > 0 and <= 64);
                    G02TestSupport.SendKey(handle, G02TestSupport.VkEscape);
                    Assert.Null(await selected.WaitAsync(TimeSpan.FromSeconds(3), token));
                    Assert.False(G02TestSupport.IsWindow(handle));
                }
                finally { overlay?.Close(); }
            }, ct, log, 30);

            G02TestSupport.WriteJson(Path.Combine(directory, "enumeration-cost.json"), new
            {
                stage = "G02",
                kind = tag,
                evidenceDirectory = directory.Replace('\\', '/'),
                environment = new
                {
                    os = Environment.OSVersion.VersionString,
                    virtualBounds = new { virtualBounds.X, virtualBounds.Y, virtualBounds.Width, virtualBounds.Height },
                    inputMode = "自有夹具进程 + 只读 GetCursorPos + SetWindowPos(0x0015) 平移及 SetForegroundWindow 激活自有窗口；" +
                        "覆盖层仅接收本应用 HWND 的 PostMessage(Esc/WM_MOUSEMOVE)；未移动全局指针、未注入其他进程。"
                },
                fixture = new
                {
                    mode = fixture.GetProperty("mode").GetString(),
                    requested = fixture.TryGetProperty("requested", out var requested) ? requested.GetInt32() : 0,
                    depth = fixture.TryGetProperty("depth", out var depth) ? depth.GetInt32() : 0,
                    parent = parent.ToInt64(),
                    target = target.ToInt64(),
                    fixturePoint = new { point.X, point.Y },
                    measurePoint = new { measurePoint.X, measurePoint.Y },
                    cursor = new { pointer.X, pointer.Y }
                },
                directFindCandidates = new
                {
                    samplesMs = direct.ToArray(),
                    candidateCount = directCount,
                    queryPoint = "自有夹具 measurePoint（顶层窗口为目标父窗口）"
                },
                overlay = new
                {
                    candidateReadyMs = overlayMilliseconds,
                    captureBounds,
                    pointerClampedToFrame = pointer != measurePoint,
                    candidateCount = overlayCount,
                    candidateIndex = overlayIndex,
                    fixtureTargetPresent = topInOverlay && targetInOverlay,
                    takeLimit = 64,
                    queryPoint = "真实光标按冻结帧边界 clamp 至 measurePoint；夹具位于该点，断言目标与顶层候选均存在、列表数量与直接枚举一致"
                },
                limitations = new[]
                {
                    "候选查询在后台 Task.Run 执行，覆盖层 UI 不阻塞；候选就绪时间包含 WPF 覆盖层创建/首次布局，不等于单纯枚举耗时。",
                    "夹具为本机自有原生窗口，不代表第三方复杂应用；未执行真实物理鼠标/热键、混合 DPI、多屏或 Win10。",
                    "祖先链深度上限 256 与界面候选上限 64 均为既有实现；本测试只量化并检查顶层窗口不被上限静默丢弃。"
                }
            });
            log?.Invoke($"G02 {tag}：直接枚举 {string.Join(", ", direct.Select(x => x.ToString("F2")))} ms，候选 {directCount}；覆盖层候选就绪 {overlayMilliseconds:F1} ms，列表 {overlayCount}，夹具目标存在={topInOverlay && targetInOverlay}");
        }
        finally
        {
            G02TestSupport.EmergencyCleanup(process, parent);
        }
    }

    private static PixelRect CaptureBoundsAround(PixelPoint pointer, PixelRect virtualBounds)
    {
        int width = Math.Min(320, virtualBounds.Width), height = Math.Min(240, virtualBounds.Height);
        int left = Math.Clamp(pointer.X - width / 2, virtualBounds.X, Math.Max(virtualBounds.X, virtualBounds.Right - width));
        int top = Math.Clamp(pointer.Y - height / 2, virtualBounds.Y, Math.Max(virtualBounds.Y, virtualBounds.Bottom - height));
        var bounds = new PixelRect(left, top, width, height);
        Assert.True(bounds.Contains(pointer));
        return bounds;
    }
}
