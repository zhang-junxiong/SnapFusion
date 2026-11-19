# SnapFusion 开发接手与分阶段验收计划

> 历史交接文档。当前 1.0 本机使用版已交付，后续工作以[当前状态](IMPLEMENTATION_STATUS.md)和[1.0 验收记录](../artifacts/packages/SnapFusion-1.0.0-win-x64.validation.md)为准；本文中的旧路径、版本和任务调度不再生效。

**2026-11-10核心体验验收：不予放行。** 最新rc.65虽有大量开发侧自检证据，仍存在选区后强制转工作台、可编辑下拉框空白及画布/主题问题。下一轮优先执行[核心截图与GUI整改任务](../tasks/Handoff-UX-Core-Polish.md)，详见[图文验收方案](reports/UX-Acceptance-and-Remediation-2026-11-10.md)；暂停新增P2功能，旧问题不豁免。长稳按用户最新指示不默认执行。下列历史开发完成表述不是本次体验验收结论。

**最新顺序接手安排（2026-11-09）：用户希望另一账号Agent尽可能完成更多实际工作。现按[扩展接手任务卡](../tasks/Handoff-Extended-Completion.md)执行：先收尾当前批次及P0/P1，再推进有明确边界的P2，最后对实际交付版本统一验证、送原Codex验收。不是并发开发。旧文档G11必须结束/G12不授权的范围限制由扩展任务卡替代；需求基线、所有开放问题和禁止公开发布/push/merge等约束不变。下列旧调度保留历史含义。**

**最新调度（2026-11-08，用户明确授权）：G04→G05→G06A→G06B→G07A→G07B→G08→G09→G10→G11共10阶段连续开发，逐阶段自检、提交与留证，最终统一送原Codex验收；不再逐阶段停等放行。G12不在本轮范围，公开发布/push/merge未授权。严重问题与阻断性决策按[连续开发任务卡](../tasks/Handoff-G04-G11.md)处理。本次只调整协作规则，不改变需求基线、验收标准或既有失败状态。G03限定验收证据及修复49be068继续有效，从包含b7e5ca3及本次调度文档的最新HEAD接手，不能用旧送验分支覆盖。**

更新日期：2026年11月8日。交接对象：后续开发Agent。验收负责人：原开发会话中的Codex，由用户将阶段交付送回该会话验收。

**当前已有可运行RC60，M0至M7已交付垂直切片，M8尚未完成。后续Agent负责开发；原Codex负责审查、验收及必要修复。G04至G11按本次用户授权连续推进，每阶段保留独立自检记录，最终停止修改并统一交原Codex验收。** 本文是当前接手入口和协作约定，不替代docs/00至12的需求基线，不表示软件已达到日用替代或正式发布标准。

## 一 接手位置与版本事实

真正项目根目录是：

```text
D:\AI_Project\SnaFusion\SnapFusion_V3_完整开发文档_无REA\SnapFusion_V3
```

外层`D:\AI_Project\SnaFusion`不是解决方案根。分支为`dev/m0`，解决方案为`SnapFusion.slnx`。开始前重新检查Git，保留所有用户和其他Agent的修改；禁止reset/clean、覆盖工作树、自动push/merge或发布。

| 项目 | 首次交接时事实（历史快照） |
|---|---|
| 最新代码检查点 | `8b5934fc65e293919b58689ef84e3e1d6c700259`，窗口候选遮挡修复WIP，**未验收、未打包** |
| 前一个已记录的诊断提交 | `94dc954`，Win32光标合成PoC与动画反例，产品未改变 |
| 当前固定可运行包 | `artifacts/packages/SnapFusion-0.8.0-rc.60-win-x64.zip` |
| RC60源码基线 | `5112571`；后续`13b16a5`记录包验收、`282bab6`记录RC47八小时结果 |
| RC60包大小 | 155,612,908 bytes |
| RC60 SHA256 | `A9A5F8C0D7C35F7C467265D13D8B089EA33762B3FE31078432C9FE7A5AD9CC22`，交接时再次核对一致 |
| 当前项目版本字段 | 仍为`0.8.0-rc.60`；因此不能仅凭版本字段认定最新源码等于RC60固定包 |
| 本机历史实测环境 | Windows 11 Pro 25H2，build26200.9457，RTX5060Ti，64GB，2560×1440单屏100% |
| 工具 | 仓库`.tools/dotnet/dotnet.exe`，SDK10.0.403、运行时10.0.14；如用Python，现有`D:\Dev\Conda\python.exe`，文本显式UTF-8 |
| 长测状态 | RC47八小时已结束且实际exit0；当前没有需要接管的八小时任务，不要重启或继续轮询旧进程 |

上表保留首次交接事实；当前代码接手基线以文首最新调度和阶段验收报告为准。另开分支/工作区须包含最新验收修复及文档；同目录先检查实际HEAD和工作树，不能假定无人修改。

`artifacts/`中的历史日志、PNG、TRX和固定包主要是本机证据，不保证随Git克隆带走；`.tools/`也需检查实际可用性。换机器/工作区时先核对证据是否可访问，只转移明确属于本项目的测试产物，缺失就如实登记，不能声称自己复核过。非Windows开发环境可以做代码审查与可执行的单测，但WPF/Win32/正常入口验收仍须回到真实Windows环境。

### 现有完成程度

- M0环境/技术PoC、M1截图闭环、M2编辑贴图、M3可靠性、M4离线OCR/历史、M5长截图、M6录制、M7对比/附件，都有真实实现、测试和历史候选包。
- M8已处理多轮真实问题：异步预览/导入/输出、隐私遮挡、透明像素保留、贴图恢复、退出清理、录制为截图让路、GIF颜色/动画稳定、未完成导出回收、裁剪后文字与编号越界等。
- **32条原始FR中P0有15条、P1有15条、P2有2条，目前没有完整FR被正式标为全部验收通过。** “垂直切片已交付”“某专项通过”“完整FR验收”“正式发布”必须分开记录。附加AUX/NFR映射另见状态表，不能混入32条FR虚增完成率。
- 不是从零重建，也不应重写成熟模块。先收敛缺陷和完整使用链路，缺什么补什么。

### 最近可信测试基线

| 范围 | 实际结果与限制 |
|---|---|
| RC60完整源码回归 | 单测202 PASS；集成755 PASS/2 FAIL/3 SKIP，共957 PASS/2 FAIL/3 SKIP。一个新增测试比较错误随后修正；另一个窗口录制首帧缺光标仍开放。不能改写原完整结果 |
| RC60修正后编辑专项 | 170 PASS；固定包内编辑组件85 PASS；不是新完整回归 |
| RC60固定包 | 21组484项功能检查、39份许可哈希及3个包内运行时通过；正常入口14项、7个App进程exit0 |
| RC47固定包长稳 | 28800.16秒负载，2826轮、471次worker，窗口全部释放，实际exit0，1013个归档文件哈希不变。只覆盖RC47规定负载，不覆盖RC60或最新源码 |
| 光标Win32 PoC | 构建0警告/0错误、单测202 PASS；显式PoC10 PASS；默认相关10 PASS/4 SKIP。动画测试PASS只表示完成观测，已证明当前复制路径会冻结动画 |
| 当前未验收窗口修复 | 旧实现普通/RTL两例均失败；修复后窗口生命周期专项5 PASS、766ms、exit0。**没有运行此修复的完整构建/单测/集成回归，没有覆盖层Tab到导出闭环，没有新包** |

详细证据：[状态映射](IMPLEMENTATION_STATUS.md)、[发布门禁](RELEASE_GATES.md)、[RC60报告](reports/M8-TextCrop-2026-11-08.md)、[RC47八小时报告](reports/M8-RC47-EightHour-2026-11-08.md)、[光标PoC报告](reports/M8-CursorRaster-2026-11-08.md)。不要将历史报告中的“下一步”机械视为当前任务；当前顺序以下文为准。

## 二 必须遵守的边界

1. Windows10/11 x64；.NET10、C#、WPF、Win32；离线优先。厂商支持条件与实际验证系统分别记录，不能擅自删掉Windows10目标。
2. 不安装、不调用REA；不反编译PixPin、Snipaste或其他商业软件；不逆向。遇阻先查官方文档、经许可审查的公开实现、PoC、性能剖析，保存难点证据。
3. 截图、复制、保存、贴图优先。OCR/滚动拼接/录制本机引擎保持worker隔离、预算、取消、超时和核心让路，不能为方便合并回主进程。
4. 默认本地处理，不上传屏幕、OCR或剪贴板内容；日志脱敏。测试只使用自有图案/文字。外部文件不可信，保留路径、大小、解码和来源覆盖保护。
5. 每次编辑前`git status --short`；最小改动，沿用项目模式，不清理或重构无关代码。第三方库、模型、原生二进制先审许可及分发条件，再记录版本和SHA256。
6. 失败日志、TRX、PNG、原包不得覆盖或删除。每次运行用新证据目录。SKIP/未测/失败不算通过；偶发失败之后复跑成功不能自行关闭缺陷。
7. 原生窗口消息、UIAutomation、组件测试、真实物理输入分别标注。当前Win11可实测；Win10、混合DPI等缺少设备的项目保留操作步骤，禁止假称通过。
8. 不改用户日常剪贴板、系统光标、屏幕排列或默认数据目录来强行获得测试通过。真实剪贴板/重启Explorer/登录启动/磁盘满/断电等使用专用测试账户、会话、虚拟机或测试盘。
9. 本地构建、修复、测试和可追踪提交可自主完成；不可自动push、合并、公开发布、改写历史或删除用户数据。放宽性能指标、减少平台/需求范围等产品决定必须由用户明确接受，验收人也不能代替用户放宽。
10. 本轮用户已把主开发交给其他Agent，原Codex不再自主扩展功能。此协作安排优先于`11_AGENT_WORKFLOW.md`中旧的“Codex主导编码”分工，需求本身不变。

## 三 阅读顺序与代码导航

新Agent先按顺序读完一次：`00_START_HERE.md` → `01_PRD.md` → `02_FUNCTIONAL_REQUIREMENTS.md` → `03_UX_INTERACTION.md` → `04_TECH_ARCHITECTURE.md` → `05_DATA_AND_CONFIG.md` → `06_NONFUNCTIONAL_SECURITY.md` → `07_TEST_ACCEPTANCE.md` → `08_ROADMAP_TASKS.md` → `09_DECISIONS_AND_RESEARCH.md` → `10_CODEX_MASTER_PROMPT.md` → `11_AGENT_WORKFLOW.md` → `12_RELEASE_USER_GUIDE.md`。

随后读本交接、`IMPLEMENTATION_PLAN.md`的冲突裁决、`IMPLEMENTATION_STATUS.md`、`RELEASE_GATES.md`、`DEPENDENCIES.md`和当前阶段关联ADR/报告。旧ADR不要批量重读；先检索需求ID与目标文件。

| 模块 | 主要入口与验证位置 |
|---|---|
| 核心几何/选择 | `src/SnapFusion.Core/Geometry`、`Capture/SelectionModel.cs`；Unit几何/选择测试 |
| 截图和窗口边界 | `src/SnapFusion.Capture.Windows/GdiCaptureProvider.cs`、`Win32WindowLocator.cs`、`DpiAwarenessScope.cs`；`CaptureOverlayWindow.cs`、`WorkbenchWindow.cs`；SelectionUi、FrozenWindowCapture、WindowLocator系列 |
| 标注与输出 | `src/SnapFusion.Editor/`；App `EditorView.cs`、`EditorSurface.cs`、`Services/ImageTransfer.cs`；Annotation、EditorNativeGesture/Text、AsyncOutput、ReplacementFlow系列 |
| 贴图 | `src/SnapFusion.Pin.Windows/`；App `Services/PinSessionService.cs`；PinWindow、恢复/原生菜单相关测试与App探针 |
| 设置、历史、隐私 | `src/SnapFusion.Infrastructure/`、`src/SnapFusion.History/`；App `Services/HistoryService.cs`、`HistoryWindow.cs`、`SettingsWindow.cs`；持久化、EditableHistory、M3Security测试 |
| OCR与二维码 | `src/SnapFusion.Ocr/`、`src/SnapFusion.Qr/`、`src/SnapFusion.Worker/`、`SnapFusion.Worker.Protocol/`；App高级工具窗口及Services；语言/worker测试 |
| 长截图 | `src/SnapFusion.Scroll/`；App `ScrollCaptureWindow.cs`及Services的ScrollTarget/Driver/WorkerSession；Scroll系列测试 |
| 录制 | `src/SnapFusion.Recording/`、`src/SnapFusion.Recording.Worker/`；App `RecordingWindow.cs`、`Services/RecordingWorkerClient.cs`；Recording/Gif/LargeGif系列 |
| 对比与附件 | `src/SnapFusion.Compare/`；App `ComparisonWindow.cs`、`BugAttachmentWindow.cs`、`Services/BugAttachmentExport.cs`；Comparison/BugAttachment测试 |
| 应用入口与发布 | App `App.xaml.cs`及Services；`src/SnapFusion.App/Diagnostics/`；`tests/SnapFusion.StartupProbe/`；`scripts/` |

上表中未写全的文件名是检索线索，先用`rg --files`核对实际路径，不臆造路径。PowerShell用`rg -g '*Tests.cs' tests`，不要把Unix式路径通配符直接传给rg。

## 四 开发与验收协作规则

### 阶段状态与连续开发授权

`待开发 → 开发中 → 开发完成/自测完成、待统一验收 → 验收退回/验收通过`。存在未完成需求、失败或环境缺口时标为“部分完成/环境待验”，不能写全部自测通过。

- 用户已授权连续执行G04至G11共10阶段。阶段结束完成独立提交、报告、原始证据、需求映射，再直接进入下一阶段；不等待原Codex逐次回复。开发Agent不能自行写“验收通过”。
- 逐阶段做完整Release构建、全部单测、必要定向/集成/UI验证；阶段任务要求完整集成时执行完整集成。G11在最终代码上执行完整回归。命令、退出码与FAIL/SKIP均保留。
- 新引入的失败先分析并修复，不能一边堆功能一边把回归推到末尾。已登记问题须保留归属与证据，在对应阶段解决；无法解决时明确影响和剩余条件，不能自行豁免。
- 缺设备、隔离会话或外部环境时记录“环境待验”、复核步骤和依赖，可以继续不依赖该条件的工作；所有受影响验收门禁仍未通过。不得伪造Win10/多屏/IME/剪贴板/8小时实测。
- 发现核心截图不可用、隐私泄露或数据丢失，立即停止新功能推进，先保护证据并修复及回归；无法安全修复则停止并报告。需要改变产品承诺、降低指标、扩大权限或作其他阻断性产品决定时停等用户/验收人决定。
- 最终统一送验（或上述阻断送验）后停止修改，修复窗口由原Codex独占；从验收后的HEAD继续，不用旧分支覆盖修复。未获最终验收不能发布，时间经过或无人回复不等于通过。
- 桌面/UI/性能/长稳测试串行，不争用桌面。此授权不自动启动其他Agent或后台任务；由用户把最终报告送回原会话。

### 每阶段自检与最终送验必须包含

1. G编号、涉及FR/T编号、基线HEAD、提交HEAD、分支及工作树状态。
2. 修复前可重现行为、修复后行为、改动文件和设计理由；关键决策ADR。
3. 实际执行命令、退出码、PASS/FAIL/SKIP数量；原始日志/TRX路径。不能只写“测试通过”。
4. 必要的真实UI、像素、文件哈希、媒体解码或性能样本证据；说明环境、输入方式、测量起止点。
5. 失败及修复历程、仍开放的问题、未执行项与操作步骤。
6. 若生成本地候选包：版本、源码提交、ZIP/关键程序集SHA256、解压包测试和正常入口结果。没有包就写未打包。
7. 更新需求ID→代码→测试映射及任务状态。阶段记录写“Gxx开发/自测完成，待统一验收，继续Gyy”；有缺口明确写“部分完成/环境待验”。最终写“G04至G11已完成本轮开发与自检，待原Codex统一验收，已停止，未进入G12”，并逐项列出未完成内容。

阶段报告建议放`docs/reports/Handoff-Gxx-日期.md`，任务卡放`tasks/Handoff-Gxx.md`，原始证据放`artifacts/handoff/Gxx/独立运行目录/`。已有文件继续更新，缺少的任务卡在进入该阶段时按本计划创建。验收结论写入报告独立的“验收人结论”段，并更新下面状态表。

## 五 阶段顺序与最终验收点

| 阶段 | 目标 | 当前调度/历史验收状态 | 验收负责人 |
|---|---|---|---|
| G01 | 接管基线并完成当前窗口候选修复 | 限定范围验收通过，见2026-11-08验收记录 | 原Codex |
| G02 | 截图完整交互、边界与核心响应 | 限定范围通过；完整FR/2 FAIL/11 SKIP仍开放，见[G02验收](reports/Handoff-G02-Acceptance-2026-11-08.md) | 原Codex |
| G03 | 编辑、隐私遮挡、输出与剪贴板 | **限定范围验收通过**；真实IME/T09/CAP-008/P95待验，见[验收记录](reports/Handoff-G03-Acceptance-2026-11-08.md) | 原Codex |
| G04 | 贴图真实交互、焦点和恢复 | 已授权连续开发；[专项任务卡](../tasks/Handoff-G04.md) | 原Codex |
| G05 | 历史、隐私、存储故障与退出 | 已授权连续开发 | 原Codex |
| G06A | OCR语言与二维码完整交付 | 已授权连续开发，独立自检记录 | 原Codex |
| G06B | 长截图真实应用与降级 | 已授权连续开发，独立自检记录 | 原Codex |
| G07A | 录制光标问题与方案取舍 | 已授权连续开发，问题不自动豁免 | 原Codex |
| G07B | 录制租约、导出与故障恢复 | 已授权连续开发，独立自检记录 | 原Codex |
| G08 | 图片对比与现有附件流程 | 已授权连续开发 | 原Codex |
| G09 | 平台、离线与干净环境矩阵 | 已授权验证；缺环境列待验 | 原Codex |
| G10 | 固定候选性能与八小时稳定性 | 已授权本地候选与验证，不缩短长稳 | 原Codex |
| G11 | 最终发布材料和完整门禁 | 本轮终点，汇总送验并停止；不公开发布 | 原Codex |
| G12 | P2增量 | 不在本轮授权范围 | 原Codex |

### G01 接管基线与窗口候选

关联CAP-004、NFR-003。第一阶段必须从这里开始，不从录制PoC或重建解决方案开始。

1. 完成阅读与环境/Git核对。确认`8b5934f`中六个文件已在接手分支，复现现有五例；保留旧版两个FAIL日志。
2. 审查`Win32WindowLocator.ClipToAncestors`新增的MapWindowPoints/ChildWindowFromPointEx过滤：普通/RTL、零偏移映射、非客户区、禁用/隐藏/销毁、重挂父节点、叠放顺序、深层窗口上限与成本。
3. 当前实现仅矩形命中。检查透明/非矩形子窗口的可接受语义与失败降级，不把它宣称为逐像素遮挡检测。必要修改保持最小范围。
4. 补实际CaptureOverlayWindow异步候选→Tab循环→确认→冻结像素导出闭环。独立自有进程作为被截图对象；覆盖层不应被识别为目标。可移动自有窗口到当前指针下，不移动全局指针冒充物理鼠标测试。
5. 构建、单测、窗口/选区/冻结截图相关集成；记录处理复杂子窗口时的响应和资源释放。补齐ADR-0079状态、任务卡及CAP-004映射。

已有文件：`Win32WindowLocator.cs`、同目录`NativeMethods.cs`、Integration的`WindowLocatorFixture.cs`、`WindowLocatorLifecycleTests.cs`、`WindowLocatorOcclusionTests.cs`、`docs/ADR/0079-filter-occluded-child-window-candidates.md`。证据在`artifacts/M8/window-occlusion-before.log`、`window-occlusion-after.log`及`window-occlusion-trx/`。

**送验G01并停止。五例通过不是该阶段已通过；不自行把版本改成RC61并宣称交付。**

### G02 截图完整交互与边界

关联CAP-001至008、T01至06、T14、NFR-001/003/010。

- 验证真实入口：热键/按钮→隐藏自家工作台和管理窗→冻结→区域或窗口选择→确认/取消。按状态检查Esc，Shift约束、1物理像素方向键、重选、双击及失焦。
- 处理CAP-004仍未解决的“窗口阴影边缘”语义：当前选项是DWM可见框与GetWindowRect隐形调整边框，不能直接等同于完整阴影。先对自有标准/无边框/工具窗验证并提出有依据的实现或限制，再由验收人审查，不擅自删需求。
- 延时3/5/10秒、取消、菜单/弹窗捕获；取色RGB/HEX、倍率及屏幕边缘；受限内容/HDR反馈不做绕过或伪造检测。
- 保留RC59录制让路结果；测完整入口至覆盖层，而非只测GDI函数。先做当前可用环境；多屏/4K/HDR硬件项记入G09。
- 物理热键与第三方常驻程序冲突、真实鼠标完整链路若未执行，不能以WM消息取代。

**送验G02并停止。**

### G03 编辑输出与剪贴板

关联EDT-001至005、T07至10、T23、NFR-005/010。

- 九类标注在裁剪、旋转、缩放、边距下的创建/选中/拖动/缩放/样式/删除/撤销重做，含快速释放、Esc、捕获中断。复用现有原生手势与RC60文字测试，不重复搭空壳测试。
- 实际中文输入法、长文字/多行、双击编辑、取消/空白/不可容纳文本；十次撤销重做核对图像。RC60裁剪修复必须保留。
- 最终隐私遮挡只采样当前合成结果；异步旧帧不得重新露出敏感内容。原图/可编辑历史必须明确选择，默认与敏感模式验证磁盘行为。
- PNG/JPEG真实保存框、覆盖拒绝/确认、失败重试、透明像素和源文件保护；WebP按编码器支持基线，不为了补列表引入未经审查依赖。
- 在可覆盖剪贴板的专用会话验证PNG/位图兼容格式→画图/文档/日常聊天应用粘贴，以及外部图→贴图。T09此前隔离窗口站创建失败；不得把SKIP或内存编码当作粘贴通过。
- 测截图到实际剪贴板P95≤300ms，注明样本、尺寸和时间起止；不能用“复制准备”时间代替。

**送验G03并停止；缺专用剪贴板环境则明确待验。**

### G04 贴图交互与恢复

关联PIN-001至005、T11至14、APP-002、NFR-002/003/010；现有PIN-006功能只做回归。

- 当前图/文件/外部剪贴板三来源；20张混合尺寸与透明图；实际连续滚轮、鼠标锚点、拖动、菜单、关闭、置顶、透明度、快捷键与焦点。
- 真实菜单键盘导航和Esc：既往原生探针未取得有效焦点的情况不能算通过。
- 穿透后实际点击下层，再从托盘/热键恢复，T12按P0门禁。旋转/镜像/原尺寸、锁定/分组状态下不得产生迟到缩放。
- 正常退出、周期快照、受控崩溃、读取失败/容量不足后的恢复；旧图不能被遗漏或错误清理。跨屏与拔插在G09实际执行。
- 保留alpha/RGB、原图与显示尺寸分离、批量释放以及恢复失败的隐私策略。大图API单次耗时不能代替连续输入最终呈现延迟。

**完成G04自检、独立提交和报告后继续G05，保留待统一验收状态。**

### G05 历史隐私与故障恢复

关联HIS-001/002、APP-001/002、EDT-005、T10/14/20/21/23、NFR-005/006/008。

- 历史分页/搜索/标签/收藏/坏图/索引重建/容量清理；当前选择和预览一致，迟到异步结果不覆盖新选择。
- 关闭历史、敏感模式、默认不保留OCR文本；按次保留可编辑原图、取消保留、再次输出回收、删除与退出屏障，实际检查测试数据目录。
- 用受控小容量盘、独立ACL目录或虚拟机验证磁盘满/无权限/写入中断，不能只靠文件锁声称完成；不填满系统盘、不修改真实用户权限。
- 退出时有保存、复制、OCR/长图/录制/对比/附件任务：取消、重试、明确放弃、晚到回调、嵌套消息循环与资源释放保持一致。
- 正常入口配置/单实例/恢复测试必须先确认专用配置环境。不要绕过StartupProbe的保护条件或临时搬走真实用户数据。

**完成G05自检、独立提交和报告后继续G06A。**

### G06A 离线OCR与二维码

关联OCR-001/002、AUX-001、T15/16、NFR-004/005/008。

- 当前中英混合引擎与新增英语/德语提供者已有实现。逐个核对模型选择、实际识别结果、缺包/不支持/损坏错误、透明图、取消/超时/强杀后复用；引擎不支持的置信度不能伪造。
- 独立干净系统验证Tesseract提供者的VC++ v14 x64运行库要求；运行库目前不随包分发、不自动安装。包能启动不代表全部语言可推理。
- 既往官方英文V5模型只加载成功但推理失败的PoC不可当可用模型；不得把失败模型重新塞进产品。
- OCR结果编辑/复制、默认文本不落盘；二维码生成/识别/保存/贴图和取消，识别出的URL/javascript只作为文本，不自动访问。
- 任意引擎异常时截图/贴图继续可用；离线完整矩阵在G09复核。

**完成G06A独立自检、提交和报告后继续G06B，不合并两阶段证据。**

### G06B 长截图

关联SCR-001/002、T17/18、NFR-004。

- 当前已实测RichEdit自动滚动、WPF无位移后手动降级。补实际浏览器固定导航栏、动态加载、横向变化、重复纹理、无重叠、反向和终点场景。
- 自动/手动续拼、预览、停止/取消、错误保留有效部分、回编辑器和导出闭环；不要将拼接失败静默当成功。
- 固定头尾只有足够纹理证据才自动判定；纯色栏不能猜测删除，可明确输入行数。保持接缝像素断言。
- 验证现有100帧/16,777,216输出像素/单边16,384等预算、worker取消强杀、临时资源释放及截图让路。调整预算须有内存证据和ADR。

**完成G06B自检、独立提交和报告后继续G07A。**

### G07A 录制光标缺陷

关联REC-001/002、M8-REC-CURSOR-003、T19、NFR-004。必须先读ADR-0076/0078及原生/合成报告，避免重复已否定方案。

- 原生WGC96会话/840帧中四个开启光标首帧缺失，下一帧402像素；原生开关读回正确，禁用窗口过渡未解决。RC60完整回归真实首PNG也缺失。
- CopyIcon+DrawIconEx静态16首帧精确匹配，但本机等待动画直接21种图像，副本只有一种。此PoC仅在测试内；不能直接集成、固定step=0、任意睡眠或丢首帧来刷绿。
- 若研究公开DXGI指针元数据或其他公开方案，先独立PoC：动画/时序、alpha/XOR、热点、缩放、窗口移动/遮挡、隐藏指针、DPI、资源与性能。不能混叠原生和手工光标，也不能假定静止窗口必有后续帧。
- 完整修复应覆盖窗口/区域原始PNG及最终GIF/MP4逐帧解码，保留首帧和静态内容，且高级模块不拖慢截图。方案仍不成立时保留证据、影响和剩余条件，可继续独立工作但不能关闭问题；需要产品取舍或降低承诺时停止上报。

**完成G07A自检与问题记录后继续G07B；继续工作不等于光标问题通过。阻断性产品决策仍需停止上报。**

### G07B 录制导出与恢复

关联REC-001/002、APP-002、T19/20、NFR-004。

- 处理仍开放的`.lease`间歇共享冲突。保留RC52完整失败和后续只读诊断；不得删排他租约、忽略IOException、任意重试后就称根因修复。
- 区域关闭光标曾出现背景R218而预期R220、容差1的异常，原次无PNG；后续出现时保存原始帧、时间、目标和光标状态，不能放宽容差掩盖。
- 开始/暂停/恢复/停止、尺寸变化、目标关闭、取消编码、实际磁盘满、强杀恢复确认PNG、独占锁重试；旧输出/原始帧哈希保持。
- GIF/MP4在系统与常用播放器播放，核对时长、暂停段、帧率/尺寸、颜色和动态内容；确认GIF静止区域稳定、大图资源预算。
- RC58未完成导出回收和RC59截图让路已修复，必须回归，不能重新引入临时残留或约420ms的旧延迟。

**完成G07B自检、独立提交和报告后继续G08，未解决的租约/导出问题保持开放。**

### G08 对比与现有附件

关联CMP-001/002、QA-001、T22、NFR-005/008/010。

- 实际拖动滑块/透明度/阈值、A/B不同尺寸与整数手工配准、取消/替换输入、大图预算、导出差异全分辨率；保护A/B原文件，包括目录联接别名。
- 对比失败/强杀后可继续截图/贴图；保存框取消/覆盖/退出清理可重试。
- 已有Bug附件的备注、清单、哈希与环境信息显式勾选；默认不附敏感信息，不擅自扩大采集范围；ZIP失败/取消不留下冒充成功的文件。

**完成G08自检、独立提交和报告后继续G09。**

### G09 平台离线与干净环境

关联NFR-003/005/007/009、APP-001/002、T01至06/09/12至16及各模块场景。

建立逐项矩阵，每行记录OS版本/SKU、GPU驱动、屏幕布局与DPI、固定包SHA、步骤、预期、实际、证据及结论。至少覆盖：

- Windows10目标环境与Windows11；100/125/150/200%；单屏/双屏100%+150%；左侧负坐标；1080p/1440p/4K200%。
- SDR/HDR反馈、RDP、锁屏/断连恢复、睡眠唤醒、显示器拔插、贴图回可见区。
- 专用账户Explorer重启后的托盘、登录启动开关、热键与单实例；干净系统无已安装.NET时运行自包含包，OCR额外原生运行库依赖如实验证。
- 禁网后截图→编辑→复制/保存→贴图→OCR→长截图→录制→对比；记录网络审计证据。没有上传代码不等于禁网全流程通过。
- 便携包升级/回滚边界、配置迁移、收藏/标签/原图/贴图恢复及卸载后的数据保留选择；只操作测试副本。

设备不可用就给用户可照做的步骤，保持“未执行”。不得用几何模型测试冒充多屏实测、用正常启动冒充干净机全功能验证。

**完成G09矩阵与可执行验证后继续不依赖缺失环境的G10工作；未测平台逐项登记待验，最终发布规则不降低。**

### G10 固定版本性能与长稳

关联NFR-001/002/004、T11。前面代码稳定后再冻结候选，记录源码commit、ZIP/EXE/DLL哈希、系统与负载。

- 至少30个有效热样本，分别报告完整截图入口至覆盖层P50/P95、实际剪贴板P50/P95；目标分别≤200ms/≤300ms。冷启动另列，不混用部分链路时间。
- 空闲内存目标≤150MB，说明Private/Working Set口径；20贴图连续真实交互、大图与高级worker压力下的卡顿、资源回落和截图优先。
- 固定候选运行8小时，不替换其目录中的DLL。记录所有采样、句柄/GDI/USER、UI响应、worker、错误、实际进程退出码以及结束时哈希。
- 既有`--m8-soak`约定先读对应探针和报告；RC47规定负载不是8小时录像，不夸大。不能只看到报告“passed”就忽略进程未退出或采样中断。
- 长稳/性能期间不并行运行会抢桌面或显卡的UI测试。发现错误回到相关阶段修复；影响核心路径的修复后重新冻结并验证，不能移植旧包成绩。

**完成G10自检后继续G11材料汇总；未达指标须优化，无法达到则保留失败，涉及指标变更停等用户决定。缺少8小时证据不能宣称长稳完成。**

### G11 最终送验与发布材料准备

关联全部P0/P1、NFR-008/009。

- 完整Release构建、Unit、Integration；为失败/跳过逐一给出判定，不把已知缺陷当作默认豁免。P0验收T01至15全部通过，P1 T16至23逐项声明范围与结果。
- 生成新的本地固定包，核对App、两个worker、原生库、模型、许可证和运行时；从真正解压包运行功能与正常入口。包内组件测试与ProgramMain正常入口必须分开标注。
- 更新需求→代码→测试→证据矩阵、CHANGELOG、USER_GUIDE、DEPENDENCIES、RELEASE_GATES、全部开放问题和升级/卸载说明。
- 固定ZIP不可覆盖。源代码/测试/文档/包来自哪个提交要能追溯，打包后文档变更不得声称已进入旧ZIP。
- 无blocker/critical；平台和性能限制如涉及缩减承诺，必须有用户明确决定。通过本阶段也不授权自动公开发布、push、签名服务付费或部署。

**汇总G04至G11全部证据、失败与待验项，统一送原Codex验收并停止修改；不进入G12，不公开发布。**

### G12 可选P2（本轮不授权）

PIN-006分组/锁定/批量关闭/布局预设、QA-001附件已存在部分实现，先补真实使用验收。AUX-002自动截图编号、AUX-003批处理、AUX-004插件扩展未实现；编辑器编号标注不等于自动截图编号。仅在P0/P1稳定后逐项立任务卡、审许可/安全边界、实现真实闭环并单独送验，不能用占位入口充数。

## 六 已知问题与禁止误判

| 问题 | 证据与下一步 |
|---|---|
| 窗口候选 | G01遮挡修复、G02全局alpha=0顶层修复已限定验收；阴影配置/透明子窗/非矩形及完整CAP-004仍开放 |
| 录制开启光标首帧缺失 | `tasks/M8-recording-cursor-stability.md`；RC60原PNG `artifacts/M8/rc60-full-cursor/window-phase-1-frame-0.png`，SHA256 `9B7837FFDC1FF51DE9C7AD2FA033EDBDC3E043A23431FC52A30A7E542BD9C9FD`；G07A |
| 录制租约共享冲突 | [租约报告](reports/M8-RecordingLease-2026-11-07.md)、[导出诊断报告](reports/M8-RecordingCursorExport-2026-11-07.md)；保留自有失败目录`C:\Users\14852\AppData\Local\Temp\SnapFusion-recording-test-e5eb3aab45d84417845718524c7ef28b`，不要当垃圾清理；G07B |
| 区域录制背景像素偏差 | 原失败R218/预期220且容差1，无原PNG；未证明根因，与光标首帧问题分开保留；G07B |
| T09剪贴板 | 隔离窗口站创建失败导致SKIP；需专用会话实际粘贴与性能；G03/G09 |
| 物理输入与硬件环境 | Win10、多屏/DPI/4K/HDR/RDP/唤醒/拔插、真实托盘/菜单/IME尚未完成完整验收；G02至G04/G09 |
| 原生依赖与真实存储故障 | 干净机OCR运行库、磁盘满/ACL/断电、升级卸载及禁网矩阵；G05/G06A/G09 |
| 当前候选长稳 | RC47结果已完成，但不能覆盖RC60或WIP；G10冻结最新候选重做 |

旧报告可能保留已修复问题的历史状态。例如临时编码文件遗留已在RC58修复，核心受阻截图延迟已在RC59改善，裁剪文字/编号已在RC60修复；不要重新将其列为未修复，也不能删除其失败证据。

## 七 构建测试与证据命令

以下是后续执行模板，**不是声称已在当前WIP上执行过**。从真实项目根运行；先读脚本参数和测试副作用。每次换一个不存在的目录，保存输出后立即记录退出码。执行失败先停下来分析，不用连续重跑覆盖记录。

```powershell
Set-Location -LiteralPath 'D:\AI_Project\SnaFusion\SnapFusion_V3_完整开发文档_无REA\SnapFusion_V3'
git status --short
git log -5 --oneline
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
& .tools/dotnet/dotnet.exe --info

$gateEvidence=Join-Path (Get-Location) ('artifacts/handoff/G01/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $gateEvidence -ErrorAction Stop | Out-Null
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore *> (Join-Path $gateEvidence 'build.log')
$buildExit=$LASTEXITCODE
if ($buildExit -ne 0) { throw "Build failed: $buildExit" }
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=unit.trx' --results-directory $gateEvidence *> (Join-Path $gateEvidence 'unit.log')
$unitExit=$LASTEXITCODE
if ($unitExit -ne 0) { throw "Unit tests failed: $unitExit" }
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~WindowLocatorLifecycleTests|FullyQualifiedName~SelectionUiTests|FullyQualifiedName~FrozenWindowCaptureTests' --logger 'trx;LogFileName=targeted.trx' --results-directory $gateEvidence *> (Join-Path $gateEvidence 'targeted.log')
$targetedExit=$LASTEXITCODE
if ($targetedExit -ne 0) { throw "Integration tests failed: $targetedExit" }
git -c core.safecrlf=false diff --check
```

已有还原资产时用`--no-restore`；新环境缺资产才按既有源/版本restore，不随手升级包。`--no-build`必须对应刚构建且未再次编辑的测试程序集。若有新增测试，检查过滤器确实执行了它们。

完整集成前保留产品光标证据；原生诊断单独显式运行，避免把预期可复现的已知问题与默认产品回归混为一谈：

```powershell
Remove-Item Env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE -ErrorAction SilentlyContinue
Remove-Item Env:SNAPFUSION_CURSOR_RASTER_EVIDENCE -ErrorAction SilentlyContinue
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path $gateEvidence 'product-cursor'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=integration-full.trx' --results-directory $gateEvidence *> (Join-Path $gateEvidence 'integration-full.log')
$integrationExit=$LASTEXITCODE
```

保留`integrationExit`及全部失败再分析；不要因exit1删除日志。原生诊断另选新目录设置`SNAPFUSION_CURSOR_STARTUP_EVIDENCE`或`SNAPFUSION_CURSOR_RASTER_EVIDENCE`，详细命令见对应报告；无变量会明确SKIP。产品光标断言仍默认执行，不得跳过以获得全绿。

本地候选打包模板如下；`rc.N`是待替换占位符，先确定未占用的新版本并更新项目版本，不覆盖RC60。生成本地包不是公开发布授权。

```powershell
& ./scripts/Publish.ps1 -Version '0.8.0-rc.N'
& ./scripts/Validate-Package.ps1 -ZipPath 'artifacts/packages/SnapFusion-0.8.0-rc.N-win-x64.zip' -OutputDirectory 'artifacts/handoff/Gxx/package-validation-独立编号' -IncludeM8 -IncludeLanguages
& ./scripts/Test-NormalStartup.ps1 -Executable '实际解压目录/SnapFusion.exe' -OutputDirectory 'artifacts/handoff/Gxx/normal-startup-独立编号' -NoBuild
Get-FileHash -LiteralPath 'artifacts/packages/SnapFusion-0.8.0-rc.N-win-x64.zip' -Algorithm SHA256
```

正常入口测试有专用配置保护，先核对`tests/SnapFusion.StartupProbe/Program.cs`和脚本，若已有用户数据/运行实例妨碍保护条件，用专用测试环境，不擅自挪走或删除。组件包验证若采用复制测试宿主并替换包内程序集，必须记录每个DLL的来源/哈希；不能写成正常ProgramMain验证。

## 八 当前交给开发Agent的指令

> 接手SnapFusion，按tasks/Handoff-G04-G11.md连续完成G04至G11共10阶段；先读本计划、该连续任务卡、G03验收报告和G04专项任务卡，并按顺序核对docs/00至12。检查Git与当前HEAD包含49be068、b7e5ca3及本次连续开发调度，保留deliverables/和已有修改。逐阶段实现真实闭环、构建测试、独立提交、报告与需求映射，正常情况下直接继续下一阶段，不逐阶段停等。严重问题先停新功能并修复，阻断性决策停等；缺环境如实登记，可继续独立工作，不能冒充通过。最终汇总送原Codex统一验收并停止，不进入G12、不push/merge/公开发布、不用REA或商业逆向。

原Codex负责最终审查、复跑与必要修复。用户把最终HEAD和汇总报告送回原会话即可；连续开发许可不等于提前通过验收。历史G01至G03报告的逐阶段放行语句保留审计意义，后续调度以本次用户授权和连续任务卡为准。
