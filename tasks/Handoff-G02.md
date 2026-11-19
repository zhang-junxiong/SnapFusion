# Handoff G02 截图完整交互与边界

- 当前状态：**原Codex限定范围验收通过，仅放行G03，G03完成后停等**。验收代码`4d40273`；完整集成781 PASS/2 FAIL/11 SKIP不豁免；详见[验收报告](../docs/reports/Handoff-G02-Acceptance-2026-11-08.md)、[G03任务](Handoff-G03.md)。下文为送验历史，测试/推论以验收报告修正为准。

- 送验历史：**当时为G02待原Codex验收，未进入G03**（2026-11-08）。基线 HEAD `3b137c37631f7ecba50d48590b75e837fcea3617`（含验收修复 `a74708a`）；代码/测试/ADR 起始提交 `e92a082089d1d6330e6fb1fadaf56d7b465810f9`，透明实验与报告收口提交见最终 HEAD；分支 `dev/m0`；接手时工作树仅 `?? deliverables/`，本轮未删除、未纳入 Git。
- 前置：G01限定范围通过；已包含验收修复`a74708a`和[验收记录](../docs/reports/Handoff-G01-Acceptance-2026-11-08.md)，从实际最新HEAD继续，未覆盖已有改动。
- 关联：CAP-001至008、T01至06/T14、NFR-001/003/010；完整范围以[交接计划G02](../docs/DEVELOPMENT_HANDOFF.md)为准。
- 报告：[G02送验报告](../docs/reports/Handoff-G02-2026-11-08.md)；ADR：[0080 阴影边界](../docs/ADR/0080-window-frame-and-shadow-bounds.md)、[0081 枚举成本](../docs/ADR/0081-window-candidate-enumeration-cost.md)。

## 本阶段实际完成

1. **入口与状态**：新增 `tests/SnapFusion.Tests.Integration/G02CaptureStateTests.cs` 5 例，覆盖真实按钮 Click→隐藏工作台/贴图管理→真实 GDI 冻结→源窗变绿后冻结像素不变→Esc 恢复；已注册热键 `WM_HOTKEY` 钩子入口；原生方向键 1 物理像素移动、Shift 调整尺寸、R 重选、双击确认、真实前台切换失焦、Esc 取消与句柄释放。输入方式逐项标注：WPF 按钮/路由事件、原生窗口消息、`SetKeyboardState`、真实前台切换，未冒充物理鼠标/键盘。
2. **大量/深层子窗口成本**：新增 `G02WindowEnumerationCostTests` 3 例与自有夹具 `G02WindowFixtures`。2000 个子控件直接 `FindCandidates`：冷 63.57ms、热 3–7ms、3 候选；48 层深链：冷 12.81ms、热 2–4ms、49 候选。Windows 第 50 层子窗口创建失败（`ERROR_INVALID_PARAMETER 87`），真实桌面无法构造 256 层祖先链；`.Take(64)` 未在真实窗口下触发，不是实际截断点。未改产品代码，未新增空壳或截断。
3. **窗口阴影语义与透明实验**：新增 `G02WindowShadowTests` 与 `G02TransparentCandidateTests`。标准窗 `GetWindowRect` 比 DWM 可见框左右/下各多 7px，阴影在可见框外左/上/右/下 36/12/36/69px；无边框 `WS_POPUP` 无隐形边框、无可见阴影；工具窗同样 7px 隐形边框、阴影 8/1/8/16px。默认候选边界=DWM 可见框，启用“包含系统调整边框”=GetWindowRect；二者都不包含 DWM 阴影，公开 API 无可移植的阴影包围盒。完全透明顶层分层窗口重叠点：`WindowFromPoint` 返回下方可见窗口，`FindCandidates` 返回透明上层窗口，证明候选为矩形 Z 序命中而非逐像素 alpha。CAP-004 需求保留、记录限制，详见 ADR-0080。
4. **延时/弹窗/边缘/受限反馈**：新增 `G02CaptureExtrasTests` 4 例：屏幕原点 5×5 冻结帧、24× 放大、HEX/方向键/Enter 1 像素；合成全黑帧显示可理解提示；GDI 固定 SDR/受保护内容提示（未伪造 HDR 检测）；3 秒非激活倒计时期间自有弹窗可显示并被 GDI 冻结采集。3/5/10 秒与取消沿用 `CaptureExtrasTests`。真实系统菜单/右键菜单未执行。
5. **录制让路回归**：运行 RC59 相关 6 个测试方法共 14 例，**13 PASS / 1 FAIL**；唯一 FAIL 为交接文档已登记的 `.lease` 共享冲突（`CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased`），按 G07B 保留，不关闭、不顺手修复。
6. **回归**：完整 Release 构建 0 警告/0 错误；单测 **202 PASS**；G02 专项 **14 PASS**；G01/选区/冻结/捕获路径定向回归 **33 PASS**；完整集成 **785 PASS / 1 FAIL / 5 SKIP / 791 总计**，唯一 FAIL 为既有 `.lease` 冲突。未打包、版本仍 `0.8.0-rc.60`、未覆盖 RC60 ZIP、未 push/merge。

## 改动文件

- 新增测试：`G02TestSupport.cs`、`G02WindowFixtures.cs`、`G02CaptureStateTests.cs`、`G02WindowEnumerationCostTests.cs`、`G02WindowShadowTests.cs`、`G02TransparentCandidateTests.cs`、`G02CaptureExtrasTests.cs`。
- 诊断夹具修改：`src/SnapFusion.App/Diagnostics/CapturePathProbe.cs` 仅新增 `OwnedCapture.Prepare` 与 `SetWindowPos`，在每次采集前把自有全屏夹具重新置顶，避免本机其他常驻置顶窗口污染“自有像素”断言；不改变产品截图路径。该失败证据保留在 `artifacts/M8/capture-path-integration-49c518bd5aee4e9eb3b36c515d86eedc/report.json` 与 `...099b7d8eda2645b78c54628e9d81046f/report.json`。
- 文档：ADR-0080、ADR-0081、G02 报告、本任务卡、`docs/IMPLEMENTATION_STATUS.md` G02/CAP 映射。

## 仍开放 / 未执行

- 物理全局热键、物理鼠标拖选/双击、真实系统菜单/右键菜单、真实前台点击失焦：未执行，不能用本次原生消息或事件级测试冒充。
- 本机单屏 100%；混合 DPI、多屏负坐标、4K 200%、HDR、RDP、睡眠唤醒、Win10 未执行（G09/G02 设备矩阵保留）。
- CAP-004 阴影边缘配置未完整实现，记录为公开 API 限制，不删需求；透明/非矩形仍按矩形命中，不宣称逐像素遮挡。
- `.lease` 共享冲突、录制光标首帧缺失、T09 剪贴板、区域录制背景像素偏差继续开放，不因 G02 改变状态。
- `deliverables/` 保持未跟踪，不作为需求基线。

送验时原结语（历史）：**G02待原Codex验收，已停止，未进入下一阶段。**
