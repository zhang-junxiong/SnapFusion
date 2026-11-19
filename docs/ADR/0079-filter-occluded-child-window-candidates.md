# ADR-0079：窗口候选排除指针处被兄弟窗口遮挡的分支

- 状态：已采纳，G01限定范围由原Codex验收通过；未进入固定发布包，完整CAP-004未验收。
- 关联：CAP-004、NFR-003，后续任务与验收以DEVELOPMENT_HANDOFF为准。

原实现枚举所有可见子窗口，仅按祖先客户区裁剪和面积排序。两个实际跨进程夹具（普通与左右镜像布局）均返回五个候选，包含被前景兄弟窗口遮住的两个控件；预期只保留前景嵌套控件、其父控件与顶层窗口三个候选。

候选修复在现有ClipToAncestors祖先遍历中，用MapWindowPoints把物理指针映射到父客户坐标，再用ChildWindowFromPointEx和CWP_SKIPINVISIBLE判断当前子节点是否位于该点的前景分支。禁用控件仍然可见，不使用CWP_SKIPDISABLED；既有深度/循环/重挂父节点保护保留。

官方公开依据：[ChildWindowFromPointEx](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-childwindowfrompointex)按Z序返回该点的直接子窗口；[MapWindowPoints](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-mapwindowpoints)支持镜像坐标，零返回值要区分无偏移与错误。无新增依赖。

旧版专项0 PASS/2 FAIL；修复后WindowLocatorLifecycleTests共5 PASS，766ms，exit0。实际命令和日志：artifacts/M8/window-occlusion-before.log、window-occlusion-after.log，TRX在window-occlusion-trx。测试包含隐藏/显示、禁用、降低/提升Z序、销毁和父窗口隐藏。没有运行本修复的完整构建/单测/集成回归，没有完成实际覆盖层Tab→确认→导出闭环，没有重新打包。

G01必须审查透明/非矩形子窗口、真实覆盖层、深层窗口成本与坐标边界，按证据修正候选方案。当前矩形命中不能解释为逐像素遮挡证明，也未解决CAP-004阴影语义和完整硬件验收。此提交只是可恢复的接手检查点，不是验收放行。

---

## G01 审查结论补录（2026-11-08，工程师追加；状态仍为「候选实现，待交接计划G01验收」）

> 本段为**追加**，不改写以上历史内容。状态行仍为「候选实现，待交接计划G01验收；未进入固定发布包」；本段不写「已验证」「验收通过」，不自行验收。范围仅交接文档 G01 第 133–145 行，不进入 G02–G12。基线 HEAD `362c87c`，WIP `8b5934f`，分支 `dev/m0`，版本字段仍 `0.8.0-rc.60`，未打包、未新增依赖。

### 1. WIP 总体结论

`8b5934f` 的遮挡过滤在 G01 范围内**成立**：`ClipToAncestors` 用 `MapWindowPoints(0 → parent)` 把物理指针映射到父客户坐标，再用 `ChildWindowFromPointEx(CWP_SKIPINVISIBLE=1)` 按 Z 序判定前景直接子窗口，逻辑与本 ADR 及 MS 公开文档一致；`visited` + `GetParent(current) != parent` 二次校验 + `depth < 256` 三层保护保留；`GetCandidate` 按 `processId == Environment.ProcessId` 排除同进程全部 HWND（`Win32WindowLocator.cs:92`），覆盖层自身天然不入候选，**无需新增排除代码**；覆盖层具备 `Take(64)` 上限、`queryPending` 互斥、80ms 节流、迟到结果保护与 `candidateError` 失败降级。**五个 WIP 源文件保持不动**（`Win32WindowLocator.cs`、`NativeMethods.cs`、`WindowLocatorFixture.cs`、`WindowLocatorLifecycleTests.cs`、`WindowLocatorOcclusionTests.cs`），`8b5934f` 既有五例专项与其 `AssertBranch` 强顺序断言原样保留，不自行关闭任何 FAIL/SKIP。

但：五例专项通过 **≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布**；本修复没有完整构建/单测/集成回归，没有覆盖层 Tab→确认→导出闭环，没有新包。G01 只补「审查结论 + 闭环专项 + 完整留痕」，不宣称任何 FR 完成。

### 2. P0-2 逐项审查结论（10 项，逐条对应增量设计 §1.5）

| # | 审查点 | 结论 | 是否改码 |
|---|---|---|---|
| 1 | 普通 / RTL 镜像 | **成立**。`MapWindowPoints(0, parent, ref pt, 1)` 处理镜像坐标；`ClientToScreen` 两点经 `PixelRect.FromPoints`（`Math.Min/Max` 归一化）使 RTL 左右反序仍正确；`--rtl`(`WS_EX_LAYOUTRTL`) InlineData 已在修复后专项 PASS。仅本机单屏 100% 局部证据；真实混合 DPI/多屏/Win10 标「未执行」留 G09/G02（Q6） | 否 |
| 2 | 零偏移映射（区分「无偏移」与「错误」） | **保守成立**。`Marshal.SetLastPInvokeError(0)` 前置 + `(MapWindowPoints(...) == 0 && Marshal.GetLastPInvokeError() != 0)` 才判错，符合 MS 文档「成功也可能返回 0，须先清零再查 last-error」模式；`MapWindowPoints` 已声明 `SetLastError = true`。**残余风险**：托管 P/Invoke last-error 槽与 .NET 10 运行时 stub 对原生线程 last error 的清零/捕获时序需以「零偏移夹具」本机坐实，若误判会出现**假阴性**（候选被误排除）。兜底：`ChildWindowFromPointEx == current`、`GetParent(current) == parent` 二次校验，以及覆盖层 `candidateError` 降级 + 自由拖选 | 否（Q3 最小改动）；由 T04 补一条零偏移定向用例作**局部**证明；**仅当该用例 FAIL** 才允许在 `ClipToAncestors` 判错处做最小修正（U-6，须 team-lead 复核 + 单独书面授权），不得新增 P/Invoke/依赖、不得借机扩写 CAP-004。不宣称 NFR-003 完成 |
| 3 | 非客户区 | **语义可接受**（非客户区选择顶层窗口）。`GetClientRect(parent)` + 只在客户坐标查子窗口；指针落在标题栏/边框时 `clientPoint` 落到客户区外 → `ChildWindowFromPointEx` 返回 0 → `!= current` → 子候选排除，仅保留 `topWindow`。**已知限制**：非客户区内的子控件可能被 `visible.Intersect(parentClient)` 裁掉；G01 不扩写 | 否 |
| 4 | 禁用控件 | **成立**。`flags = 1`（`CWP_SKIPINVISIBLE`），**未使用** `CWP_SKIPDISABLED(2)`；`WindowLocatorOcclusionTests.cs:34` `OcclusionEnableWindow(front,false)` + `AssertBranch` 已有回归，禁用控件保持可见 | 否 |
| 5 | 隐藏 / 最小化 | **成立**。`GetCandidate` 用 `IsWindowVisible && !IsIconic`；`ClipToAncestors` 每层校验 `IsWindowVisible(parent)`；LifecycleTests `hide`/`minimize` 与 OcclusionTests `ShowWindow(front,0/4)` 覆盖 | 否 |
| 6 | 销毁 | **成立**。句柄失效时原生调用返回 0/false → `return default`（保守排除）；LifecycleTests `destroy` + OcclusionTests `PostMessage(front, WM_CLOSE)` + `UntilAsync(!IsWindow(front))` 覆盖。残余风险：跨进程枚举中途销毁可能短暂取到过期句柄，但降级为排除而非猜测 | 否 |
| 7 | 重挂父节点 | **成立**。`visited.Add(parent)` 防循环 + `GetParent(current) != parent` 二次校验 + `depth < 256` 上限三层保护，WIP 均保留 | 否 |
| 8 | 叠放顺序 | **成立**。`ChildWindowFromPointEx` 按 Z 序返回该点直接子窗口；`SetWindowPos(front, HWND_BOTTOM(1)/HWND_TOP(0), 0,0,0,0, 0x13)` 两条断言覆盖降低/提升，`0x13` 只改 Z 序。`FindCandidates` 末尾 `OrderBy(area).Append(topWindow).DistinctBy(Bounds)` 是**既有**面积排序 + 按裁剪后 Bounds 去重，**不是 G01 新增产品规则**；Q1 裁定不固化排序 → 新增闭环测试**不对顺序做断言**（既有专项强顺序断言作为回归原样保留）。已知限制：`DistinctBy(Bounds)` 可能合并裁剪后同矩形的不同候选 | 否 |
| 9 | 深层窗口上限与枚举成本 | **有上界、有降级，成立**。`depth < 256` 硬上限；每子窗口 O(d) 次原生调用；覆盖层另有 `.Take(64)`、`queryPending` 互斥、80ms 节流、`Task.Run` 不阻塞 UI、`DpiAwarenessScope using` 恢复线程池上下文。P1-3 量化由闭环测试用 `Stopwatch` 记录 5 次 `FindCandidates` 耗时、候选数、`HandleCount`、`GC.GetTotalMemory(true)` 写入 `closed-loop.json`（不新增 P/Invoke）；**不在 G01 造 256 层夹具**（Q3 只做审查与结论） | 否 |
| 10 | 透明 / 非矩形子窗口语义与失败降级（P0-4 / Q3） | **可接受语义：仅矩形命中，绝不是逐像素遮挡证明**。`ChildWindowFromPointEx` 只做矩形 Z 序命中，不读取 alpha / `SetWindowRgn` / layered 命中；`CWP_SKIPTRANSPARENT(4)` 未使用 → 透明或非矩形窗口在矩形内但视觉透明的点仍可能被判为前景分支。**失败降级路径已存在且可用**：`QueryCandidatesAsync` catch(`Win32Exception`/`InvalidOperationException`/`ArgumentException`) → `candidates=[]` + `candidateError="窗口识别暂不可用；仍可拖动选择。"` + `RefreshSelectionVisuals()` 显示提示，**自由拖选仍可用**；`FindCandidates` 抛出的 `InvalidOperationException("读取窗口边界失败。", inner)` / `Win32Exception` 亦被覆盖层捕获。按 Q3 裁定「只做审查与结论（含失败降级），不在 G01 扩写为逐像素/精确命中」，**不改码**。CAP-004「窗口阴影边缘」（DWM 可见框 vs `GetWindowRect` 隐形调整边框）**留 G02，不删需求** | 否 |

### 3. 主理人裁定落地（Q1 / Q3 / Q6）

- **Q1**：Tab 只验证「有效候选间可循环切换 + 当前候选有视觉反馈 + 被遮挡项已排除」，**不固化、不新增排序产品规则**；新增闭环测试用实际候选数 `N` 断言 N 次回绕，不改既有专项的 `AssertBranch` 强顺序断言。
- **Q3**：透明/非矩形只做审查与结论（含失败降级），不扩写逐像素/精确命中。唯一产品侧改动是 U-2 批准的 3 个只读诊断属性，理由见下节。
- **Q6**：G01 只做「坐标映射正确性局部证明 + 审查结论」；真实混合 DPI / 多屏 / 负坐标 / 4K200% / HDR / RDP / **Win10 标「未执行」留 G09/G02**；**不宣称 NFR-003 完成、不删 Windows 10 目标**。
- 另：Q2 覆盖层主窗及全部自有 HWND 均不入候选（PID 排除已覆盖），完整入口「隐藏自家工作台与管理窗」清单留 G02；Q4 五例专项确切清单按实际类名/用例名列出，不臆造 T 编号；Q5 不打包、不改版本号、不覆盖 RC60 ZIP，送验材料 6 写「未打包」。

### 4. U-2：最小可测试性改动（待验收人裁定）

`CaptureOverlayWindow` 的 `candidates` / `candidateIndex` / `candidateError` 全为 private，而 Tab 在 `selectionFromWindow == false`（初始态）时只改 index 不改选区，外部无法断言「候选不含覆盖层自身/同进程 HWND、Tab 循环、被遮挡项排除、降级提示」。为满足交接文档 G01 第 4 项闭环可观测性与 P0-5 硬断言，按主理人批准的**方案 A**：在 `src/SnapFusion.App/CaptureOverlayWindow.cs` **仅新增 3 个 public 只读诊断属性** `CandidateSnapshot`（`=> candidates.ToArray()` 副本）/ `CandidateIndex` / `CandidateError`，与既有 `public PixelRect? SelectedBounds => selection.Selection;` 完全同构。

- 最小性：`git diff` 可核验为「仅新增」；不改任何现有成员、方法体、命令/键绑定、构造函数、`QueryCandidatesAsync`、`OnPreviewKeyDown`、`HoverBounds`、`Confirm`、`Close`、`RenderSurface`、`WindowHook`；无写、无锁、无缓存、无副作用、无新 UI/热键/命令/状态/输出、**无新增依赖**（`WindowCandidate` 已是 `SnapFusion.Core.Windows` 的 public record，该文件已有 `using SnapFusion.Core.Windows;`）。
- 非侵入性：属性**不被任何生产路径调用**；`WorkbenchWindow.CaptureAsync` 仍只调 `SelectAsync()`。读取时机与既有 `SelectedBounds` 一致（同一 STA Dispatcher 线程）。
- 裁定状态：**待验收人裁定 U-2**。若验收人认为越界，退方案 B（独立诊断探针）并需 team-lead 确认，**工程师不自行取舍、不降低 P0-5 断言强度**。

### 5. T04 零偏移局部证明与残余限制

新增定向用例把独立自有夹具 parent 平移到屏幕原点（客户区原点 `(0,0)`），使 `MapWindowPoints(0, parent, …)` 返回 0（**无偏移而非错误**），断言前景可见分支候选 `frontNested` / `front` / `parent` 不被假阴性排除、被遮挡的 `child`/`nested` 仍被排除。该用例仅作为 NFR-003 的**局部**证明，**不宣称 NFR-003 完成**。若 FAIL，按 U-6 先回报原始日志/复现给 team-lead，未获单独书面授权**不得自行改 `ClipToAncestors`**，并如实登记为开放问题交回验收人。残余限制：非客户区子控件裁剪、透明/非矩形矩形命中偏差、`DistinctBy(Bounds)` 合并同矩形候选、跨进程枚举中途销毁的过期句柄，均为已知限制，G01 不扩写。

`CandidateError` 降级路径的**实际异常注入触发标「未执行」并登记**（无法在不改产品代码、不注入全局故障的前提下稳定触发），未伪造；仅做静态审查 + 诊断属性可读性与副本语义断言。复核结论：`Take(64)` / 80ms 节流 / 迟到结果保护未被改动，新增属性未被生产路径调用，透明/非矩形未扩写逐像素命中，`git diff` 无无关重构。

### 6. 历史证据核实（引用确切路径与实测内容，未重建、未覆盖）

`.gitignore` 第 4 行为 `artifacts/`，文件检索工具遵循 gitignore 曾误报「No files found」；主理人已用直接文件访问确认 `artifacts/` **完整存在**：

- `artifacts/M8/window-occlusion-before.log`（6,989 B，11-08 01:23）：`NativeCandidatesFollowVisibleSiblingBranchAndRestoreAfterZOrderChanges(rtl: False)` 与 `(rtl: True)` **2 例 FAIL**，`Assert.Equal() Failure: Collections differ`，Actual 比 Expected 多出 2 个被遮挡控件 HWND（如 `[8716956, 163121406, 424348806, 216206424, 133302878]` vs `[8716956, 163121406, 133302878]`）。
- `artifacts/M8/window-occlusion-after.log`（3,403 B，01:24）：`已通过! - 失败: 0，通过: 5，已跳过: 0，总计: 5，持续时间: 766 ms`。
- `artifacts/M8/window-occlusion-trx/window-occlusion-before.trx`（12,535 B）、`window-occlusion-after.trx`（10,468 B）。
- `artifacts/M8/rc60-full-cursor/` 存在；`artifacts/packages/SnapFusion-0.8.0-rc.60-win-x64.zip` 为 155,612,908 bytes，SHA256 `a9a5f8c0d7c35f7c467265d13d8b089ea33762b3fe31078432c9fe7a5ad9cc22`，**与交接文档第 23–24 行记载一致**。

本轮新证据一律写 `artifacts/handoff/G01/<yyyyMMdd-HHmmss>-<独立编号>/`，每次运行新建，不覆盖任何旧日志/TRX/PNG/ZIP/`artifacts/M1/selection-probe.json`。

### 7. 阶段与验收口径

四级严格区分：① 垂直切片已交付（既有事实）／② 专项通过（可记录不得升级）／③ 完整 FR 验收（本轮不得宣称）／④ 正式发布（本轮不得宣称）。**五例专项通过 ≠ CAP-004 通过 ≠ G01 通过**；SKIP/未测/失败不算通过；T01–T06/T14 在 G01 仅作回归参考，完整执行属 G02。闭环使用 `PostMessage` 原生窗口消息（仅本应用 HWND）+ 自有窗口 `SetWindowPos` 平移，**不是**真实物理鼠标/全局热键输入，不据此宣称 G02 完整入口通过；「**仅矩形命中 ≠ 逐像素遮挡证明**」。状态停在「**G01待原Codex验收，已停止，未进入下一阶段**」。


## 原Codex验收补充

2026-11-08，接受前景矩形分支过滤与三个只读诊断属性，验收代码基线a74708a。冻结用例改用自有红→绿源窗、独立像素快照及真实导出，采集限制在自有父窗口范围；修正测量与清理问题。构建0/0、202单测、14定向集成通过，完整集成771 PASS/1 FAIL/5 SKIP；唯一失败是既有录制租约问题。

纠正上面送验审查的成本表述：256只是单链深度上限，Take(64)只限制返回后的界面展示，不能界定总枚举量或完成时间；80ms为节流间隔。五窗口样本不能证明大量/深层窗口性能，G02须补实测。异常降级只做静态审查，不能写成动态验证通过。透明/非矩形、阴影和完整平台语义仍未验收。详见[验收报告](../reports/Handoff-G01-Acceptance-2026-11-08.md)。
