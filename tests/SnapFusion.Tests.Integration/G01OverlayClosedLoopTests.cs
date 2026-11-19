using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Integration;

/// <summary>
/// G01 闭环专项：覆盖层「异步候选 → Tab 循环 → 确认 → 冻结像素导出」与 Esc 取消/资源释放。
/// 沿用 FrozenWindowCaptureTests 的 STA + Dispatcher + PostMessage + Settle 模板；
/// 只读 GetCursorPos，用 SetWindowPos 平移自有夹具窗口到当前物理指针下，绝不移动全局指针。
/// 本专项只作为 G01 限定范围的证据，不等于 CAP-004 / G01 / 正式发布通过。
/// </summary>
public sealed class G01OverlayClosedLoopTests
{
    private const uint SwpNosize = 0x0001;
    private const uint SwpNozorder = 0x0004;
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpMoveOwnedWindow = SwpNosize | SwpNozorder | SwpNoactivate; // 0x0015
    private const uint WmKeydown = 0x0100;
    private const uint WmKeyup = 0x0101;
    private const uint WmClose = 0x0010;
    private const uint WmMousemove = 0x0200;
    private const int VkTab = 0x09;
    private const int VkReturn = 0x0D;
    private const int VkEscape = 0x1B;
    private const string EvidenceVariable = "SNAPFUSION_G01_EVIDENCE_DIR";

    private const string InputMode =
        "仅 PostMessage 原生窗口消息（WM_KEYDOWN / WM_KEYUP / WM_MOUSEMOVE，仅本应用覆盖层 HWND）+ " +
        "SetWindowPos(0x0015) 平移自有夹具窗口；只读 GetCursorPos，前后一致证明未移动全局指针；" +
        "未使用 SetCursorPos / SendInput / mouse_event / UIAutomation 全局输入，不注入其他进程。" +
        "WM_MOUSEMOVE 仅用于把 WPF 命中测试移出覆盖层工具栏，使既有 pointerTimer 正常触发候选查询，" +
        "不冒充真实物理鼠标、不改变全局指针与候选查询点。";

    private const string HiddenWindows =
        "本轮未执行工作台/管理窗隐藏（完整入口属 G02）；本轮实际创建的自有窗口为：覆盖层 1 个 HWND + " +
        "独立夹具进程 5 个 HWND；覆盖层为 Topmost 且覆盖冻结区域，已通过 PID 排除机制不入候选。" +
        "未宣称完整入口清单已验证。";

    private const string Limitations =
        "仅矩形命中，非逐像素遮挡证明；未执行真实混合 DPI/多屏/Win10/HDR；未使用真实物理鼠标与全局热键；" +
        "CAP-004 阴影边缘语义留 G02、不删需求；不宣称 NFR-003 完成、不删 Windows 10 目标；" +
        "历史证据 artifacts/M8/window-occlusion-before.log（2 FAIL）、window-occlusion-after.log（5 PASS/766ms）、" +
        "window-occlusion-trx/*.trx、artifacts/M8/rc60-full-cursor/ 与 " +
        "artifacts/packages/SnapFusion-0.8.0-rc.60-win-x64.zip（155,612,908 bytes，SHA256 与交接文档一致）" +
        "完整存在并已核实，本轮未重建、未覆盖；T01–T06/T14 仅回归参考；" +
        "专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布。";

    // ------------------------------------------------------------------
    // 三个 [Fact]：确认闭环 / Esc 取消与资源释放 / 零偏移映射定向用例
    // ------------------------------------------------------------------

    [Fact]
    public async Task OverlayClosedLoopExcludesOwnHandlesCyclesCandidatesAndExportsFrozenPixels()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = null;
        if (helper is not null) log = message => helper.WriteLine(message);
        await RunOnStaDispatcherAsync(ConfirmClosedLoopAsync, ct, log);
    }

    [Fact]
    public async Task OverlayEscapeProducesNoOutputAndReleasesHandles()
    {
        var ct = TestContext.Current.CancellationToken;
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = null;
        if (helper is not null) log = message => helper.WriteLine(message);
        await RunOnStaDispatcherAsync(CancelClosedLoopAsync, ct, log);
    }

    [Fact]
    public async Task NativeZeroOffsetMappingKeepsForegroundBranchWithoutFalseNegatives()
    {
        var helper = TestContext.Current.TestOutputHelper;
        Action<string>? log = null;
        if (helper is not null) log = message => helper.WriteLine(message);
        await ZeroOffsetMappingProbeAsync(TestContext.Current.CancellationToken, log);
    }

    // ------------------------------------------------------------------
    // 确认闭环主体（A-1 ～ A-14、A-16；A-15 由取消用例覆盖）
    // ------------------------------------------------------------------

    private static async Task ConfirmClosedLoopAsync(CancellationToken ct, Action<string>? log)
    {
        var (root, directory) = CreateEvidenceDirectory("closed-loop-confirm");
        using var process = Process.Start(CreateFixtureStartInfo(rtl: false))
            ?? throw new InvalidOperationException("独立自有进程夹具未启动。");
        nint parent = 0, child = 0, nested = 0, front = 0, frontNested = 0;
        CaptureOverlayWindow? overlay = null;
        nint overlayHandle = 0;
        try
        {
            var fixture = await ReadFixtureAsync(process, ct);
            parent = fixture.Parent;
            child = fixture.Child;
            nested = fixture.Nested;
            front = fixture.Front;
            frontNested = fixture.FrontNested;
            Assert.Equal(process.Id, fixture.Pid); // 证明夹具是独立进程
            log?.Invoke($"G01 确认闭环：夹具 pid={fixture.Pid}，证据目录 {directory}");

            // ① 只读当前物理指针，平移自有窗口使 frontNested 中心落在指针下（绝不移动全局指针）。
            var geometry = new DisplayGeometryService();
            var virtualBounds = geometry.GetVirtualBounds();
            var displays = geometry.GetDisplays();
            var pointer = await PlaceOwnedWindowUnderStableCursorAsync(parent, frontNested, ct);

            // Restrict every captured pixel to the owned fixture, including near screen edges.
            var captureBounds = OwnedCaptureBounds(parent, pointer, virtualBounds);
            Assert.True(captureBounds.Contains(pointer));
            var frozen = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(captureBounds), ct);
            Assert.Equal(captureBounds, frozen.Bounds);
            Assert.DoesNotContain(frozen.Warnings, w => w.Code == CaptureWarningCode.AllBlackFrame);
            byte[] frozenBytes = frozen.Bgra32.ToArray();
            AssertSolidFrame(frozen, new PixelColor(255, 0, 0, 255));
            Assert.NotEqual((nint)0, SendMessageTimeout(parent, 0x8001, 0, 0, 2, 1000, out var changed));
            Assert.Equal((nint)1, changed);
            await Settle(ct);
            var liveBeforeOverlay = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(captureBounds), ct);
            AssertSolidFrame(liveBeforeOverlay, new PixelColor(0, 255, 0, 255));
            Assert.False(frozenBytes.SequenceEqual(liveBeforeOverlay.Bgra32));

            using var observationProcess = Process.GetCurrentProcess();
            int handleCountBefore = observationProcess.HandleCount;
            long managedBytesBefore = GC.GetTotalMemory(true);

            // ③ 覆盖层Loaded 后首次 RefreshPointer 即异步查询候选（无需移动指针）。
            overlay = new CaptureOverlayWindow(frozen);
            var selected = overlay.SelectAsync();
            await Settle(ct);
            overlayHandle = new WindowInteropHelper(overlay).Handle;
            Assert.NotEqual((nint)0, overlayHandle);

            // 仅向本应用覆盖层 HWND 投递一条原生 WM_MOUSEMOVE，把 WPF 命中测试移出工具栏，
            // 保证既有 pointerTimer 的候选查询条件（!toolbar.IsMouseOver）确定成立。
            // 不改变全局物理指针，也不改变 cursor（由 GetCursorPos 决定）。
            PostMessage(overlayHandle, WmMousemove, 0, MakeLParam(3, Math.Max(1, captureBounds.Height - 3)));
            await Settle(ct);
            await UntilAsync(() => overlay.CandidateSnapshot.Count > 0, ct);

            var snapshot = overlay.CandidateSnapshot;

            // A-1：覆盖层主窗口不入候选。
            Assert.DoesNotContain(snapshot, c => c.Handle == overlayHandle);
            // A-2：全部同进程 PID 的 HWND 均不入候选（比 A-1 更强）。
            Assert.All(snapshot, c =>
            {
                GetWindowThreadProcessId(c.Handle, out uint pid);
                Assert.NotEqual((uint)Environment.ProcessId, pid);
            });
            // A-3：被前景兄弟 front 遮挡的 child / nested 已排除。
            Assert.DoesNotContain(snapshot, c => c.Handle == child || c.Handle == nested);
            // A-4：前景可见分支保留。
            Assert.Contains(snapshot, c => c.Handle == frontNested);
            Assert.Contains(snapshot, c => c.Handle == front);
            Assert.Contains(snapshot, c => c.Handle == parent);
            // A-5：候选已裁到冻结帧内。
            Assert.All(snapshot, c => Assert.Equal(c.Bounds, c.Bounds.Intersect(frozen.Bounds)));
            // A-8（说明性）：Tab 在 selectionFromWindow==false 时只改 index、不改选区，属既有正常行为。
            Assert.Null(overlay.SelectedBounds);
            // 降级静态审查 + 诊断属性「只读副本」语义（实际异常注入触发见 review.json，标「未执行」，不伪造）。
            Assert.Null(overlay.CandidateError);
            var snapshotAgain = overlay.CandidateSnapshot;
            Assert.NotSame(snapshot, snapshotAgain);

            // ④ 5 次 FindCandidates 耗时 / 候选数（P1-3 量化），并复核同进程排除与前景分支。
            var locator = new Win32WindowLocator();
            var timings = new double[5];
            var counts = new int[5];
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                var found = locator.FindCandidates(pointer);
                sw.Stop();
                timings[i] = sw.Elapsed.TotalMilliseconds;
                counts[i] = found.Count;
                Assert.Contains(found, c => c.Handle == frontNested);
                Assert.DoesNotContain(found, c => c.Handle == child || c.Handle == nested);
                Assert.DoesNotContain(found, c => c.Handle == overlayHandle);
                Assert.All(found, c =>
                {
                    GetWindowThreadProcessId(c.Handle, out uint pid);
                    Assert.NotEqual((uint)Environment.ProcessId, pid);
                });
            }

            // ⑤ Tab 循环 N 次回绕（用实际 N，不固化排序规则）+ 两帧 PNG 视觉反馈证据。
            int n = overlay.CandidateSnapshot.Count;
            Assert.True(n >= 2, $"候选数 {n} 少于 2，无法验证循环切换。");
            await Settle(ct);
            byte[] tab0 = CaptureVisual(overlay, directory, "tab-0.png");
            int startIndex = overlay.CandidateIndex;
            var indices = new List<int>(n);
            byte[] tab1 = Array.Empty<byte>();
            bool tab1Captured = false;
            for (int i = 0; i < n; i++)
            {
                int prev = overlay.CandidateIndex;
                SendKey(overlayHandle, VkTab);
                await UntilAsync(() => overlay.CandidateIndex == (prev + 1) % n, ct);
                indices.Add(overlay.CandidateIndex);
                if (!tab1Captured)
                {
                    await Settle(ct);
                    tab1 = CaptureVisual(overlay, directory, "tab-1.png");
                    tab1Captured = true;
                }
            }
            Assert.Equal(startIndex, indices[^1]); // 第 N 次回绕到起点
            // A-7：两帧 PNG 字节不全等（高亮框 / 「窗口 k/N」文字变化）。
            Assert.False(tab0.SequenceEqual(tab1), "两次 Tab 渲染的 PNG 字节完全相同，缺少当前候选视觉反馈。");
            // A-9：Tab 期间不重新冻结、不改变物理指针。
            Assert.True(GetCursorPos(out var rawCursorAfterTab));
            Assert.True(pointer == new PixelPoint(rawCursorAfterTab.X, rawCursorAfterTab.Y),
                $"物理指针在 Tab 期间被外部移动：起点 {pointer}，当前 ({rawCursorAfterTab.X},{rawCursorAfterTab.Y})；" +
                "本测试从不移动全局指针，该变化属于外部环境，须在静止指针的专用会话复核。");
            Assert.Equal<byte>(frozenBytes, frozen.Bgra32);
            // A-10：候选切换后复验，不得把被遮挡项或自家窗口带入列表。
            var afterTab = overlay.CandidateSnapshot;
            Assert.DoesNotContain(afterTab, c => c.Handle == child || c.Handle == nested);
            Assert.DoesNotContain(afterTab, c => c.Handle == overlayHandle);
            Assert.All(afterTab, c =>
            {
                GetWindowThreadProcessId(c.Handle, out uint pid);
                Assert.NotEqual((uint)Environment.ProcessId, pid);
            });

            // ⑥ 确认闭环：从冻结帧裁切，逐字节一致。
            SendKey(overlayHandle, VkReturn);
            var result = await selected.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.NotNull(result);
            Assert.Equal(result.Bounds, overlay.SelectedBounds!.Value);
            var expected = frozen.Crop(result.Bounds);
            Assert.Equal<byte>(expected.Bgra32, result.Bgra32);
            AssertSolidFrame(result, new PixelColor(255, 0, 0, 255));
            await Settle(ct);
            var liveAfterOverlay = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(result.Bounds), ct);
            AssertSolidFrame(liveAfterOverlay, new PixelColor(0, 255, 0, 255));
            Assert.False(result.Bgra32.SequenceEqual(liveAfterOverlay.Bgra32));

            // ⑦ 导出 PNG：编码前 / 回读后两段逐字节比对（不放宽容差、不忽略 alpha、不只比 RGB）。
            var bitmap = ImageTransfer.ToBitmap(result);
            int stride = checked(bitmap.PixelWidth * 4);
            var before = new byte[checked(stride * bitmap.PixelHeight)];
            bitmap.CopyPixels(before, stride, 0);
            byte[] png = ImageTransfer.EncodePng(bitmap);
            await WriteNewAsync(Path.Combine(directory, "confirm.png"), png, ct);
            string sha = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
            await WriteNewTextAsync(Path.Combine(directory, "sha256.txt"), sha + "  confirm.png" + Environment.NewLine, ct);
            var roundtrip = ImageTransfer.LoadPng(png);
            Assert.Equal(bitmap.Format, roundtrip.Format);
            Assert.Equal(bitmap.PixelWidth, roundtrip.PixelWidth);
            Assert.Equal(bitmap.PixelHeight, roundtrip.PixelHeight);
            int roundtripStride = checked(roundtrip.PixelWidth * 4);
            Assert.Equal(stride, roundtripStride);
            var after = new byte[checked(roundtripStride * roundtrip.PixelHeight)];
            roundtrip.CopyPixels(after, roundtripStride, 0);
            Assert.Equal<byte>(before, after);

            // A-14：确认后覆盖层 HWND 释放。
            Assert.False(IsWindow(overlayHandle));

            // ⑧ 主动销毁夹具，量化资源释放（A-16）。
            await CloseFixtureAsync(process, parent, ct);
            Assert.Equal(0, process.ExitCode);
            bool allReleased = !IsWindow(parent) && !IsWindow(child) && !IsWindow(nested)
                               && !IsWindow(front) && !IsWindow(frontNested);
            Assert.True(allReleased, "夹具 5 个 HWND 未全部释放。");
            observationProcess.Refresh();
            int handleCountAfter = observationProcess.HandleCount;
            long managedBytesAfter = GC.GetTotalMemory(true);

            // ⑨ closed-loop.json（新目录、FileMode.CreateNew，不覆盖任何旧证据）。
            var report = new
            {
                stage = "G01",
                baselineHead = "362c87c",
                wipHead = "8b5934f",
                evidenceDirectory = directory.Replace('\\', '/'),
                projectRoot = root.Replace('\\', '/'),
                environment = new
                {
                    os = Environment.OSVersion.VersionString,
                    screens = displays.Count,
                    virtualBounds = new { x = virtualBounds.X, y = virtualBounds.Y, width = virtualBounds.Width, height = virtualBounds.Height },
                    dpi = "PER_MONITOR_AWARE_V2(-4) 物理像素（DpiAwarenessScope）；真实混合 DPI/多屏未执行",
                    inputMode = InputMode
                },
                fixture = new
                {
                    pid = fixture.Pid,
                    handles = new[] { parent.ToInt64(), child.ToInt64(), nested.ToInt64(), front.ToInt64(), frontNested.ToInt64() },
                    overlap = true,
                    rtl = false,
                    exitCode = process.ExitCode,
                    allHandlesReleased = allReleased
                },
                candidates = new
                {
                    count = n,
                    handles = snapshot.Select(c => c.Handle.ToInt64()).ToArray(),
                    excludedOwnHandles = true,
                    excludedOccluded = true,
                    takeLimit = 64,
                    orderAssertion = "none（Q1：不固化排序规则）"
                },
                tab = new
                {
                    cycleCount = n,
                    wrappedToStart = true,
                    indexSequence = indices.ToArray(),
                    visualFeedbackPng = new[] { "tab-0.png", "tab-1.png" },
                    pixelsDiffer = true,
                    cursorUnchanged = true
                },
                confirm = new
                {
                    bounds = new { x = result.Bounds.X, y = result.Bounds.Y, width = result.Bounds.Width, height = result.Bounds.Height },
                    frozenCropEqualsResult = true,
                    sourceChangedRedToGreen = true,
                    frozenInputUnchanged = true,
                    outputRemainedRedAfterTab = true,
                    captureConfinedToOwnedWindow = true,
                    pngRoundTripEquals = true,
                    formats = new { before = bitmap.Format.ToString(), after = roundtrip.Format.ToString() },
                    pngSha256 = sha,
                    pngPath = "confirm.png"
                },
                cancel = new
                {
                    executed = false,
                    note = "本用例为确认闭环；Esc 取消与资源释放由 OverlayEscapeProducesNoOutputAndReleasesHandles 单独验证。"
                },
                response = new
                {
                    findCandidatesMs = timings,
                    candidateCounts = counts,
                    handleCountBefore,
                    handleCountAfter,
                    managedBytesBefore,
                    managedBytesAfter
                },
                hiddenWindows = HiddenWindows,
                limitations = Limitations,
                assertions = new[] { "A-1", "A-2", "A-3", "A-4", "A-5", "A-6", "A-7", "A-8", "A-9", "A-10", "A-11", "A-12", "A-13", "A-14", "A-16" }
            };
            await WriteNewTextAsync(Path.Combine(directory, "closed-loop.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), ct);
            log?.Invoke($"G01 确认闭环完成：候选 {n} 个，Tab 回绕 {n} 次，confirm.png SHA256 {sha}");
        }
        finally
        {
            overlay?.Close();
            EmergencyCleanup(process, parent);
        }
    }

    // ------------------------------------------------------------------
    // Esc 取消主体（A-15 / A-16）
    // ------------------------------------------------------------------

    private static async Task CancelClosedLoopAsync(CancellationToken ct, Action<string>? log)
    {
        var (root, directory) = CreateEvidenceDirectory("closed-loop-cancel");
        using var process = Process.Start(CreateFixtureStartInfo(rtl: false))
            ?? throw new InvalidOperationException("独立自有进程夹具未启动。");
        nint parent = 0, child = 0, nested = 0, front = 0, frontNested = 0;
        CaptureOverlayWindow? overlay = null;
        nint overlayHandle = 0;
        try
        {
            var fixture = await ReadFixtureAsync(process, ct);
            parent = fixture.Parent;
            child = fixture.Child;
            nested = fixture.Nested;
            front = fixture.Front;
            frontNested = fixture.FrontNested;
            Assert.Equal(process.Id, fixture.Pid);
            log?.Invoke($"G01 取消闭环：夹具 pid={fixture.Pid}，证据目录 {directory}");

            var geometry = new DisplayGeometryService();
            var virtualBounds = geometry.GetVirtualBounds();
            var displays = geometry.GetDisplays();
            var pointer = await PlaceOwnedWindowUnderStableCursorAsync(parent, frontNested, ct);

            var captureBounds = OwnedCaptureBounds(parent, pointer, virtualBounds);
            Assert.True(captureBounds.Contains(pointer));
            var frozen = await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(captureBounds), ct);
            Assert.Equal(captureBounds, frozen.Bounds);
            Assert.DoesNotContain(frozen.Warnings, w => w.Code == CaptureWarningCode.AllBlackFrame);

            using var observationProcess = Process.GetCurrentProcess();
            int handleCountBefore = observationProcess.HandleCount;
            long managedBytesBefore = GC.GetTotalMemory(true);

            overlay = new CaptureOverlayWindow(frozen);
            var canceled = overlay.SelectAsync();
            await Settle(ct); // 首次异步候选查询可能仍在 in-flight，Esc 优先级高于迟到结果
            overlayHandle = new WindowInteropHelper(overlay).Handle;
            Assert.NotEqual((nint)0, overlayHandle);
            string? candidateErrorDuringCancel = overlay.CandidateError;
            int observedCandidates = overlay.CandidateSnapshot.Count; // 仅如实记录，不断言必须就绪

            string cancelPngPath = Path.Combine(directory, "cancel.png");
            Assert.False(File.Exists(cancelPngPath));

            // A-15：Esc 全程取消，不产生输出、不残留覆盖层。
            SendKey(overlayHandle, VkEscape);
            var result = await canceled.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Null(result);
            Assert.False(File.Exists(cancelPngPath), "Esc 取消不得产生 cancel.png。");
            Assert.False(IsWindow(overlayHandle), "Esc 取消后覆盖层 HWND 必须释放。");
            Assert.Null(overlay.SelectedBounds);

            // A-16：夹具 5 个 HWND 全部释放、进程 exit0、句柄/内存回落记录。
            await CloseFixtureAsync(process, parent, ct);
            Assert.Equal(0, process.ExitCode);
            bool allReleased = !IsWindow(parent) && !IsWindow(child) && !IsWindow(nested)
                               && !IsWindow(front) && !IsWindow(frontNested);
            Assert.True(allReleased, "夹具 5 个 HWND 未全部释放。");
            observationProcess.Refresh();
            int handleCountAfter = observationProcess.HandleCount;
            long managedBytesAfter = GC.GetTotalMemory(true);

            var report = new
            {
                stage = "G01",
                baselineHead = "362c87c",
                wipHead = "8b5934f",
                evidenceDirectory = directory.Replace('\\', '/'),
                projectRoot = root.Replace('\\', '/'),
                environment = new
                {
                    os = Environment.OSVersion.VersionString,
                    screens = displays.Count,
                    virtualBounds = new { x = virtualBounds.X, y = virtualBounds.Y, width = virtualBounds.Width, height = virtualBounds.Height },
                    dpi = "PER_MONITOR_AWARE_V2(-4) 物理像素（DpiAwarenessScope）；真实混合 DPI/多屏未执行",
                    inputMode = InputMode
                },
                fixture = new
                {
                    pid = fixture.Pid,
                    handles = new[] { parent.ToInt64(), child.ToInt64(), nested.ToInt64(), front.ToInt64(), frontNested.ToInt64() },
                    overlap = true,
                    rtl = false,
                    exitCode = process.ExitCode,
                    allHandlesReleased = allReleased
                },
                candidates = new
                {
                    count = observedCandidates,
                    note = "取消用例不等待异步候选就绪（迟到结果保护由覆盖层既有逻辑处理）；此处仅如实记录观察值。",
                    membershipAssertionsExecuted = false,
                    takeLimit = 64,
                    orderAssertion = "none（Q1：不固化排序规则）"
                },
                tab = new { executed = false, note = "取消用例不执行 Tab 循环；Tab 回绕与视觉反馈由确认闭环用例验证。" },
                confirm = new { executed = false, note = "取消用例不执行确认导出；confirm.png 由确认闭环用例产出。" },
                cancel = new
                {
                    resultNull = true,
                    noOutputFile = true,
                    overlayHandleReleased = true,
                    candidateErrorObserved = candidateErrorDuringCancel,
                    cancelPng = "cancel.png（未生成）"
                },
                response = new
                {
                    findCandidatesMs = Array.Empty<double>(),
                    note = "取消用例不做 5 次 FindCandidates 量化；耗时样本由确认闭环用例 closed-loop.json 提供。",
                    handleCountBefore,
                    handleCountAfter,
                    managedBytesBefore,
                    managedBytesAfter
                },
                hiddenWindows = HiddenWindows,
                limitations = Limitations,
                assertions = new[] { "A-15", "A-16" }
            };
            await WriteNewTextAsync(Path.Combine(directory, "closed-loop.json"),
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), ct);
            log?.Invoke("G01 取消闭环完成：selected==null、无 cancel.png、覆盖层与夹具 HWND 全部释放。");
        }
        finally
        {
            overlay?.Close();
            EmergencyCleanup(process, parent);
        }
    }

    // ------------------------------------------------------------------
    // T04：零偏移映射定向用例（NFR-003 局部证明，不宣称完成）
    // ------------------------------------------------------------------

    private static async Task ZeroOffsetMappingProbeAsync(CancellationToken ct, Action<string>? log)
    {
        var (root, directory) = CreateEvidenceDirectory("zero-offset-review");
        using var process = Process.Start(CreateFixtureStartInfo(rtl: false))
            ?? throw new InvalidOperationException("独立自有进程夹具未启动。");
        nint parent = 0, child = 0, nested = 0, front = 0, frontNested = 0;
        try
        {
            var fixture = await ReadFixtureAsync(process, ct);
            parent = fixture.Parent;
            child = fixture.Child;
            nested = fixture.Nested;
            front = fixture.Front;
            frontNested = fixture.FrontNested;
            Assert.Equal(process.Id, fixture.Pid);

            // 把无边框 popup 父窗口平移到屏幕原点：其客户区原点即 (0,0)，
            // 使 ClipToAncestors 第二次上溯时 MapWindowPoints(0 → parent) 返回 0（无偏移而非错误）。
            Assert.True(SetWindowPos(parent, 0, 0, 0, 0, 0, SwpMoveOwnedWindow));
            await Task.Delay(120, ct);
            Assert.True(GetWindowRect(parent, out var parentRect));
            Assert.True(Math.Abs(parentRect.Left) <= 1 && Math.Abs(parentRect.Top) <= 1,
                "零偏移夹具未把父窗口平移到屏幕原点。");

            Assert.True(GetWindowRect(frontNested, out var nestedRect));
            var point = new PixelPoint((nestedRect.Left + nestedRect.Right) / 2, (nestedRect.Top + nestedRect.Bottom) / 2);

            var locator = new Win32WindowLocator();
            var sw = Stopwatch.StartNew();
            var found = locator.FindCandidates(point);
            sw.Stop();

            // 核心断言：无偏移映射不得被误判为错误而导致候选假阴性排除。
            Assert.Contains(found, c => c.Handle == frontNested);
            Assert.Contains(found, c => c.Handle == front);
            Assert.Contains(found, c => c.Handle == parent);
            Assert.DoesNotContain(found, c => c.Handle == child || c.Handle == nested);
            Assert.True(found.Count >= 3, $"零偏移映射疑似假阴性：仅 {found.Count} 个候选。");
            Assert.All(found, c => Assert.True(c.Bounds.Contains(point)));
            Assert.All(found, c =>
            {
                GetWindowThreadProcessId(c.Handle, out uint pid);
                Assert.NotEqual((uint)Environment.ProcessId, pid);
            });

            await CloseFixtureAsync(process, parent, ct);
            Assert.Equal(0, process.ExitCode);
            Assert.True(!IsWindow(parent) && !IsWindow(child) && !IsWindow(nested)
                        && !IsWindow(front) && !IsWindow(frontNested), "夹具 5 个 HWND 未全部释放。");

            var review = new
            {
                stage = "G01",
                kind = "零偏移映射定向用例（T04）",
                baselineHead = "362c87c",
                wipHead = "8b5934f",
                evidenceDirectory = directory.Replace('\\', '/'),
                projectRoot = root.Replace('\\', '/'),
                fixture = new
                {
                    pid = fixture.Pid,
                    parentLeft = parentRect.Left,
                    parentTop = parentRect.Top,
                    point = new { x = point.X, y = point.Y },
                    exitCode = process.ExitCode
                },
                result = new
                {
                    noFalseNegative = true,
                    candidateCount = found.Count,
                    candidateHandles = found.Select(c => c.Handle.ToInt64()).ToArray(),
                    elapsedMs = sw.Elapsed.TotalMilliseconds
                },
                scope = "仅作为 NFR-003 坐标映射正确性的本机局部证明；不宣称 NFR-003 完成，不删 Windows 10 目标；真实混合 DPI/多屏/Win10 未执行，留 G09/G02。",
                u6 = "若本用例 FAIL，须先把失败原始日志/复现回报 team-lead；未获单独书面授权不得自行改 ClipToAncestors，不得新增 P/Invoke/依赖或改其它方法。",
                limitations = Limitations
            };
            await WriteNewTextAsync(Path.Combine(directory, "zero-offset.json"),
                JsonSerializer.Serialize(review, new JsonSerializerOptions { WriteIndented = true }), ct);
            log?.Invoke($"G01 零偏移映射局部证明：point=({point.X},{point.Y})，候选 {found.Count} 个，耗时 {sw.Elapsed.TotalMilliseconds:F3} ms");
        }
        finally
        {
            EmergencyCleanup(process, parent);
        }
    }

    // ------------------------------------------------------------------
    // STA + Dispatcher 模板（沿用 FrozenWindowCaptureTests）
    // ------------------------------------------------------------------

    private static async Task RunOnStaDispatcherAsync(
        Func<CancellationToken, Action<string>?, Task> body,
        CancellationToken ct,
        Action<string>? log)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint previous = SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await body(ct, log);
                    completed.TrySetResult();
                }
                catch (Exception error)
                {
                    completed.TrySetException(error);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }));
            Dispatcher.Run();
            SetThreadDpiAwarenessContext(previous);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(20), ct); }
        finally { Assert.True(thread.Join(TimeSpan.FromSeconds(3)), "Owned STA dispatcher did not terminate."); }
    }

    // ------------------------------------------------------------------
    // 夹具 / 窗口 / 证据辅助方法
    // ------------------------------------------------------------------

    private static ProcessStartInfo CreateFixtureStartInfo(bool rtl)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.Tests.Integration.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--owned-window-locator-fixture");
        start.ArgumentList.Add("--overlap");
        start.ArgumentList.Add("--paint-fixture");
        if (rtl) start.ArgumentList.Add("--rtl");
        return start;
    }

    private static async Task<(nint Parent, nint Child, nint Nested, nint Front, nint FrontNested, int Pid)> ReadFixtureAsync(
        Process process, CancellationToken ct)
    {
        string? line = await process.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(8), ct);
        Assert.NotNull(line);
        using var json = JsonDocument.Parse(line!);
        nint Handle(string name) => (nint)json.RootElement.GetProperty(name).GetInt64();
        return (Handle("parent"), Handle("child"), Handle("nested"), Handle("front"), Handle("frontNested"),
            json.RootElement.GetProperty("pid").GetInt32());
    }

    private static async Task CloseFixtureAsync(Process process, nint parent, CancellationToken ct)
    {
        if (parent != 0 && IsWindow(parent)) PostMessage(parent, WmClose, 0, 0);
        try
        {
            await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(ct);
            }
        }
    }

    private static void EmergencyCleanup(Process? process, nint parent)
    {
        try
        {
            if (parent != 0 && IsWindow(parent)) PostMessage(parent, WmClose, 0, 0);
            if (process is not null && !process.HasExited)
            {
                process.WaitForExit(3000);
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error)
        {
            // 清理失败不覆盖主断言结果，仅留痕；夹具自身另有 20s WM_TIMER 兜底销毁。
            Console.Error.WriteLine("G01 夹具清理异常：" + error.GetType().Name + ":" + error.Message);
        }
    }

    private static async Task MoveOwnedWindowUnderCursorAsync(nint parent, nint frontNested, PixelPoint pointer, CancellationToken ct)
    {
        Assert.True(GetWindowRect(frontNested, out var before));
        int centerX = (before.Left + before.Right) / 2;
        int centerY = (before.Top + before.Bottom) / 2;
        Assert.True(GetWindowRect(parent, out var parentBefore));
        int dx = pointer.X - centerX;
        int dy = pointer.Y - centerY;
        Assert.True(SetWindowPos(parent, 0, parentBefore.Left + dx, parentBefore.Top + dy, 0, 0, SwpMoveOwnedWindow));
        await Settle(ct);
        Assert.True(GetWindowRect(frontNested, out var moved));
        Assert.True(Math.Abs((moved.Left + moved.Right) / 2 - pointer.X) <= 1,
            "自有窗口平移后 frontNested 中心未落在当前物理指针处。");
        Assert.True(Math.Abs((moved.Top + moved.Bottom) / 2 - pointer.Y) <= 1,
            "自有窗口平移后 frontNested 中心未落在当前物理指针处。");
    }

    /// <summary>
    /// 只读 GetCursorPos，把自有夹具窗口平移到当前指针下并复核指针在平移期间未被外部移动；
    /// 外部移动导致不稳定时重试（始终不移动全局指针、不注入输入）。连续多次不稳定给出前后坐标证据。
    /// </summary>
    private static async Task<PixelPoint> PlaceOwnedWindowUnderStableCursorAsync(nint parent, nint frontNested, CancellationToken ct)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            Assert.True(GetCursorPos(out var raw), "GetCursorPos 失败。");
            var candidate = new PixelPoint(raw.X, raw.Y);
            await MoveOwnedWindowUnderCursorAsync(parent, frontNested, candidate, ct);
            Assert.True(GetCursorPos(out var after), "GetCursorPos 失败。");
            if (candidate == new PixelPoint(after.X, after.Y)) return candidate;
            if (attempt == maxAttempts)
                Assert.Fail($"物理指针在自有窗口定位期间被外部移动（第 {attempt} 次）：定位点 {candidate}，" +
                    $"复核点 ({after.X},{after.Y})；本测试从不移动全局指针，须在静止指针的专用会话复核。");
            await Task.Delay(80, ct);
        }
        throw new InvalidOperationException("无法在稳定指针下定位自有窗口。");
    }

    private static PixelRect OwnedCaptureBounds(nint parent, PixelPoint pointer, PixelRect virtualBounds)
    {
        Assert.True(GetWindowRect(parent, out var rect));
        var ownedBounds = PixelRect.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var visible = ownedBounds.Intersect(virtualBounds);
        Assert.True(visible.Contains(pointer));
        var capture = CaptureBoundsAround(pointer, visible);
        Assert.Equal(capture, capture.Intersect(ownedBounds));
        return capture;
    }

    private static void AssertSolidFrame(CaptureFrame frame, PixelColor color)
    {
        for (int y = frame.Bounds.Y; y < frame.Bounds.Bottom; y++)
            for (int x = frame.Bounds.X; x < frame.Bounds.Right; x++)
                Assert.Equal(color, frame.GetPixel(new PixelPoint(x, y)));
    }

    private static PixelRect CaptureBoundsAround(PixelPoint pointer, PixelRect virtualBounds)
    {
        int width = Math.Min(320, virtualBounds.Width);
        int height = Math.Min(240, virtualBounds.Height);
        int maxLeft = Math.Max(virtualBounds.X, virtualBounds.Right - width);
        int maxTop = Math.Max(virtualBounds.Y, virtualBounds.Bottom - height);
        int left = Math.Clamp(pointer.X - width / 2, virtualBounds.X, maxLeft);
        int top = Math.Clamp(pointer.Y - height / 2, virtualBounds.Y, maxTop);
        var bounds = new PixelRect(left, top, width, height);
        Assert.True(bounds.Contains(pointer), "冻结范围必须包含当前物理指针。");
        return bounds;
    }

    private static byte[] CaptureVisual(CaptureOverlayWindow overlay, string directory, string fileName)
    {
        int width = Math.Max(1, (int)Math.Ceiling(overlay.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(overlay.ActualHeight));
        var visual = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        visual.Render(overlay);
        byte[] png = ImageTransfer.EncodePng(visual);
        WriteNew(Path.Combine(directory, fileName), png);
        return png;
    }

    private static (string Root, string Directory) CreateEvidenceDirectory(string tag)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx")))
            directory = directory.Parent;
        string root = directory?.FullName ?? throw new DirectoryNotFoundException("未找到 SnapFusion.slnx 所在项目根。");
        string configured = Environment.GetEnvironmentVariable(EvidenceVariable) ?? string.Empty;
        string parent = configured.Length > 0 ? configured : Path.Combine(root, "artifacts", "handoff", "G01");
        string evidence = Path.Combine(parent,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{tag}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(evidence);
        return (root, evidence);
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, ct);
    }

    private static async Task WriteNewTextAsync(string path, string text, CancellationToken ct) =>
        await WriteNewAsync(path, Encoding.UTF8.GetBytes(text), ct);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    private static nint MakeLParam(int x, int y) => (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    private static async Task Settle(CancellationToken ct)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(200, ct);
        Marshal.ThrowExceptionForHR(DwmFlush());
    }

    private static async Task UntilAsync(Func<bool> ready, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3), "等待覆盖层异步候选超时（3s）。");
            await Task.Delay(10, ct);
        }
    }

    private static void SendKey(nint hwnd, int key)
    {
        Assert.True(PostMessage(hwnd, WmKeydown, key, 1));
        Assert.True(PostMessage(hwnd, WmKeyup, key, unchecked((nint)0xC0000001)));
    }

    // ------------------------------------------------------------------
    // Win32 P/Invoke（测试内声明，沿用项目既有模式；产品代码不新增 P/Invoke）
    // ------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rectangle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
