# M8：冻结画面与窗口候选生命周期补验

基于RC47代码`f3e87ca`及长测记录提交`ee04e72`，开始时工作树干净。本轮只新增测试与证据，未改变产品源代码、依赖、版本或被测包。当前Windows 11单屏2560×1440@100%；自建原生窗口与WPF颜色窗口，未移动系统光标、未注入全局输入、未使用用户剪贴板，无REA或商业软件分析。

## 需求→代码→测试

| 需求 | 既有实现 | 新证据 |
|---|---|---|
| CAP-004 | Win32WindowLocator.FindCandidates/GetCandidate/ClipToAncestors | WindowLocatorLifecycleTests三例：独立自有进程的原生父/子/孙HWND，越界子窗口逐级裁剪、小区域优先、窗口外不选中；隐藏/恢复、最小化/恢复、销毁后不返回原句柄 |
| CAP-006、CAP-002 | GdiCaptureProvider、CaptureOverlayWindow.SelectAsync/Confirm | FrozenWindowCaptureTests两例：真实GDI取得红色源窗，覆盖层打开后源窗变绿或关闭；定向原生方向键/Enter交付红色冻结像素；变色场景再采集确认源窗已绿，覆盖层句柄释放 |

WindowLocatorFixture只在测试程序收到专用`--owned-window-locator-fixture`参数时进入原生消息循环，正常测试宿主不创建夹具。它属于本测试新建进程，支持20秒自动结束，父窗关闭后退出；不检查任何外部应用标题或内容。生产窗口枚举会跳过本进程，因此使用独立进程才能验证真实候选路径。

冻结测试不假定方向键首次只选择一个像素；悬停候选可能初始化为整个窗口。通过原生键盘消息移动现有选区，使其包含源图中央测试像素，再用Enter确认。全部输入仅定向发送给测试创建的覆盖层HWND。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WindowLocatorLifecycleTests|FullyQualifiedName~FrozenWindowCaptureTests' --logger 'trx;LogFileName=window-lifecycle-initial.trx' --results-directory artifacts/M8/window-lifecycle-initial-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WindowLocatorLifecycleTests|FullyQualifiedName~FrozenWindowCaptureTests|FullyQualifiedName~SelectionUiTests|FullyQualifiedName~M0ProbeTests|FullyQualifiedName~CapturePathProbeTests' --logger 'trx;LogFileName=window-lifecycle-targeted.trx' --results-directory artifacts/M8/window-lifecycle-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=window-lifecycle-unit.trx' --results-directory artifacts/M8/window-lifecycle-unit-trx
```

首轮3 PASS/2 FAIL、8秒（`window-lifecycle-initial.log`及TRX）。两例失败发生在测试要求选区左上角到中央点的等待；悬停初始化为大选区时会被截图边界限制，不能作此假设。修正测试为移动到包含中央点的合法位置，保留原生键盘确认与逐像素颜色断言，没有修改生产选择逻辑。

最终定向8 PASS、0 FAIL、16秒（`window-lifecycle-targeted.log`及TRX）；构建0警告/0错误、2.74秒（`window-lifecycle-build.log`）；单测192 PASS、0 FAIL、6秒（`window-lifecycle-unit.log`及TRX）。此轮没有重复整套集成回归或重新打包；RC47先前完整796 PASS+1 SKIP及实包483项证据保持原范围，不将新定向检查合并冒充一次全量结果。

## 固定候选长测

北京时间17:13:44核对PID40448实际路径和启动时间UTC刻度与启动记录一致，报告load/running、failure=null；已运行负载800.81秒，79轮/14次worker调用，最大轮间隔11.0182秒。仍未完成八小时。PowerShell自动把JSON时间转为DateTime，身份比较使用UTC刻度，不能直接拿格式化字符串与该对象比较。

本轮验证期间同时运行了构建及自有窗口测试，可能影响系统调度和工作集；长测资源数据属于被测进程，不包含其他测试进程。RC47 ZIP哈希仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`，与启动记录一致。后续状态见[RC47长测记录](M8-RC47Soak-2026-11-07.md)。

## 剩余范围

自有矩形窗口的局部验证不能代替第三方应用阴影、复杂子窗口、实际鼠标、混合DPI/多屏、HDR/受保护内容或真实快速动态桌面。CAP-004/CAP-006仍为部分验收，M8开放。
