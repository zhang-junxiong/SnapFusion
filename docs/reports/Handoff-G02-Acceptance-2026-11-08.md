# G02 原 Codex 验收记录（2026-11-08）

**验收结论：G02 限定范围通过，仅允许进入 G03。完整 FR、完整回归全绿与发布门禁均未通过；2 FAIL / 11 SKIP 不豁免。G03 完成后必须停等原 Codex 验收，G04 及后续仍锁定。**

送验 HEAD：`e24176f3d83919f07977dc06ca6d20645acd45e0`，基线 `3b137c3` 包含 G01 验收修复 `a74708a`。开始时仅未跟踪 `deliverables/`；没有覆盖用户已有修改。需求仍以 docs/00–12 为准。

验收环境：本机真实 Windows 11 build 26200.9457 / 25H2，单屏 2560×1440 / 100%，.NET SDK 10.0.403；WPF/Win32 测试实际运行。窗口消息、路由事件、线程键盘状态与物理键鼠明确区分；没有执行 Win10、多屏/混合 DPI/4K/HDR/RDP。没有使用 REA、商业逆向、新第三方依赖或上传屏幕/剪贴板内容。

## 1. 审查结论与必要修复

| 编号 | 发现 | 处理与证据边界 |
|---|---|---|
| R1 | 完全透明顶层窗口挡住可见下层候选，原测试没有断言核心结果，且误称子窗口 | 产品只跳过 `GetLayeredWindowAttributes` 成功且 `LWA_ALPHA`、alpha=0 的顶层窗口。四种真实夹具验证 alpha=0/128/255/仅颜色键；旧代码 3 PASS/1 FAIL，零 alpha 恰为失败。见 ADR-0082。未知/逐像素/子窗口透明仍开放 |
| R2 | 复杂窗口直接枚举与覆盖层查询不是同一点，`fixtureTargetPresent=false` 仍通过 | 绑定同一自有目标；断言顶层与目标 HWND 存在、直接/覆盖层数量相等、无候选错误。冻结区域完整位于自有父窗内。任务栏附近使用产品既有冻结边界 clamp；不移动用户指针，不把其他应用候选充数 |
| R3 | `previous = SetShiftState(true, out previous)` 把原键盘状态覆盖为修改后状态 | 去掉返回值赋值，恢复后读取 Shift/LShift 校验。只作用于测试线程 |
| R4 | 方向键/Shift 的预期值经过 Clamp/Min，可与初始值相同，仍能 PASS | 白盒只设置帧内 100×80 初始选区；实际键盘处理走 HWND 消息，明确 X−1 / 宽+1，不允许无变化通过。R 确实清空，R 后再次白盒设置；不冒充鼠标重选闭环 |
| R5 | candidateReadyMs 含固定 200ms 等待，且未从构造开始 | 从构造前起算，首次观察到目标候选结束，去掉固定等待；10ms 轮询粒度。单样本观察不是 P95，也不是热键入口耗时 |
| R6 | 倒计时 non-activating 写死为 true，缺直接断言 | 增加倒计时 IsVisible/IsActive/ShowActivated 与弹窗未激活断言。仍为自有 WPF 弹窗，非真实菜单 |
| R7 | “没有公开 API，所以需求无法实现”“Windows 通用50层上限”“枚举近似线性”等外推超出证据 | ADR-0080/0081 改成局部观察。CAP-004 阴影配置是实现缺口，不能删需求/自动豁免；正常实现无需用户额外授权，降低需求才需产品决定 |

产品修复只在 `SnapFusion.Capture.Windows` 增加一项公开只读属性查询及候选过滤；无 OCR/长截图/录制耦合。`CapturePathProbe` 的采集前重提自有背景属于送验诊断改动：可以验证逻辑隐藏与纯色采集，但重提背景会遮住潜在的合成残影，不能仅凭此证明真实桌面所有过渡帧无残影；真实输入/桌面合成复核仍保留。

原阴影 PNG 已目视检查标准窗样本；纯色背景测量支持本机可见框外存在阴影，不能由此证明所有主题/DPI的精确边界。微软 [GetWindowRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect) 说明不可见调整边框与 DWM 可见框的区别；[GetLayeredWindowAttributes](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlayeredwindowattributes) 明确全局透明度及 UpdateLayeredWindow 读取限制。

## 2. 可追踪范围

| 需求 | 实现 | 本轮验证 | 未覆盖 |
|---|---|---|---|
| CAP-001 | HotkeyService / WorkbenchWindow | G02CaptureStateTests 注册后 WM_HOTKEY 钩子到覆盖层，取消恢复 | 物理全局组合键与第三方冲突实测 |
| CAP-002 | CaptureOverlayWindow / SelectionModel | G02 状态、G01 闭环、SelectionUiTests：移动/调整/R/取消、事件级双击 | 物理鼠标/Shift约束拖选、真实双击 |
| CAP-003 | DisplayGeometryService / GdiCaptureProvider | 本机单屏自有区域 | 负坐标、多屏、混合 DPI 与完整平台矩阵 |
| CAP-004 | Win32WindowLocator / NativeMethods / CaptureOverlayWindow | G02 透明四例、2000控件/48层、WindowLocator*、G01 Tab/确认/取消 | 阴影配置、非矩形/逐像素/透明子窗、候选异常注入、64/256真实边界 |
| CAP-005/008 | CaptureOverlayWindow | G02CaptureExtrasTests 小帧/边缘/倍率/HEX取样 | T04=4K200%未执行；真实RGB/HEX剪贴板复制待专用会话 |
| CAP-006 | GdiCaptureProvider / WorkbenchWindow | 自有 GDI 冻结、源窗口改色、G01独立像素对比、全黑/固定提示 | 真实HDR/DRM/RDP不是合成黑帧可替代 |
| CAP-007 | CaptureCountdownWindow | 自有弹窗与3秒、既有CaptureExtrasTests的3/5/10秒/取消 | 真实菜单与系统右键菜单 |
| NFR-001/003/010 | 入口/候选/错误提示 | 局部样本、实际 HWND 和错误说明 | 不由有限样本关闭完整性能/辅助技术门禁 |

基线 T04 明确是“4K 200%放大镜像素颜色准确”，窗口候选专项不算 T04 通过。专项、阶段范围、完整 FR 和发布四级保持分离。

## 3. 证据与失败保留

证据根：`artifacts/handoff/G02/reviewer-20261108/`。`red/` 保存旧产品透明缺陷（3 PASS/1 FAIL）；`targeted/` 保存夹具在任务栏无法置前（35 PASS/2 FAIL）；`targeted-r2/` 为37 PASS，但随后发现移动/调整可能无变化、计时包含固定等待，不能用其数字替代最终修正验证。

`full/` 在 `cf7c679` 二进制上完整执行：构建0警告0错误、单测202 PASS、集成779 PASS/4 FAIL/11 SKIP/794，退出1，约6分10秒。失败为 .lease、区域录制夹具越屏、两个复杂窗口夹具被前景ChatGPT窗口遮挡（日志HWND=262820、PID=33764；只读进程名确认），均保留。六个额外贴图滚轮 SKIP 明确因指针不在工作区或物理修饰键前提不满足，不能计通过。

后续修正 `d96ce54` 消除不变值断言与固定等待计时；`4d40273` 仅激活自有枚举夹具后检查实际 HWND 所属权，未操纵外部窗口。最终运行见下一节。

## 4. 尚待执行的验收

1. 在专用测试会话用物理热键/鼠标完成：按钮和热键启动→工作台/管理窗隐藏→冻结→拖选/Tab/方向键/Shift/R→Enter/双击/取消；验证每状态 Esc 和点击其他应用失焦，保留原图与实际输出像素比较，验证隐藏过渡不带入自家 UI。
2. 同会话验证热键冲突保持旧绑定、禁用/恢复；延时3/5/10秒抓系统菜单/右键菜单；RGB/HEX实际剪贴板结果。不得覆盖用户现用剪贴板，不能将服务调用当物理输入证据。
3. G09 完成 Win10/多屏负坐标/各DPI/4K/HDR/RDP/唤醒/拔插/Explorer；本机数据不能替代。
4. CAP-004 阴影配置先做公开技术方案与 PoC，再走实现/像素验证；透明子窗、非矩形、候选异常提示及自由拖选降级另补。都必须在完整 CAP-004 / G11 关闭前验收，阶段调度不豁免。
5. G07A 保留录制首帧光标/区域背景偏差，并登记本次320×200夹具按屏幕边缘指针居中导致越屏的测量前提问题；G07B 保留租约共享冲突。不能吞异常、删租约或改变像素容差刷绿。
6. 未打包、未改版本、未覆盖RC60 ZIP、未push/merge。当前源码不等于固定RC60包；deliverables/保持未跟踪。

## 5. 最终版本的定向观察

最终代码 `4d40273`（包含 `cf7c679`、`d96ce54`）构建0警告0错误，定向37 PASS、单测202 PASS。定向的 G02 子集为17例，其中透明从原1例扩为4例；原组合33例未包含后来新增透明例，故最终组合为37例。

- 选区实际由 `(1102,1000,100,80)` 移为 `(1101,1000,100,80)`，重置后宽度由100增为101，原点不变；两次预期值都不同于原值。
- 48层直接枚举五样本 4.0155/2.4654/1.6533/1.6297/1.5639ms，覆盖层首次观察到目标180.2904ms、49候选。
- 2000控件直接枚举 3.2066/3.9381/2.4650/2.8427/2.4916ms，覆盖层首次观察到目标219.6907ms、3候选。两组目标/顶层均在列表，查询按冻结帧边界clamp，指针未移动。219.7ms不能写成≤200ms通过；这些是局部单次候选就绪观察，不能代替热启动P95。
- 最终定向真实按钮入口诊断 `artifacts/M8/capture-path-integration-d60a09a1462c4cc1a5fd7f2826eb3a91/report.json`：30个热样本，入口到覆盖层 P50=156.416ms、P95=165.8298ms，37帧校验；最终完整回归中的同项 `...a4bea554f90c4f01b7f3b115d37159f2/report.json` P50=146.8655ms、P95=159.3139ms。均仅为本机自有背景的按钮路径，受采集前重提背景限制，不代表物理全局热键、多屏或发布包门禁。
- 真实前台切换结果 `realForegroundSwitch=true`；双击仍仅WPF路由事件；热键使用合成捕获提供者验证注册钩子，按钮使用真实GDI。不可合并宣称所有入口都已物理实测。


## 6. 最终执行结果与命令

最终受测代码 HEAD：`4d402732f3bc15114716e8eee924d98c2333a787`；后续收口提交只更新验收/交接文档。下一 Agent 必须从包含该代码和本报告的最新 HEAD 接手，不能用送验 e24176f 覆盖。

| 执行 | 结果 | exit | 证据（证据根下） |
|---|---|---|---|
| Release完整构建 | 0警告 / 0错误，2.90s | 0 | final/build.log |
| 完整单测 | 202 PASS / 0 FAIL / 0 SKIP | 0 | final/unit.trx |
| 截图定向 | 37 PASS / 0 FAIL / 0 SKIP，38s；G02子集17全部通过 | 0 | final/targeted.trx |
| 完整集成 | **781 PASS / 2 FAIL / 11 SKIP / 794**，约6分10秒；G02子集17全部通过 | **1** | final/integration.trx |

最终完整回归的复杂夹具候选就绪单样本为2000控件37.6162ms、48层39.9935ms，分别3/49候选，目标与顶层均存在。与定向180/219ms的差异不抹除，均不是P95；不据此放宽200ms研发目标。

真实执行命令如下（工作目录为项目根；复跑需换新证据目录，不能覆盖本轮结果）：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$r='artifacts/handoff/G02/reviewer-20261108/final'
$env:SNAPFUSION_G02_EVIDENCE_DIR=(Resolve-Path $r).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~G02|FullyQualifiedName~CapturePathProbeTests|FullyQualifiedName~SelectionUiTests|FullyQualifiedName~FrozenWindowCaptureTests|FullyQualifiedName~WindowLocatorLifecycleTests|FullyQualifiedName~WindowLocatorOcclusionTests|FullyQualifiedName~G01OverlayClosedLoopTests|FullyQualifiedName~CaptureExtrasTests' --logger 'trx;LogFileName=targeted.trx' --results-directory $r
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=unit.trx' --results-directory $r
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=integration.trx' --results-directory $r
```

实际输出分别保存在 build/targeted/unit/integration.log，退出码在 `final/exit-codes.txt`；TRX 已独立解析，汇总在 `review-summary.json`。另执行 `git -c core.safecrlf=false diff --check`。

### 两个 FAIL 的裁定

1. `CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased`：G07B 既有 `.lease` 共享冲突再次复现。本次临时路径 `C:\Users\14852\AppData\Local\Temp\SnapFusion-recording-test-894f06af125f4efba5750bc216b03ef4\jobs\bef4adbee37f44ba8c6a5f11c4183075\.lease`，保留原始记录。未修复/未关闭。
2. `CursorOptionChangesOnlyCursorPixelsInActualRecording(region: True)`：相较送验新增观察。本轮其他夹具记录指针为(1382,1419)，按同一位置推算320×200居中区域底部为1519、超过1440；录制失败当刻没有输出矩形，此精确位置属于结合代码与相邻证据的推断。已直接确认区域被 `RecordingTargetFactory.Create` 按既有规则拒绝，尚未开始验证区域光标像素。代码定位为 `RecordingCursorTests.cs:37` / `RecordingTargetFactory.cs:14`，两者本轮未改。只定位到测试前置几何条件；不能宣称录制光标已验证、不能称为已修复产品问题。登记 G07A 前置问题，后续应在专用会话放置静止指针或调整自有夹具并同步正确光标ROI；不得松容差或静默SKIP刷绿。

### 十一个 SKIP 的裁定

4个显式开启的原生光标诊断、1个T09隔离剪贴板窗口站、6个 `PinWindowTests.NativeWheelBurstHonorsAnchorAndMenuOrCloseCancelsQueuedResize`（指针不在工作区或物理修饰键前提不满足）。后六项是本次环境下新增跳过，不能沿用送验的5 SKIP口径。全部不计通过，G04/G07/G09补验。

### 证据固定

`artifacts/handoff/G02/reviewer-20261108/evidence-manifest.json` 列出本轮文件及两份入口报告（共147项）的路径/大小/SHA256，清单自身SHA256：`192c7fec733979356e68a73edf106153252c1549999d6859facd54c26e0ac41b`。含失败基线及中间回归，不删除失败后只留绿图。artifacts为本机证据，不保证Git克隆携带；换环境前确认可访问性。

## 7. 阶段放行与下一次停止点

**G02限定范围验收通过；仅放行G03，G04仍锁定。** 理由：本机G02核心交互与窗口候选的已定义自动化范围在最终定向和完整回归均通过，真实缺陷已修；剩余FAIL为明确登记的录制恢复/录制夹具前提问题，未发现本轮引入的截图主链失败。允许独立编辑/输出阶段继续，不代表完整回归或完整CAP-004通过，更不是发布认可。

下一 Agent 先读 [G03任务卡](../../tasks/Handoff-G03.md)、[开发接手计划](../DEVELOPMENT_HANDOFF.md)和本文，核对验收修复提交、Git状态与本机证据。只执行G03；完成后提交确切HEAD/命令/结果/映射，写“G03待原Codex验收，未进入G04”并停止。验收人修复后从新的HEAD继续。不得自动push、合并、发布、覆盖RC60包或删除deliverables/。
