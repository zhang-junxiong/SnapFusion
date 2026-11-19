# SnapFusion 扩展轮统一交付报告（G04–G11 + P0/P1 修复 + P2 部分落地）

**日期：2026-11-09** | 分支 `dev/m0` | 最新候选 `0.8.0-rc.64`（UI 重设计）| 前一候选 `0.8.0-rc.63`
本报告是开发侧自检汇总，**不是验收结论**；由用户转交原 Codex 统一验收。

## 0. 交付状态声明（结项）

- G04 至 G11 已按连续任务卡完成本轮开发与自检（其中 G06B/G07A/G09 为部分完成/待验并如实保留开放缺陷）。
- 扩展卡范围内：P0/P1 修复已完成并提交（G01 指针夹具、M4 转路由顺序、G07B 租约、包验证脚本 PS5 兼容、Verify-Soak 脚本）。
- P2：G12A/G12B 以核对既有实现通过；**G12C 手工拼接、G12D 自动编号、G12E 批量贴图已真实实现并测试通过**；G12F 仅完成 ADR 草案（信任模型需求级待决）。
- 前一候选 `0.8.0-rc.63` 已打包并通过包内验证与完整回归；其后按用户追加需求完成 **UI 现代视觉重设计**并冻结 `0.8.0-rc.64`（详见 §12）：构建 0/0、单测 202、集成 842 PASS/0 FAIL/8 SKIP、包验证 23 探针与性能采样通过；**rc.64 的 8 小时长稳运行中**（结果见 §12，结项时核验回填）。
- 未自动 push/merge/发布；未进入原任务卡所称 G12（版本发布类）；未使用 REA/商业逆向；未覆盖用户数据。
- **结项语句（长稳核验后生效）："本轮扩展开发交付，待原Codex统一验收，已停止修改。"**

## 1. 范围与授权

- 基线：连续开发授权提交 `940e6c2`，扩展交接提交 `88a1e5c`；两者均为最终 HEAD 祖先（已核）。
- 依据：`tasks/Handoff-G04-G11.md`（连续任务卡）、`tasks/Handoff-Extended-Completion.md`（扩展 P2 卡）、`docs/DEVELOPMENT_HANDOFF.md`、docs/00–12 需求基线。
- 约束遵守：离线优先、日志脱敏、不覆盖用户剪贴板/配置/固定包、不自写"验收通过"、保留全部 FAIL/SKIP、不虚构结论。

## 2. 版本与工作树（截至 UI 重设计）

- 最新代码 HEAD：**`6898649`**（feat(ui): light/dark theme system and modernized workbench/settings/controls），对应候选 `0.8.0-rc.64`；此前扩展轮检查点 `4e1a5ee`。
- 应用行为变更：`6898649`（UI 主题/布局/控件样式/主题持久化）；`a45a0fa` 为 rc.63 功能冻结，其后 `be21cea`/`0766d3f` 为测试与诊断修正。
- 工作树：干净；未跟踪 `deliverables/`（按要求保留）。
- 最新包：`artifacts/packages/SnapFusion-0.8.0-rc.64-win-x64.zip`（151,181,022 B；SHA256 `E87D86E292B11FEB14DEEC86164102538CC39BD4B58E238538697BE5998E8AC8`）；前一候选 rc.63 包与哈希见 §6。

## 3. 分批提交索引（`940e6c2..HEAD`，倒序，按批次归并）

| 提交 | 内容 | 阶段 |
|---|---|---|
| 4e1a5ee | 活动检查点：显示冻结阻塞证据与最终候选状态 | 收尾 |
| 0766d3f | 新增桌面夹具测试并入非并行集合 | G12 测试 |
| be21cea | 手工拼接复选框加入后按内容定位既有复选框（测试/诊断修正） | G12 测试 |
| a45a0fa | 冻结 0.8.0-rc.63 最终候选（含 G12C/D/E） | G12 |
| f731338 | 插件扩展协议 ADR 草案（信任模型待决） | G12F |
| 7f88d30 | 手工拼接：显式接缝偏移、撤销/重做、原始帧保护 | G12C |
| b9d69c5 | 批量贴图多文件导入，逐文件失败隔离与取消 | G12E |
| a8ed8ec | 可选保存文件名自动编号（默认关闭） | G12D |
| 311de16 / 726b39a | 检查点：长稳置为最后一步；Verify-Soak 自测与 PS5 编码陷阱 | 收尾 |
| 5e7e5c0 / b5391b7 | Verify-Soak.ps1（纯 ASCII，判据固化） | 收尾 |
| cbd8bd5 / 389eafd / e919d32 / 8ee9b89 / b0dfba6 / a356582 / 2031031 | 统一报告草稿、需求映射审计、用户文档与收尾状态 | G11 |
| 3f0679b | G10 报告、G06B 接缝根因、G12 边界卡 | 收尾 |
| d8f2edc | Validate-Package.ps1 PS5 兼容修复 | 收尾 |
| b9270b4 | 冻结 0.8.0-rc.62 | G10 |
| a1b9507 | G06B Edge 滚动诊断（scrollY 真值+逐步证据） | G06B |
| 9b89c0a | G01 指针定位与 M4 转路由稳定化 | P0/P1 |
| 55ba1f1 | 冻结 0.8.0-rc.61 | G10 |
| 88a1e5c | 扩展顺序交接范围 | 交接 |
| 633ecd0 | G09 平台/离线矩阵 | G09 |
| ec5c685 / e096244 | G08 对比与附件证据/测试 | G08 |
| b4076c7 / caa7c97 | G07B 租约竞态修复与证据（ADR-0084） | G07B |
| 61d6acd / 78080e3 | G07A 光标首帧负结果保留（ADR-0083） | G07A |
| 52dbc58 / 24e3ccb | G06B 真实 Edge 长页尝试与证据 | G06B |
| f6aee5c / ce4280e | G06A OCR/QR 证据与测试 | G06A |
| 45f276e / 3dc2aae | G05 历史/存储证据与测试 | G05 |
| fbd6bb2 / c887b31 | G04 贴图菜单键盘焦点与 20 贴图交互 | G04 |

（G01–G03 及更早批次见各阶段报告，不重复。）

## 4. 阶段状态总表

| 阶段 | 状态 | 阶段报告 | 关键证据根 |
|---|---|---|---|
| G01 | 完成（闭环 3/3 稳定，指针夹具加固） | Handoff-G01-2026-11-08.md | artifacts/handoff/G01/… |
| G02 | 完成 | Handoff-G02-2026-11-08.md | artifacts/handoff/G02/… |
| G03 | 完成（含验收修复 `49be068`） | Handoff-G03-2026-11-08.md | artifacts/handoff/G03/dev-20261108-01 |
| G04 | 开发/自测完成 | Handoff-G04-2026-11-08.md | artifacts/handoff/G04/dev-20261108-01 |
| G05 | 开发/自测完成 | Handoff-G05-2026-11-08.md | artifacts/handoff/G05/dev-20261108-01 |
| G06A | 开发/自测完成 | Handoff-G06A-2026-11-08.md | artifacts/handoff/G06A/dev-20261108-01 |
| G06B | 部分（真实浏览器长截图 SKIP；接缝根因已定位，WGC 为下一假设） | Handoff-G06B-2026-11-08.md（+§9） | G06B/dev-20261108-01、dev-20261109-01-browser、dev-20261109-02-div |
| G07A | 缺陷开放（光标首帧/动画光标；ADR-0083 负结果保留） | Handoff-G07A-2026-11-08.md | artifacts/handoff/G07A/dev-20261108-01 |
| G07B | 完成（租约竞态修复 ADR-0084；光标 FAIL 保留） | Handoff-G07B-2026-11-08.md | artifacts/handoff/G07B/dev-20261108-01 |
| G08 | 开发/自测完成（物理滑块待验） | Handoff-G08-2026-11-08.md | artifacts/handoff/G08/dev-20261108-01 |
| G09 | 部分（本机 Win11 单屏 100% 实测+网络采样；多环境待验） | Handoff-G09-2026-11-08.md | artifacts/handoff/G09/dev-20261108-01 |
| G10 | rc.62 包验证通过；rc.63 已冻结并打包，包验证/性能/长稳待验（§6/§7） | Handoff-G10-2026-11-09.md | G10/dev-20261108-01、dev-20261109-01、Final/dev-20261109-02 |
| G11 | 汇总收尾（本报告） | — | Final/dev-20261109-01、dev-20261109-03…06 |
| G12A/B | 核对既有实现通过 | tasks/Handoff-G12-P2.md | G12A/dev-20261109-01；G08 附件证据 |
| **G12C** | **完成（手工拼接会话，7/7 测试）** | tasks/Handoff-G12-P2.md | artifacts/handoff/G12C/dev-20261109-01 |
| **G12D** | **完成（自动编号，默认关闭，3/3 + 配置单测 20/20）** | tasks/Handoff-G12-P2.md | artifacts/handoff/G12D/dev-20261109-01 |
| **G12E** | **完成最小闭环（批量贴图，3/3）** | tasks/Handoff-G12-P2.md | artifacts/handoff/G12E/dev-20261109-01 |
| G12F | 仅 ADR 草案（信任模型需求级待决，本轮不实现） | docs/ADR/0085-plugin-extension-protocol-draft.md | — |

## 5. 测试总览

- 构建：Release 全解决方案 **0 警告 / 0 错误**（`Final/dev-20261109-08/build.log`）。
- 单测：**202 PASS**（`Final/dev-20261109-08/unit/unit.trx`）。
- **rc.63 最终完整集成：842 PASS / 0 FAIL / 8 SKIP / 850，exit 0，6m28s**（`Final/dev-20261109-08/integration/integration.trx`）。
- 显示输出于 2026-11-09 21:27 恢复：`FrozenWindowCaptureTests` 2/2 通过（`Final/dev-20261109-08/display-check/frozen-display-check.trx`），随后完整集成零失败。此前的像素类失败留档（`Final/dev-20261109-03|04|05|06`）为显示冻结环境问题，非产品回归。
- 本轮新增专项（全部通过）：G12C 手工拼接 7/7、G12D 自动编号 3/3（+ AppSettings 往返单测 20/20）、G12E 批量贴图 3/3、M5 探针 21/21、滚动窗口窗口级测试（`be21cea` 后）。
- SKIP 8 项（全部有明确原因，未删断言）：RawWgcCursorFrames×2、Win32CursorRasterPoc×2、ComparisonTests.NativePreviewDrag、CursorFlagToggleExperiment、ClipboardProbeTests.Isolated、ScrollBrowserTests。
- 需求映射核对（2026-11-09 只读审计）：docs/02 共 32 个需求 ID（CAP-001…008、EDT-001…005、PIN-001…006、HIS-001/002、OCR-001/002、SCR-001/002、REC-001/002、CMP-001/002、QA-001、APP-001/002），逐一核验均在 docs/reports 报告中至少一份出现"需求→实现→测试→证据"映射行，未发现遗漏 ID。G12C/D/E 为 AUX 派生项，映射见 `tasks/Handoff-G12-P2.md`。

## 6. 最终候选 rc.63 与包验证（通过）

- 冻结：`a45a0fa`（csproj `0.8.0-rc.63`）；发布命令 `scripts/Publish.ps1 -Version 0.8.0-rc.63` 成功（exit 0）。
- 产物：`artifacts/packages/SnapFusion-0.8.0-rc.63-win-x64/` 与 `.zip`（151,163,796 B；SHA256 `DACBDF538648F261D0C6CE278B936F9E3ED62F0F513DA947BC3EE02469194A16`）；日志 `Final/dev-20261109-07-publish.log`。
- **包验证（`Final/dev-20261109-08/package-validation/`，exit 0）**：解压包本体运行 23 个探针全部 exit 0——`--m7-poc` 28、`--m6-poc` 19、`--m5-poc` 21、`--m4-poc` 69、`--m3-poc` 10、`--poc` 11、`--activation-poc` 5、`--m8-perf`、`--m8-soak`(6s smoke)、`--ocr-languages-poc` 17、`--pin-interaction-poc` 19、`--pin-management-poc` 19、`--capture-path` 19、`--preview-perf` 6、`--output-perf` 13、`--import-perf` 9、`--pin-capacity` 20、`--pin-wheel` 10、`--editable-history` 10、`--workbench-layout` 32、`--secondary-layout` 20、`--tool-layout` 35、`--startup-recovery` 92。
- 许可证：39 个第三方许可证文件逐文件 SHA256 与仓库一致；运行时：App/Worker/Recording.Worker 3 个自包含 `coreclr.dll` 被实际观测；`validation.json` 生成，ZIP SHA256 复算一致。

## 7. 性能与 8 小时长稳

- rc.61（上一候选，不被借用）：capture-path P50=156.38/P95=165.78ms；overlay P50=134.51/P95=143.79ms（`G10/dev-20261108-01/`）。
- **rc.63 `--m8-perf`（包内运行，`Final/dev-20261109-08/package-validation/performance/report.json`）**：30 个热样本，2560×1440；capture P50=**100.66** / P95=**108.02** ms；overlay P50=**134.50** / P95=**147.23** ms；`measuredSliceWithin200Ms=true`；GDI 对象 17→21（无泄漏迹象）。限制：含 80ms 准备与 GDI 回读，不含全局热键、工作台隐藏、录制暂停与实际选区/复制。
- **8 小时长稳（最后一步，运行中）**：`SnapFusion.exe --m8-soak <dir>`（28800s），候选=rc.63 包本体，证据目录 `artifacts/handoff/Final/dev-20261109-11-soak/`，启动 2026-11-09T13:40:47Z（21:40 CST），PID 17544。期间不运行其他桌面负载。
  - 启动方式记录：GUI apphost 需要用 `Start-Process -ArgumentList @('--m8-soak', '"<dir>"') -WindowStyle Hidden -PassThru -Wait` 承载；前两次尝试（`dev-20261109-09-soak`/`dev-20261109-10-soak`）分别因直接后台启动与重定向 stdout 导致进程立即退出，作为失败留档保留，不作结论。
  - 结束后核验：`scripts/Verify-Soak.ps1 -Report artifacts/handoff/Final/dev-20261109-11-soak/report.json -Samples artifacts/handoff/Final/dev-20261109-11-soak/samples.jsonl`；判据=phase=finished、outcome=passed、elapsedLoadSeconds≥28800、eightHourEvidence=true、allWindowsReleased=true、maximumCycleGapSeconds≤120、requestedSeconds=28800、samples≥2700 且逐行解析/单调/cycles 严格递增。
  - **结果：运行中，结项前回填核验输出。**

## 8. P2 工作包状态（扩展卡）

| 段 | 状态 | 依据/证据 |
|---|---|---|
| G12A 贴图管理 | 核对既有实现完成 | `PinManagementProbe` 19 checks（`G12A/dev-20261109-01/poc/report.json` + pin-management.trx） |
| G12B 测试附件 | 核对既有实现完成 | `BugAttachmentWindow`/`BugAttachmentExport` + G08 证据（截图/备注/用户勾选环境信息 ZIP 导出、取消/失败留内容、不联网） |
| G12C 手工拼接 | **已实现**：`ManualStitchSession`（`IScrollWindowSession`），帧克隆不改原始帧，接缝偏移=重叠行数，撤销/重做/重置（栈上限 100），上限 100 帧/16,777,216 像素/16,384 高，超限抛 `InvalidDataException`；窗口内手工模式复选框+动态接缝滑杆+队列化调整 | `G12C/dev-20261109-01`；`G12CManualStitchTests` 7/7 |
| G12D 自动编号 | **已实现（默认关闭）**：`AppSettings.AutoNumberFiles`（additive，schema 不变），保存默认名 `SnapFusion-yyyyMMdd-HHmmss-NNNN.png`，设置页开关 | `G12D/dev-20261109-01`；`G12DAutoNumberingTests` 3/3 + 配置往返 20/20 |
| G12E 批量处理 | **已实现最小闭环**："批量贴图…"多选导入，逐文件解码贴出，单文件失败隔离并汇总，支持取消并保留已贴出结果，源文件只读 | `G12E/dev-20261109-01`；`G12EBatchPinTests` 3/3 |
| G12F 插件扩展 | 仅 ADR（信任模型/沙箱/权限需求级待决，本轮不实现） | `docs/ADR/0085-plugin-extension-protocol-draft.md` |

## 9. 开放缺陷与待验清单（未关闭、不夸大）

- 环境阻塞已消除（2026-11-09 21:27 显示输出恢复，像素类集成全部通过）；此前失败证据保留于 `Final/dev-20261109-03|04|05|06`，不覆盖。
- G06B：真实浏览器长截图。根因：GDI 捕获的 Chromium 内容滚动后非位精确平移（SY=400 时 d=400 逐行匹配仅 61–161 行，d=399/401 亦有大量匹配）→ 严格拼接器无法接缝；下一可验证假设 WGC 捕获。证据：`G06B/dev-20261109-01-browser`、`dev-20261109-02-div`。（G12C 手工拼接为人工兜底闭环，不改变该自动路径缺陷状态。）
- G07A：录制/首帧光标、动画光标、区域背景偏差（ADR-0083 负结果保留；下一假设 DXGI 桌面复制指针元数据 PoC）。
- CAP-004：阴影/透明/非矩形子窗语义与异常注入未全。
- T09：隔离剪贴板独立窗口站返回 nativeError=183（受会话限制）。
- CAP-008：真实 Hex/RGB 系统剪贴板复制待真机复核。
- 环境待验（G09 矩阵）：Win10 22H2、125/150/200% DPI、双屏负坐标、4K/200%、HDR、RDP、睡眠/拔插、Explorer 重启、登录启动/升级回滚/卸载、干净系统断网/无 VC++ 运行库。
- 物理输入待验：中文 IME、物理鼠标拖拽滑块、真机贴图菜单交互（自动化明确使用自有窗口与合成消息，不冒充物理输入）。
- 8 小时长稳：运行中（`Final/dev-20261109-11-soak`），结束后以 `Verify-Soak.ps1` 核验并回填 §7。

## 10. 证据索引速查

- 各阶段证据：`artifacts/handoff/Gxx/…`（G01–G12E、P01Fixes、Final）。
- rc.63 发布：`artifacts/handoff/Final/dev-20261109-07-publish.log`。
- rc.63 最终回归：`Final/dev-20261109-08/`（build.log、unit、integration、display-check）。
- rc.63 包验证：`Final/dev-20261109-08/package-validation/`（validation.json + 各探针报告）。
- rc.63 性能：`Final/dev-20261109-08/package-validation/performance/report.json`。
- rc.63 8 小时长稳：`Final/dev-20261109-11-soak/`（运行中；09/10 为启动方式失败留档）。
- 历史失败留档（显示冻结）：`Final/dev-20261109-03|04|05|06/`。
- rc.62 包验证：`Final/dev-20261109-02/package-validation-run1|run2/`。
- 已取消长稳（不作结论）：`G10/dev-20261109-01/diag-6s/soak/`。
- 任务卡：`tasks/Handoff-G04-G11.md`、`tasks/Handoff-Extended-Completion.md`、`tasks/Handoff-G12-P2.md`、`tasks/ACTIVE_HANDOFF.md`。

## 11. 未完成/待验项汇总（一句话版）

G06B 真实浏览器长截图（WGC 下一假设）、G07A 首帧/动画光标、CAP-004、T09 隔离剪贴板、CAP-008、中文 IME、物理输入、多屏/DPI/HDR/RDP 环境矩阵、G12F（仅 ADR）、8 小时长稳核验（运行中，最后一步）。G12C/D/E 已实现并有测试证据；rc.63 完整回归、包验证与性能采集已通过。

**结项：本轮扩展开发交付，待原Codex统一验收，已停止修改。**

## 12. 用户追加：UI 现代视觉重设计（rc.64）

用户 2026-11-09 追加要求：使用 UI UX Pro Max Skill 重设计 Windows 桌面软件界面，达到现代商业软件视觉水平，优化导航布局、图标、字体、配色、交互反馈和深浅色主题，同时保持现有功能不变。

- **设计基线**（技能检索结果）：Flat Design；青绿主色 `#0D9488`、橙色主操作 `#EA580C`、浅色背景 `#F0FDFA`、卡片白、深色文本 `#134E4A`；深色主题对应深青黑背景与 `#2DD4BF`/`#FB923C`；字体使用 Windows 11 系统字 `Segoe UI Variable Text/Display`（回退 Segoe UI/YaHei UI），无新增字体许可。
- **实现**：新增 `UiTheme`（主题切换、`DwmSetWindowAttribute` 深色标题栏、矢量图标目录、无 Application 测试环境回退）与 `Themes/Light.xaml`、`Themes/Dark.xaml`；`App.xaml` 统一 Button/TextBox/ComboBox/CheckBox/RadioButton/TabControl/ScrollBar/Expander/GroupBox/ListBoxItem/ToolTip/Window 样式，含 150–200ms 级联悬停、按下、键盘焦点环与禁用态；工作台改为品牌栏 + 命令分区卡片 + 状态卡 + 画布卡，主截图按钮使用橙色 CTA，所有按钮文案与行为保持不变；设置新增“外观”页（浅色/深色/跟随系统），工作台右上角一键切换并持久化到 `AppSettings.Theme`（additive 字段，schema 版本不变）；编辑器工具栏在深色下作用域保持浅色以保证可读。
- **测试与证据**：构建 0 警告/0 错误；单测 202/202；完整集成 **842 PASS / 0 FAIL / 8 SKIP / 850，exit 0**（`artifacts/handoff/UI/dev-20261109-07/integration/integration.trx`）；此前 `dev-20261109-05` 全量出现 6 项环境/顺序敏感失败，隔离复跑 33/33 通过（`dev-20261109-06`）且全量复跑零失败，失败留档不删；工作台布局探针明/暗各 **32/32**（`dev-20261109-03/light|dark`，含 `1120x820.png` 截图）；设置/工具窗口探针 **20/20、35/35**（`dev-20261109-04`）；`--ui-poc` 生成明色 `workbench.png`/`settings.png`。
- **rc.64 包**：`SnapFusion-0.8.0-rc.64-win-x64.zip`，151,181,022 B，SHA256 `E87D86E292B11FEB14DEEC86164102538CC39BD4B58E238538697BE5998E8AC8`；包验证 `artifacts/handoff/UI/dev-20261109-08/package-validation/` exit 0：23 个包内探针全部通过（含 `--workbench-layout` 32、`--secondary-layout` 20、`--tool-layout` 35）、39 个许可证哈希一致、3 个自包含运行时被观测。
- **rc.64 性能**（包内 `--m8-perf`）：capture P50 **100.78** / P95 **107.63** ms；overlay P50 **140.61** / P95 **147.25** ms；30 热样本，`measuredSliceWithin200Ms=true`，GDI 17→21。
- **8 小时长稳（通过）**：`artifacts/handoff/UI/dev-20261109-09-soak/`，rc.64 包本体，PID 29836，2026-11-09 23:54:54 CST 启动，`outcome=passed`、`elapsedLoadSeconds=28800.13`、`eightHourEvidence=true`、`cycles=2825`、`workerRuns=471`、`maximumCycleGapSeconds=10.51`、`allWindowsReleased=true`、峰值 WorkingSet 288,239,616 B / Private 204,410,880 B / GDI 104 / USER 73 / Handles 553、`actionP95Ms=411.49`；`samples.jsonl` 2825 行。`scripts/Verify-Soak.ps1` 14 项判据全部通过（`passed=true`，exit 0，输出 `SOAK_VERIFY_PASS samples=2825 elapsed=28800.1273822 cycles=2825`）。长稳在最后一次行为变更（`6898649`）之后、无其他桌面负载条件下真实运行满 28800s。
- **前一候选 rc.63 长稳处置**：UI 改版属新的行为变更，rc.63 的 28800s 长稳在 4436.5s / 436 轮时以 STOP 文件优雅取消（`dev-20261109-11-soak`，`outcome=cancelled`），**该证据不作为长稳结论**；rc.63 的回归/包验证/性能成绩保留为前一候选历史，不借用于 rc.64。

## 13. 用户追加：界面 v2 重构（rc.65，参考 gpui-kit 设计规范）

用户反馈“GUI 不好看、快捷键不支持自定义”，并指定参考 `D:\AI\SKILLS\gpui-kit`。该技能为 Rust/GPUI 实现，但其**设计规范（gpui-kit-design-guides）是规范性的**，本轮按其原则重构 WPF 界面：

- **规范要点落地**：主任务（截图→输出）占据唯一强调位，其余命令为安静样式；用尺寸/字重/间距与发丝线分隔建立层级，不再堆叠嵌套卡片；颜色全部改为语义令牌（background/surface/sidebar/muted/primary/border/focus/danger），组件内不写死色值；有限圆角刻度（8/12）与 2/4/8/12/16 间距刻度；控件具备可见的悬停/按下/焦点/禁用态；图标统一线性矢量且图标按钮带无障碍名称与提示；空白画布给出图标+文案的空状态。
- **界面结构**：工作台改为**左侧常驻导航栏**（回到截图区 / 更多工具 / 本地历史 / 设置 + 底部主题切换，每个入口同时保留原有可见命令）+ **扁平应用栏**（品牌 + 当前全局截图快捷键）+ **分组命令行**（截图/输出/偏好之间用竖线分隔）+ 发丝线分隔的“更多工具”折叠区 + 状态行（圆点 + 文本）。
- **快捷键自定义（用户明确指出的缺口）**：设置“快捷键”页改为**可录制**——每项显示组合键胶囊，点“录制”后直接按下组合键（Esc 取消）、支持“重置”恢复默认、重复组合即时提示（“与「截图」重复”）、保存前仍由 `AppSettings.Validate` 兜底拒绝重复；工作台应用栏常显当前截图快捷键，设置窗口可从工作台“快捷键…”直达该页。
- **验证**：构建 0 警告/0 错误；单测 202/202；完整集成 **843 PASS / 0 FAIL / 8 SKIP / 851**（`artifacts/handoff/UI2/dev-20261110-06/integration/integration.trx`，含新增 `ShortcutRecordingTests` 1 例：录制→键位胶囊更新→保存后 `CaptureKey=0x41`）；原“重复快捷键被拒绝”用例改用新录制交互并通过（`dev-20261110-05`）；工作台布局探针明/暗各 **32/32**（`dev-20261110-02`，含截图）；设置/工具窗口探针 **20/20、35/35**。
- **rc.65 包**：`SnapFusion-0.8.0-rc.65-win-x64.zip`，151,186,193 B，SHA256 `63235FB9C33CC62877581D95EF250F6EC909F8C0C0A84C4BC98C375659D063FC`；包验证 `artifacts/handoff/UI2/dev-20261110-07/package-validation/` exit 0：23 个探针全通过（含 workbench-layout 32、secondary-layout 20、tool-layout 35）、39 许可证、3 运行时。
- **rc.65 性能**（包内 `--m8-perf`）：capture P50 **102.92** / P95 **106.72** ms；overlay P50 **140.45** / P95 **150.04** ms；`measuredSliceWithin200Ms=true`；GDI 15→19。
- **8 小时长稳**：按用户 2026-11-10 指示**取消**，不作为结论。`artifacts/handoff/UI2/dev-20261110-08-soak/`（rc.65 包本体，PID 21148，2026-11-10 21:55:06 CST 启动）在 418.21s / 41 轮时以 STOP 文件优雅取消（`phase=finished`、`outcome=cancelled`、41 行样本），进程随后按需结束；证据保留但不构成任何长稳结论。
- **长稳策略变更（用户指示，2026-11-10）**：后续未经用户明确要求，不再执行 8 小时长稳测试；交付以构建、单测、完整集成、布局/窗口探针与包验证为准，长稳在报告中按“未执行/已取消”如实登记。
