# 核心截图交互与 GUI 整改 — 实施规格（U2 续 / U3 / U4）

- 日期：2026-11-11
- 依据：[实施任务卡](../../tasks/Handoff-UX-Core-Polish.md)、[体验验收与整改方案](../reports/UX-Acceptance-and-Remediation-2026-11-10.md)、[ADR-0086](../ADR/0086-inline-capture-editing-and-shared-session.md)、[本轮实施报告](../reports/Handoff-UX-Core-Polish-2026-11-11.md)
- 基线 HEAD：`14b2c18`（U0/U1/U2-文字 已完成并自测通过）
- 约束：不 push / 不 merge / 不公开发布；不覆盖既有固定 ZIP（rc.65 保留）；禁止 REA 与商业逆向；8 小时长稳按用户 2026-11-10 指示不自动执行；缺环境必须如实登记为待验，不得冒充通过。

## 1. 本轮范围

| 切片 | 交付内容 | 对应验收 |
|---|---|---|
| U2c | 原位快捷编辑：对象选择 / 移动 / 修改 / 删除 / 撤销重做 | UX-AT-02（对象部分）、UX-AT-06 |
| U2p | 原位快捷编辑：属性随工具切换（色板、线宽、字号、遮挡强度） | UX-AT-08、UX-AT-02 |
| U2r | 原位快捷编辑：标注后调整选区范围（导出裁边 + 撤销） | UX-AT-11 |
| U3 | 完整编辑器与工作台：画布优先布局，画布视口占比达标 | UX-AT-15、UX-003 |
| U4 | 完整回归定稿 + 新候选包 + UX-AT-01…16 证据矩阵 | UX-AT-01…16 |

**不做**（避免越界消耗本轮预算）：新增标注类型、插件/新 OCR 语言、新的高级工具入口、框架迁移；取色/录制范围/长截图保持各自纯选区语义（UX-AT-16 不动）。

## 2. 现状事实（已核实）

- `QuickEditWindow`（`src/SnapFusion.App/QuickEditWindow.cs`）目前只有矩形/椭圆/箭头/画笔/文字/马赛克 + 撤销 + 贴图/复制/保存/高级编辑/关闭；**没有对象选择、没有属性条、没有重做、没有范围调整**。
- `CaptureSession`（`src/SnapFusion.App/Services/CaptureSession.cs`）持有冻结源帧、全局物理选区、ROI 帧、`AnnotationDocument`、revision 与状态机。
- `AnnotationDocument` 已支持 `Presentation.Crop`（`ImagePresentation.SourceArea`/`OutputSize`/`SourceToOutput`），`AnnotationRenderer.DrawOutput` 会按 crop 裁剪并变换输出，`SetPresentation` 走 `SaveUndo`，因此**范围调整与撤销可复用既有核心，不需要新的渲染器**。
- `EditorView`（`src/SnapFusion.Editor/EditorView.cs`）底部工具条占用大量垂直空间：工具行 + 常驻命令行 + 辅助编辑 Expander + 状态行；`styleRow` 已在 U0 改为上下文显示。布局探针记录 840×600 画布视口仅 120 DIP。
- 画布视口探针：`src/SnapFusion.App/Diagnostics/WorkbenchLayoutProbe.cs`（检查项固定 34 条）；布局契约测试：`tests/SnapFusion.Tests.Integration/WorkbenchLayoutTests.cs`、`CompactWorkbenchTests.cs`。

## 3. U2c / U2p / U2r 规格（`QuickEditWindow` + `CaptureSession`）

### 3.1 工具集合

工具栏按钮集合扩为：选择/移动、矩形、椭圆、箭头、画笔、文字、马赛克、**调整范围**、撤销、**重做**、贴图、复制、保存…、高级编辑、关闭。

- 现有按钮 `AutomationProperties.Name`（矩形/椭圆/箭头/画笔/文字/马赛克/撤销/贴图/复制/保存…/高级编辑/关闭）**保持不变**，避免破坏既有 UIA 契约与测试。
- 新增按钮名称：选择/移动、调整范围、重做。

### 3.2 对象选择 / 移动 / 删除（选择/移动 工具）

- 命中测试：按 `session.Document.Items` 逆序，用标注 `Bounds`（含 4 物理像素容差）命中；文字用 `Bounds`，箭头/画笔用 `Bounds` 与归一化路径点包围盒。
- 选中后：在选区叠加青色虚线选框 + 4 个角柄（独立 `Rectangle`/`Polyline` 覆盖层，不改 `AnnotationRenderer`）。
- 移动：在选区内拖动选中对象，按图像像素平移 `Bounds`（保持原尺寸），松开时用 `AnnotationDocument.Replace` 提交 → **一次撤销单元**；越界时夹紧到 ROI 内。
- 删除：`Delete` 键或工具栏「删除对象」按钮调用 `AnnotationDocument.Delete`。
- 修改：属性条（见 3.3）中的值作用于选中对象（`Replace`），未选中时作用于**下一个新建对象**的默认值。
- 文字对象在选择模式下双击 → 复用既有原位输入框进入编辑，提交时 `Replace` 原对象。

### 3.3 属性条（随工具切换）

工具栏下方增加一行**上下文属性条**，默认隐藏，仅在「有工具被选中」或「有对象被选中」时显示；不同工具显示不同控件：

| 工具/状态 | 显示 | 隐藏 |
|---|---|---|
| 矩形 / 椭圆 | 色板（8 色）、线宽 | 字体、字号、遮挡强度 |
| 箭头 / 画笔 | 色板、粗细 | 字体、字号 |
| 文字 | 色板、字号、字体名 | 线宽语义不适用时隐藏 |
| 马赛克 | 遮挡强度（块尺寸） | 颜色、字体 |
| 选择/移动 + 已选中对象 | 该对象对应属性 + 删除按钮 | 其他工具全部参数 |
| 调整范围 | 范围尺寸提示（只读） | 全部 |

- 实现要求：
  - 使用**真实控件**（`ComboBox`/`TextBox`），不得直接改 `Document` 后宣称 UI 生效；色板使用 8 个 `Button`（`Background` 为颜色、`AutomationProperties.Name` 为颜色名 + 值）。
  - 属性值可输入任意合法值（线宽 1–64、字号 6–200、颜色 `#RRGGBB`），非法值**在属性条就地报错**，不静默丢弃。
  - 属性条控件与完整编辑器共用同一套语义令牌（`SurfaceBrush`/`BorderBrush`/`SelectionBrush`/`ForegroundBrush`），明暗一致。

### 3.4 范围调整（调整范围 工具）

- 复用 `AnnotationDocument.Presentation.Crop`：调整范围 = 修改导出裁切矩形，**不重新抓桌面**（同一冻结帧）。
- 交互：在选区边缘/角点出现拖拽手柄；拖动 → 实时预览裁边；松开 → `Document.Crop(new ImageCrop(x, y, w, h))` 提交（进入文档撤销栈，可撤销/重做）。
- 锚点语义：标注坐标始终相对冻结 ROI 原点，**移动范围不会移动标注**；范围外的标注不导出但仍保留在文档中（撤销范围即恢复可见）。
- **本切片限制（必须如实登记为未完成）**：范围只能在**初始捕获 ROI 内**收紧或平移；扩展到初始选区之外需重新取样，不在本切片实现（规格允许第一切片受限，但须在报告中列为未完成项）。
- 输出：`Compose()` 走 `AnnotationRenderer.Render(session.Document)`，已按 crop 裁剪；贴图物理原点必须用 `Selection.Origin + crop.X/Y`，否则贴图错位（见 3.5）。

### 3.5 会话与输出

- `CaptureSession` 增加只读派生属性：
  - `ImageCrop Crop => Document.Presentation.SourceArea(Region.Width, Region.Height)`
  - `PixelPoint OutputOrigin => new(Selection.X + (int)Math.Floor(Crop.X), Selection.Y + (int)Math.Floor(Crop.Y))`
  - `PixelRect OutputBounds`（物理，全局）
- `WorkbenchWindow.RunInlineEdit`：`PinAsync` 改用 `session.OutputOrigin`，`SaveAsync`/`CopyAsync` 传 `Compose()`（已裁剪）。
- 快捷会话的复制/保存/贴图成功后才结束会话；失败保留会话与已画标注（现有契约不变）。

### 3.6 键盘与焦点（UX-AT-06/07）

| 键 | 行为 |
|---|---|
| Esc | 文字编辑 → 取消手势/选择 → 取消会话（分层，现有行为保持） |
| Delete | 选择/移动工具且有选中对象 → 删除对象 |
| Ctrl+Z / Ctrl+Y | 撤销 / 重做 |
| Ctrl+C / Ctrl+S / Enter | 复制 / 保存 / 复制（现有行为保持） |
| 方向键 | 选择/移动工具 → 微调选中对象 1 图像像素；文字输入态 → 移动光标（不得抢事件） |
| 文字输入中的 R/T/M 等字母 | 不得切工具、不得输出、不得取消会话（U2 已有用例守护） |

## 4. U3 规格（画布优先布局）

### 4.1 结构目标

完整编辑器（`EditorView`）改为：左侧窄工具栏（工具 + 撤销/重做/删除/取消）+ 中间画布 + 右侧上下文属性面板（仅在有工具/对象时显示）+ 底部一行尺寸/缩放/状态。工作台（`WorkbenchWindow`）顶部压缩为单行命令 + 「更多工具」折叠行 + 单行状态，移除左侧导航轨（其入口并入顶部命令行），避免两套左栏与重复导航。

### 4.2 硬约束（不破坏既有契约）

- `EditorView` 内**有且仅有一个** `ScrollViewer` 其 `Content` 为 `StackPanel`（工具栏竖列）；**有且仅有一个** `ScrollViewer` 其 `Content` 为 `EditorSurface`（画布视口）；**有且仅有一个** `Expander`（「辅助编辑：裁剪、旋转、背景与边框」）。
- 上述结构被 `WorkbenchLayoutProbe`、`WorkbenchLayoutTests`、`CompactWorkbenchTests`、`StartupProbe/EditedOutput.cs` 依赖，**不得删除或改名**既有可见文本：编辑器「选择 / 移动」「马赛克」「取消当前操作  Esc」「背景 / 边框…」；工作台「区域 / 窗口截图」「打开图片…」「复制  Ctrl+C」「保存…  Ctrl+S」「贴出当前图」「更多工具」等。
- 右侧属性面板**不得**使用 `ScrollViewer(StackPanel)` 结构，避免破坏上述「唯一」断言；状态行不得常驻多行参数。

### 4.3 指标（UX-AT-15）

以窗口客户区（`window.Content` 实际尺寸）为准：

| 窗口（DIP） | 画布视口高占比目标 |
|---|---|
| 840×600 | ≥ 60 % |
| 1120×820 | ≥ 70 % |
| 1280×720 | ≥ 60 %（不低于 840×600 口径） |

测量口径：`EditorView` 内画布 `ScrollViewer.ActualHeight / window.Content.ActualHeight`。探针新增对应检查项并更新 `checks.Count` 期望值；`scripts/Validate-Package.ps1` 的阈值只要求「≥」，无需改动。

### 4.4 视觉一致性

- 明/暗/系统跟随三态下，窗口外壳、画布背景、属性面板、按钮（normal/hover/pressed/selected/disabled/focus）使用同一套语义资源；**不改变图片像素 RGB/alpha**。
- 输出截图：浅色与暗色各一组，至少包含 840×600 与 1120×820 的工作台/编辑器画面，以及小窗（683×360）一档。

## 5. U4 规格（回归与交付）

1. `dotnet build SnapFusion.slnx -c Release --no-restore` → 0 警告 0 错误。
2. 单元测试全量 + 集成测试全量（`-- RunConfiguration.MaxCpuCount=1`），逐项记录 PASS/FAIL/SKIP 与失败归因（环境类失败与 rc.65 基线对照，不删除失败、不放宽容差）。
3. 新增用例：`InlineCaptureEditingTests` 扩展（对象选择/移动/删除/撤销重做、属性条随工具切换、范围调整裁边与撤销、贴图原点随范围变化）。
4. 新候选包：版本 `0.8.0-rc.66`，目录 `artifacts/packages/SnapFusion-0.8.0-rc.66-win-x64`（新目录，不覆盖 rc.65 ZIP），记录 ZIP SHA256 与字节数；`scripts/Validate-Package.ps1` 通过（探针数与检查数满足 rc.66 阈值）。
5. UX-AT-01…16 证据矩阵：逐条写「已验证 / 部分验证 / 待验」+ 证据路径 + 未测原因（真实 IME、多屏混合 DPI、真实剪贴板写入外部应用、200% 缩放等按实机条件标注待验并给出用户可执行步骤）。
6. 报告回填 `docs/reports/Handoff-UX-Core-Polish-2026-11-11.md` 与 `tasks/ACTIVE_HANDOFF.md`；全部真实完成后写「核心截图与GUI整改自测完成，待原Codex验收，已停止修改」，随后停止代码修改。

## 6. 验证与证据

- 原始证据目录：`artifacts/handoff/UX/<运行编号>/`（每个切片独立编号）。
- 关键命令：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/handoff/UX/<run>/unit
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=integration.trx' --results-directory artifacts/handoff/UX/<run>/integration -- RunConfiguration.MaxCpuCount=1
# 布局探针（浅色 / 暗色各一次）
$env:SNAPFUSION_PROBE_THEME='Light'; & src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe --workbench-layout artifacts/handoff/UX/<run>/layout-light
$env:SNAPFUSION_PROBE_THEME='Dark';  & src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe --workbench-layout artifacts/handoff/UX/<run>/layout-dark
```

- 每条证据记录：命令、退出码、运行 HEAD、场景、输入方式（合成 UIA 事件 / 自有窗口 / 物理输入）、结论。

## 7. 风险与回退

| 风险 | 处置 |
|---|---|
| 布局重构破坏既有布局契约测试 | 每步保持「唯一 ScrollViewer/Expander」约束；先跑 `WorkbenchLayoutTests` + `CompactWorkbenchTests` + 探针再继续 |
| 范围裁剪影响隐私遮挡位置 | 遮挡在文档坐标中定义，裁切只改变可见范围，不改标注坐标；马赛克不因裁切错位（回归用例断言导出无原文） |
| 新候选包体积/耗时 | 仅在 U4 生成一次；rc.65 ZIP 保持只读 |
| 探针检查项数量变化导致包验证阈值不符 | `Validate-Package.ps1` 只要求「≥」阈值；仍需实测确认 |

## 8. 本轮不改变的行为（回归重点）

- 取色、录制范围、长截图仍走 `CaptureOverlayWindow.SelectAsync()` 纯选区语义，不进入原位编辑。
- 工作台既有脏文档不被快捷输出覆盖；只有「高级编辑」进入替换确认。
- 完整编辑器的标注语义、马赛克隐私合成、撤销/重做、历史与贴图策略不变。
