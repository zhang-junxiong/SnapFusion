# 实施任务清单 — 核心截图交互与 GUI 整改（U2 续 / U3 / U4）

规格：[2026-11-11-ux-core-polish-spec.md](2026-11-11-ux-core-polish-spec.md) · 任务卡：[../../tasks/Handoff-UX-Core-Polish.md](../../tasks/Handoff-UX-Core-Polish.md)

规则：每个切片 = 真实实现 + 构建 + 测试 + 独立提交 + 证据目录（`artifacts/handoff/UX/<run>/`）。禁止以换色、删测试、放宽容差、吞异常冒充完成。

## U2c — 原位编辑对象选择 / 移动 / 删除 / 撤销重做

- [x] T1 在 `src/SnapFusion.App/QuickEditWindow.cs` 增加「选择/移动」「重做」按钮与 `ToolKind` 状态；保留既有按钮名称。
- [x] T2 实现命中测试与选中覆盖层（虚线选框 + 角柄），选中对象可在选区内拖动移动，松开经 `AnnotationDocument.Replace` 提交。
- [x] T3 实现 `Delete` 键 / 「删除对象」按钮 → `AnnotationDocument.Delete`；Ctrl+Z / Ctrl+Y 绑定撤销重做。
- [x] T4 文字对象在选择模式下双击进入原位编辑并 `Replace` 提交。
- [x] T5 扩展 `tests/SnapFusion.Tests.Integration/InlineCaptureEditingTests.cs`：选中→移动→撤销→重做→删除闭环；运行并留证。
- [x] T6 提交：`feat(capture): select, move, delete annotations and adjust the range in quick editing`（`0e5ad5a`）。

## U2p — 属性随工具切换

- [x] T7 在 `QuickEditWindow` 增加上下文属性条（默认隐藏），色板 / 线宽 / 字号 / 字体 / 遮挡强度按工具显示。
- [x] T8 属性值作用于选中对象或下一个新建对象；非法值就地报错；主题语义令牌一致。
- [x] T9 新增用例：切换工具时属性控件随之变化、输入合法值生效、非法值提示、颜色应用到新标注像素。
- [x] T10 提交：随 T6 同批（`0e5ad5a`）。

## U2r — 标注后调整选区范围

- [x] T11 `CaptureSession` 增加 `Crop` / `OutputOrigin` / `OutputBounds`；`WorkbenchWindow.RunInlineEdit` 贴图改用 `OutputOrigin`。
- [x] T12 `QuickEditWindow` 增加「调整范围」工具与边缘/角点拖拽手柄，提交走 `Document.Crop(ImageCrop)`，进入撤销栈。
- [x] T13 范围外标注不导出但保留在文档；撤销范围恢复可见；导出像素尺寸 = 裁切后尺寸。
- [x] T14 新增用例：标注后调整范围 → 导出裁剪正确 → 撤销恢复；贴图原点随范围变化。
- [x] T15 提交：随 T6 同批（`0e5ad5a`）。

## U3 — 画布优先布局

- [x] T16 `EditorView` 重排为：左窄工具栏（含撤销/重做/删除/取消）+ 中画布 + 右上下文属性面板 + 底尺寸/缩放/状态；保持「唯一 ScrollViewer(StackPanel)/唯一 ScrollViewer(EditorSurface)/唯一 Expander」与全部既有可见文本。
- [x] T17 `WorkbenchWindow` 顶部压缩为单行命令 + 「更多工具」折叠 + 单行状态；移除左侧导航轨并把其入口并入顶部命令行（不产生两套导航）。
- [x] T18 扩展 `WorkbenchLayoutProbe`：新增 840×600 ≥60%、1120×820 ≥70%、1280×720 ≥60% 画布占比检查，更新检查项计数（37）。
- [x] T19 更新受影响布局契约测试（`WorkbenchLayoutTests`/`CompactWorkbenchTests` 等）到新结构但保留等价断言强度。
- [x] T20 产出浅色/暗色截图集（840×600、1120×820、小窗 683×360）。
- [x] T21 提交：`feat(ui): prioritise the canvas in the workbench and full editor`（`3b29de2`）。

## U4 — 回归与交付

- [x] T22 Release 构建 0 警告 0 错误；单元测试全量 202/202；集成测试全量 847 通过 / 9 环境失败 / 8 跳过（与 rc.65 基线失败集合完全一致）。
- [x] T23 版本升至 `0.8.0-rc.67`，`scripts/Publish.ps1 -Version 0.8.0-rc.67` 生成新目录包；不覆盖 rc.65 ZIP。rc.66 因工具窗口布局探针误判（`--tool-layout` 把 ComboBox 模板内部 `PART_EditableTextBox` 当成内容输入框）未通过包验证，保留但其 ZIP 不作为候选。
- [x] T24 `scripts/Validate-Package.ps1` 验证新包通过（先修正 `ToolWindowProbe` 的 TextBox 遍历契约，再复验探针、许可证与运行时）。
- [x] T25 UX-AT-01…16 证据矩阵（已验证/部分/待验 + 证据路径 + 未测原因 + 用户可执行步骤）。
- [x] T26 回填 `docs/reports/Handoff-UX-Core-Polish-2026-11-11.md` 与 `tasks/ACTIVE_HANDOFF.md`，写「核心截图与GUI整改自测完成，待原Codex验收，已停止修改」。
- [x] T27 提交：`docs(ux): finalise the core capture remediation evidence and candidate package`。

## 证据与验收对照

| 验收 | 主要证据 |
|---|---|
| UX-AT-02 | `InlineCaptureEditingTests` 11/11（`u2c-20261111-03/u2c.trx`）+ 属性随工具用例 |
| UX-AT-06 / 07 | 键盘分层用例（`u2-c`）+ 文字输入守护用例；真实 IME 待验 |
| UX-AT-08 | 属性可见/可提交用例（`u2c-20261111-03`） |
| UX-AT-11 | 范围裁剪与撤销用例（`u2c-20261111-03`） |
| UX-AT-15 | `u3-20261111-15/layout-light|dark` 各 37/37 与截图（61%/78%/74%） |
| UX-AT-01/03/04/05/12/16 | U1/U2 用例 + 完整集成 `u3-20261111-20/u3-full3.trx` + 包验证探针 |
| UX-AT-09/10/13/14 | 实机条件限制 → 明确登记待验并给出用户可执行步骤 |
