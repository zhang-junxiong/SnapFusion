# 历史交接 — 核心截图整改轮

本文为历史记录，原整改已完成。当前状态见[1.0 验收记录](../artifacts/packages/SnapFusion-1.0.0-win-x64.validation.md)，不再按下文旧 HEAD 或任务调度执行。

- 更新：2026-11-11 · 执行者：顺序下一开发Agent；原Codex为最终验收人
- 任务卡：`tasks/Handoff-UX-Core-Polish.md`（必读）；规格：`docs/reports/UX-Acceptance-and-Remediation-2026-11-10.md`；ADR：`docs/ADR/0086-inline-capture-editing-and-shared-session.md`
- 本轮报告：`docs/reports/Handoff-UX-Core-Polish-2026-11-11.md`（已定稿）
- 授权：连续开发；禁止 REA/商业逆向；不自动 push/merge/发布；不覆盖既有固定 ZIP；**8 小时长稳按用户指示不自动执行**
- 状态：**核心截图与GUI整改自测完成，待原Codex验收，已停止修改。**

## 当前 HEAD 与状态

- HEAD：`3b29de2`（U3 画布优先布局）；`0e5ad5a`（U2 选择/移动/删除/范围调整/属性条）；`14b2c18`（U2 原位文字）；`d8213d9`（U1 原位闭环 + U2 形状）；`4410922`（U0 控件与主题）；审查基线 `07414ac` / rc.65
- 工作树：U4 收尾（探针契约修正、rc.67 版本与文档）在本轮末次提交
- 候选包：`SnapFusion-0.8.0-rc.67-win-x64.zip`；rc.65 ZIP 与 rc.66 目录均保留未覆盖

## 已完成并自测通过

| 切片 | 内容 | 证据 |
|---|---|---|
| U0 | 可编辑 ComboBox 模板（PART_EditableTextBox）拆到 `Themes/Controls.xaml`；12 个派生窗口显式主题样式；编辑器去掉强制浅色；属性行改为上下文显示 | `artifacts/handoff/UX/u0-20261111-01…09` |
| U1 | `CaptureSession` + 覆盖层纯选区模式 + `QuickEditWindow` 原位编辑 + 直接贴图/复制/保存/高级编辑；失败保留会话 | `u1-20261111-01…09` |
| U2 | 矩形/椭圆/箭头/画笔/马赛克/文字（IME 安全）从真实工具栏进入 | `u2-20261111-03` |
| U2c/U2p/U2r | 选择/移动/删除/撤销重做、属性随工具切换、标注后调整导出范围（可撤销、贴图原点跟随） | `u2c-20261111-03`（11/11 + 253/253） |
| U3 | 编辑器画布优先（左窄工具栏 / 中画布 / 右属性面板 / 底状态）；工作台单行命令 + 更多工具；画布占比 61%/78%/74% | `u3-20261111-15/layout-light|dark`（各 37/37 + 截图） |
| U4 | 全量回归、探针契约修正、rc.67 候选包与包验证、UX-AT 矩阵 | `u3-20261111-20`、`u4-20261111-09` |

## 回归现状（如实）

- 构建 0 警告 0 错误；单元测试 **202/202**；完整集成 **847 通过 / 9 失败 / 8 跳过 / 864**
- 9 项失败全部是**环境类**（4 项真实屏幕像素 + 5 项录制时序）；与 rc.65 基线 worktree（`14b2c18`）失败集合**完全一致**（`u3-20261111-20/compare_failures.py` 输出 `new vs baseline: []`）
- 包验证：rc.67 全探针通过（明/暗工作台布局 37/37）；`Test-NormalStartup.ps1` 因本机已存在 `%LOCALAPPDATA%\SnapFusion` 配置而不可运行，登记待验

## 下一步（验收方）

1. 在干净用户配置与真实多屏/缩放环境复核 UX-AT-06/07/10/13/14（真实 IME、125/150/200%、双屏混合 DPI、30 热样本时延、真实剪贴板粘贴）。
2. 复核 9 项环境失败在屏幕状态恢复后是否消失（不得用本轮结论替代）。
3. 验收修复窗口由原 Codex 独占；本轮已停止代码修改。

## 关键实现约定（勿重复造轮子）

- 冻结源只取一次：`CaptureFrame.Crop(PixelRect)` 出 ROI；ROI 局部像素 = 图像像素，UI 用 DIP，比例 = 窗口 DPI/96。
- 标注一律走 `AnnotationDocument.Add/Replace/Delete/Undo/Redo`；渲染一律走 `AnnotationRenderer(BitmapSource).Render(document)`（按 Crop 裁剪）与 `RenderSource`（原位预览不裁剪）；输出走 `ImageTransfer` 与 `PinManager.Create(bitmap, session.OutputOrigin)`。
- 覆盖层：`regionOnly:true` + `SelectRegionAsync()` 返回全局物理选区（供原位编辑）；取色/录制/长截图继续用 `SelectAsync()` 纯选区语义。
- 快捷编辑窗口失焦即取消会话（当前契约）；保存/取消会保留会话与已画标注。
- 布局契约：`EditorView` 保持唯一 `ScrollViewer(StackPanel)`、唯一 `ScrollViewer(EditorSurface)`、唯一 `Expander`；`WorkbenchWindow` 的 `DockPanel` 直接子 `StackPanel`（header）内含命令滚动区与「更多工具」`Expander`，其中保留「保留可编辑原图」`CheckBox`。
- 探针契约：`ToolWindowProbe` 遍历内容 `TextBox` 时排除 ComboBox 模板内部部件（`InsideComboBox`），否则可编辑 ComboBox 会被误判为高度不足的输入框。
- PS5 陷阱：仓库 .ps1 保持纯 ASCII；`GetRelativePath` 不存在；无 BOM UTF-8 脚本按 ANSI 解码；数据目录若位于目录联接（junction）下会让贴图快照/恢复抛 `InvalidDataException`，探针与包验证请使用真实路径。
