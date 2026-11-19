# Handoff-G01：接管基线并完成当前窗口候选修复

- 当前状态：**G01限定范围验收通过，允许进入G02**（原Codex，2026-11-08）。代码基线`a74708a`；完整报告见[验收与修复记录](../docs/reports/Handoff-G01-Acceptance-2026-11-08.md)。以下工程/QA段落为送验历史，不覆盖本结论。
- 阶段：G01（`docs/DEVELOPMENT_HANDOFF.md` 第 133–145 行）。关联 CAP-004（P0）、NFR-003（派生）、ADR-0079；T01–T06/T14 仅作回归参考，完整执行属 G02。
- 基线 HEAD `362c87c` / 分支 `dev/m0` / WIP `8b5934f`；工作树接手时仅 `?? deliverables/`。版本字段仍 `0.8.0-rc.60`，**未打包**、未改 RC61、未覆盖 RC60 固定 ZIP。
- 强制停靠点：交付后停止代码修改，停在「**G01待原Codex验收，已停止，未进入下一阶段**」。不自行验收、不写「验收通过」、不 push/merge/发布、不进入 G02。

## 审查与实施结论（T01–T05）

- **T01 接管核对**：`git status --short` / `git log -5 --oneline` / `git show --stat 8b5934f` 已核对并记录于 `artifacts/handoff/G01/20261108-022416-g01-eng01/baseline.json`；六文件清单、五例专项确切清单、旧版两个 FAIL 用例名与实测内容均已如实引用。`artifacts/` 完整存在（`.gitignore` 第 4 行为 `artifacts/`，检索工具曾误报「No files found」，主理人已用直接文件访问核实），旧日志/TRX/PNG/RC60 ZIP 路径与内容均已核实、未重建、未覆盖。
- **T02 审查结论固化 + 最小可测试性改动**：`docs/ADR/0079-filter-occluded-child-window-candidates.md` 追加 §1.5 十项审查结论、Q1/Q3/Q6 裁定、「WIP 成立、五个源文件不动」「仅矩形命中 ≠ 逐像素遮挡证明」「失败降级路径已存在」「CAP-004 阴影边缘语义留 G02、不删需求」「不宣称 NFR-003 完成、不删 Windows 10 目标」；ADR 状态仍为「候选实现，待交接计划G01验收」。`src/SnapFusion.App/CaptureOverlayWindow.cs` 按 U-2 批准方案 A **仅新增 3 个 public 只读诊断属性** `CandidateSnapshot` / `CandidateIndex` / `CandidateError`（与既有 `SelectedBounds` 同构、`ToArray()` 副本、无写、无新依赖、不被任何生产路径调用）；`git diff` 可核验为「仅新增」，未改任何现有方法体。**待验收人裁定 U-2**。五个 WIP 源文件 `git diff` 为空。
- **T03 闭环专项**：新增 `tests/SnapFusion.Tests.Integration/G01OverlayClosedLoopTests.cs`，两个 `[Fact]`（`OverlayClosedLoopExcludesOwnHandlesCyclesCandidatesAndExportsFrozenPixels` / `OverlayEscapeProducesNoOutputAndReleasesHandles`）实现 A-1～A-16；独立自有进程夹具 `--overlap`；只读 `GetCursorPos` + `SetWindowPos(parent, …, 0x15)` 平移自有窗口，前后 `GetCursorPos` 反证未移动全局指针（绝不 `SetCursorPos`/`SendInput`）；Tab N 次回绕 + `RenderTargetBitmap` 两帧 PNG 像素差异；确认后 `frozen.Crop(result.Bounds).Bgra32` 与 `result.Bgra32` 逐字节相等，再 `EncodePng`→`confirm.png`+SHA256→`LoadPng`→`CopyPixels` 两段逐字节比对（不放宽容差、不忽略 alpha、不只比 RGB）；Esc 取消 `selected==null`、无 `cancel.png`、`!IsWindow(overlayHandle)`；`closed-loop.json` 记录 5 次 `FindCandidates` 耗时、句柄数、候选清单、`hiddenWindows` 如实说明（本轮未执行工作台/管理窗隐藏，完整入口属 G02）、inputMode 与 limitations。证据每次运行新建唯一目录，不覆盖 `artifacts/M1/selection-probe.json` 或任何旧报告。
- **T04 定向回归与一致性复核**：补第三个 `[Fact]` `NativeZeroOffsetMappingKeepsForegroundBranchWithoutFalseNegatives`（把自有 fixture parent 平移到屏幕原点使 `MapWindowPoints` 返回 0，断言前景可见分支候选不被假阴性排除），作为 NFR-003 **局部**证明，不宣称完成；`CandidateError` 降级路径的实际异常注入触发标注「**未执行**」并登记，未伪造，仅做静态审查与诊断属性可读性断言。复核 `Take(64)` / 80ms 节流 / 迟到结果保护未被改动、新增属性未被生产路径调用、透明/非矩形未扩写逐像素命中；既有五例专项与 `AssertBranch` 强顺序断言原样保留。
- **T05 送验材料与状态映射收口**：`docs/IMPLEMENTATION_STATUS.md` 追加 G01 状态与 CAP-004 行（不写「已验证/验收通过」、不虚增 32 条 FR 完成率）；`docs/reports/Handoff-G01-2026-11-08.md` 报告骨架按交接文档 §四 7 项逐条留出位置，第 3 项（实际命令/退出码/PASS-FAIL-SKIP/TRX 路径）与第 6 项（**未打包**）的确切值由 QA 阶段填入，工程师不臆造测试结果数字。

## 四级验收口径（严格区分）

专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布。五例专项通过不等于 CAP-004 或 G01 通过；SKIP/未测/失败不算通过；偶发失败复跑成功不能自行关闭缺陷；32 条原始 FR 无一条被本轮标为全部验收通过。本轮不宣称任何 FR/NFR-003 完成、不删 Windows 10 目标。

## 仍开放问题 / 未执行项

- U-2（3 个只读诊断属性是否属最小改动）、U-6（零偏移用例若 FAIL 的处置）待验收人裁定；若 U-6 用例 FAIL，须先回报 team-lead 并获单独书面授权，才允许仅限 `ClipToAncestors` 内 last-error 判定处最小修正，不得新增 P/Invoke/依赖或改其它方法。
- CAP-004 阴影边缘语义（DWM 可见框 vs `GetWindowRect` 隐形调整边框）留 G02，**不删需求**。
- 真实混合 DPI / 多屏 / 负坐标 / 4K200% / HDR / RDP / Win10 标「未执行」留 G09/G02；不宣称 NFR-003 完成。
- 本轮闭环仅 `PostMessage` 原生窗口消息（本应用 HWND）+ 自有窗口 `SetWindowPos` 平移，**不是**真实物理鼠标/全局热键输入；不得据此宣称 G02 完整入口通过。
- 当前实现仅矩形命中，不扩写逐像素/透明非矩形精确命中；「仅矩形命中 ≠ 逐像素遮挡证明」。
- 完整入口「隐藏自家工作台与管理窗」清单、T01–T06/T14 完整执行属 G02。

## 证据与文档索引

- 接管核对：`artifacts/handoff/G01/20261108-022416-g01-eng01/baseline.json`
- 编译自检日志：`artifacts/handoff/G01/20261108-022416-g01-eng01/build.log`（仅编译自检，不作送验结果）
- 审查样本：`artifacts/handoff/G01/20261108-022416-g01-eng01/review.json`
- 7 项材料索引：`artifacts/handoff/G01/20261108-022416-g01-eng01/evidence-index.md`
- 闭环专项运行证据：每次运行新建 `artifacts/handoff/G01/<yyyyMMdd-HHmmss>-closed-loop-*/`（`closed-loop.json`、`confirm.png`、`tab-0.png`、`tab-1.png`、`sha256.txt`）。**QA 第 1 轮实测：6 个证据子目录全部为空目录，上述 PNG/JSON/SHA256 均未产出**（3 个新增 `[Fact]` 因测试代码 P/Invoke 声明错误先行中止，详见下节与报告第 4/5 项），如实登记、不伪造。
- 送验报告：`docs/reports/Handoff-G01-2026-11-08.md`（**已由 QA 补齐为完整送验报告，7 项材料逐条齐备**，不再是骨架）；ADR：`docs/ADR/0079-filter-occluded-child-window-candidates.md`。

## QA 独立验证结果（G01-S4 补充，2026-11-08，非验收结论）

- 状态保持：**待原Codex验收**；本段只记录独立验证实测，不写「已验证」「验收通过」、不自行宣布 G01 通过或进入下一阶段。
- 唯一证据目录：`artifacts/handoff/G01/20261108-025347-g01-qa01/`；总索引 `qa-round1-verification-index.md`；机器可读退出码 `qa-exit-codes.json` / `qa-exit-codes-step4.json` / `qa-exit-codes-step5-6.json`；`final-head.txt` 记本轮送验最终 HEAD。
- 6 条命令与退出码：`dotnet --info` exit0（SDK 10.0.403 / Runtime 10.0.14 / OS 10.0.26200 / win-x64）；Release 构建 exit0、0 警告 0 错误；单测 exit0、**202 PASS / 0 FAIL / 0 SKIP**；定向集成（filter 已扩展含 `G01OverlayClosedLoopTests`，已打开 `targeted.trx` 核对 3 个新 `[Fact]` 确实执行）**8 PASS / 3 FAIL / 0 SKIP**、该次 `$LASTEXITCODE` 未捕获（PowerShell 5.1 `Stop` 把 stderr 判为 NativeCommandError 中断，TRX 为完整权威结果、日志/TRX 保留未删、不臆造数字）；完整集成 exit1、**766 PASS / 4 FAIL / 5 SKIP / 775 总计 / 5m56s**（`integrationExit` 与全部失败保留再分析）；`git -c core.safecrlf=false diff --check` exit0。
- 4 FAIL 逐一判定：3 个新增闭环 `[Fact]` 同一根因 `System.EntryPointNotFoundException: Unable to find an entry point named 'SetWindowPosW' in DLL 'user32.dll'`，来自**测试文件** `G01OverlayClosedLoopTests.cs:813` 的错误 `EntryPoint` 声明（QA 字节扫描 `C:\WINDOWS\System32\user32.dll` 导出表坐实只导出 `SetWindowPos`；项目其余 5 处声明均无 `EntryPoint`）→ **测试代码 bug，非产品 `ClipToAncestors` 零偏移假阴性**；第 4 个 FAIL 为交接文档 §六已登记的「录制租约共享冲突」(G07B) 本轮复现，不自行关闭。5 SKIP 逐一判定：按 ADR-0076 需显式变量的 4 例原生光标诊断按设计明确 SKIP + T09 隔离剪贴板窗口站已知 SKIP，均不算通过；产品光标断言 `CursorOptionChangesOnlyCursorPixelsInActualRecording(region: False/True)` 两例 Passed，`product-cursor/` 产出 41 文件，未跳过以换全绿。
- **U-6 硬约束**：零偏移用例 FAIL 字面触发，QA 已「立即回报 team-lead、保留原始日志/TRX/复现路径、保持不改码、把 FAIL 如实登记为开放问题交回验收人」，**本轮未修改任何产品代码或测试代码**。智能路由判定第 1 轮为 `QA`（测试代码 bug）但受 U-6 约束暂停；最多 2 轮、本轮仅用第 1 轮，第 2 轮回归验证留待验收人书面授权后的后续窗口（方案：仅去掉 `G01OverlayClosedLoopTests.cs:813` 的 `EntryPoint = "SetWindowPosW", `，改为与 `PinWindow.cs:400` 等 5 处一致的 `[DllImport("user32.dll", SetLastError = true)]`，仅 1 行、仅测试代码、不碰产品代码、不放宽任何断言）。若修复后零偏移用例仍因真实 last-error 假阴性 FAIL，须立即再回报且绝不改产品代码。
- 闭环像素/PNG 回读/`tab-0`/`tab-1` 像素差异/5 次 `FindCandidates` 耗时与句柄数/SHA256 **本轮未产出、未测算**，报告第 4 项如实写明；两处夹具偏差（仅向本应用覆盖层 HWND 投递一条 `WM_MOUSEMOVE` 触发既有 `pointerTimer`；冻结范围取以指针为中心 clamp 到虚拟桌面的 320×240 小矩形而非整个 parent 矩形）如实写入 limitations，不冒充真实物理输入。QA 独立发现 `Assert.Same(frozenReference, frozen)` 两处为恒真/弱断言，如实登记。
- 对照 RC60 基线（单测 202 PASS；集成 755 PASS/2 FAIL/3 SKIP）不移植旧包成绩、不把定向结果叠加成新全量；历史证据（before/after 日志、两份 TRX、`rc60-full-cursor/`、RC60 ZIP 155,612,908 bytes 及 SHA256 `a9a5f8c0...`）本轮实测核实、未重建未覆盖。**未打包**、版本字段仍 `0.8.0-rc.60`、未生成候选包、未覆盖 RC60 ZIP、未 push/merge。
- 四级口径：专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布；32 条原始 FR 无一条正式全通过；AUX/NFR 派生项单列；CAP-004 阴影边缘语义留 G02、不删需求；`CandidateError` 实际异常注入标「未执行」；混合 DPI/多屏/Win10/4K/HDR/RDP/真实托盘/IME 标「未执行」留 G09/G02；完整入口隐藏清单与真实物理热键鼠标属 G02。

## QA 第 2 轮回归验证（G01-S4 最终，2026-11-08，非验收结论）

- 状态仍为：**待原Codex验收**。本段只记录独立验证实测，不写「已验证」「验收通过」、不自行宣布 G01 通过或进入下一阶段。
- 主理人**书面裁定 (A)**：U-6 立法意图是防止借「零偏移用例 FAIL」之名改动**产品代码** `ClipToAncestors` 的 last-error 判定或借机扩写 CAP-004 / 宣称 NFR-003 完成，**不覆盖**任务书 B 段已授予的「测试代码 Bug → QA 自行修复并用新证据目录重跑」授权；R1 的 FAIL 根因是测试夹具 P/Invoke 声明笔误、产品代码根本未被执行到，U-6 所指产品改码场景不成立。授权**仅**修 `tests/SnapFusion.Tests.Integration/G01OverlayClosedLoopTests.cs:813` 去掉 `EntryPoint = "SetWindowPosW", `（1 行、仅测试代码，`git diff --numstat`=`1 1`，与 `PinWindow.cs:400` 等 5 处既有声明一致）；未碰产品代码/断言/容差/alpha/PixelFormat/stride、未新增依赖。
- 新证据目录 `artifacts/handoff/G01/20261108-033510-g01-qa02/`；总索引 `qa02-round2-verification-index.md`；退出码 `qa02-exit-codes-step*.json` ×3；最终 HEAD `final-head.txt`。**R1 目录 `20261108-025347-g01-qa01/` 与 3 个 FAIL 原文、全部日志/TRX 原样保留，不得抹去。**
- 6 步确切退出码（全程 `$ErrorActionPreference='Continue'` + 立即捕获 `$LASTEXITCODE`）：`infoExit=0`、`buildExit=0`（0 警告 0 错误）、`unitExit=0`（**202 PASS / 0 FAIL / 0 SKIP**）、`targetedExit=0`（**11 PASS / 0 FAIL / 0 SKIP**）、`integrationExit=1`（**768 PASS / 2 FAIL / 5 SKIP / 775 总计**）、`diffCheckExit=0`。R1 step4 的 `NOT_CAPTURED` 保留在 qa01 历史、不抹去。
- 定向 `targeted.trx` 11 项全 Passed；3 个新 `[Fact]` 全部**真正跑到断言并 PASS**（`EntryPointNotFound` 提及数 0、StdOut 均有闭环完成日志）；**零偏移用例 PASS**（`noFalseNegative=true`）→ **U-6 重新生效条件不成立，未改任何产品代码**。
- 闭环真实证据产出并逐一复核：`confirm.png` SHA256 `c5c241050f52edef2ef4f6946d625823d7d01fe43d2d4d987904046928c8f224` 与 `sha256.txt`/`closed-loop.json` 一致；`tab-0.png`/`tab-1.png` 哈希不同、`cmp -s` 确认 BYTES DIFFER；`frozenCropEqualsResult`/`pngRoundTripEquals` 均 true、格式 `Bgra32`；**5 次 `FindCandidates` 耗时 `[0.3586,0.1215,0.0799,0.0624,0.0626] ms`、候选数 `[3,3,3,3,3]`、句柄 650→696、内存 2467040→2649344**；cancel 记 `resultNull/noOutputFile/overlayHandleReleased` 全 true、无 `cancel.png`；`zero-offset.json` 记 `parentLeft/Top=0/0`、`point=(280,180)`、候选 3、0.9169 ms。
- R2 完整集成 2 FAIL 逐一判定：① `.lease` IOException 为交接文档 §六已登记的「录制租约共享冲突」(G07B) 本轮复现（R1 亦复现、两个不同临时目录实例），**不是 G01 引入的回归**，不自行关闭、不因偶发复跑成功关闭、不放宽容差、**不借本轮顺手修复**；② `Win32CursorRasterPocReleasesCopiedIconsMasksAndDibResources` 为 **R2 新出现、R1 Passed** 的 FAIL（`Expected 29 / Actual 27` at `RecordingCursorRasterPocTests.cs:151`），R1 `gdi=25->25;user=23->23` vs R2 `gdi=29->27;user=22->22`，判定为**进程级 GDI 句柄计数基线漂移 / 待独立复核的开放问题**（下降 2 而非泄漏增长、USER 稳定、同进程基线漂移），与 G01 范围无直接代码关联，但**不自行关闭、不宣称偶发、不放宽容差、不改码、不通过复跑刷绿**，如实登记交回验收人并附复核步骤（干净进程/隔离会话单独运行该用例、核对 `GetGuiResources` 前后基线、确认是否受同进程其它 UI 测试顺序影响）。
- 5 SKIP 两轮一致（4 个需显式诊断变量的光标 PoC + 1 个 T09 隔离剪贴板站），均 NotExecuted 不算通过；产品光标断言 2 例 Passed、`product-cursor/` R2 产出 50 文件（R1 为 41）。对照 RC60 基线不移植旧包成绩、不把定向结果叠加成新全量。
- **智能路由：R1=`QA`（测试代码 bug，U-6 字面触发后暂停并请示）、R2=`NoOne`（对 G01 授权范围全部按预期）**；完整集成 2 FAIL 如实登记为开放问题交回验收人，不隐瞒。**最多 2 轮已用满，不进入第 3 轮。**
- 两条恒真/弱断言（`G01OverlayClosedLoopTests.cs:236-237`）按裁定**如实写入 limitations 与开放问题**（「Tab 期间未重新冻结」未获有效验证），**不自行改写或补强**；两处夹具偏差（仅本应用覆盖层 HWND 一条 `WM_MOUSEMOVE`、320×240 clamp 小矩形）如实写入 limitations，不冒充真实物理输入。四级口径：专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布；32 条原始 FR 无一条正式全通过；AUX/NFR 派生项单列；CAP-004 阴影语义留 G02、不删需求；`CandidateError` 实际异常注入标「未执行」；混合 DPI/多屏/Win10/4K/HDR/RDP/真实托盘/IME 标「未执行」留 G09/G02；完整入口隐藏清单与真实物理热键鼠标属 G02。**未打包**、版本字段仍 `0.8.0-rc.60`、未生成候选包、未覆盖 RC60 ZIP、未 push/merge。
- 送验报告 `docs/reports/Handoff-G01-2026-11-08.md` 已更新为 R2 最终版（第 3 项改用 R2 确切数据、第 4 项填真实像素/哈希/性能样本、明确「R1＝失败证据基线/R2＝送验依据」、7 项齐备、结束语固定）。

**G01待原Codex验收，已停止，未进入下一阶段。**


## 原Codex验收结论

G01限定范围通过；准许G02，其他阶段仍锁定。已补修自有窗口采集边界、冻结内容验证、线程清理和GDI测量隔离。构建0/0、Unit202 PASS、定向14 PASS、完整Integration771 PASS/1 FAIL/5 SKIP。唯一FAIL为既有租约冲突，不关闭；完整FR/发布未通过。深层/大量子窗口成本、阴影与完整入口转G02，详见上述验收报告和[下一任务](Handoff-G02.md)。
