# 实现与验证状态

**2026-11-20，用户六项反馈：**常用工具图标和文字标签、贴图后不弹回工作台、呈现层细边框、逐帧拖选反馈、独立录制页和公开二进制手动更新已实现。源码仓库保持私有。构建 0/0，单元 325 PASS；第二轮完整集成 1132 PASS / 4 FAIL / 26 SKIP，4 项区域录制颜色失败在未修改旧基线同样复现，未关闭。矮窗导航 276 检查通过。最终 `1.0.1-ux.5` 专项 324 PASS / 0 FAIL / 1 SKIP，单元 325 PASS；实际 ZIP 26 组 / 891 检查与包 GUI 30 图 / 121 检查通过，交接 P95 88.0657ms。公开 Release 已发布，包内客户端匿名下载及哈希校验通过。源码仍私有；完整回归与最后修正的专项分列，不拼接为全绿。详细结果见[本轮报告](reports/UX-Followup-2026-11-20.md)，需求→代码→测试见[UXF 任务卡](../tasks/UX-Followup-2026-11-20.md)。

**2026-11-19，基础截图与 GUI 精修候选已交付：** 原 Codex 直接实现跟手预览、实体移动、四角缩放、可拖动工具栏、短间隙保护、屏幕入口快捷编辑，以及窄工具轨、设置分层和持久热键警告。构建0/0，单测303通过；完整集成1128通过/3失败/26跳过，两个光标夹具取整修正后6项补验全过，保留同色光标时序观察项，不拼接成单轮全绿。源码真实GUI26图/117项通过，交接热P95=53.6946ms。`1.0.1-ux.2`实际包26组/813检查通过，39许可证及3运行时核验通过，截图首屏P95=81.0938ms；包系统指针GUI被SetCursorPos失败阻断，旧1.0对照同样失败，明确待复验。不是全项目/多环境验收声明；固定1.0包未改。见[实施报告](reports/UX-Polish-Implementation-2026-11-19.md)及[候选包验证](../artifacts/packages/SnapFusion-1.0.1-ux.2-win-x64.validation.md)。

**2026-11-12，1.0本机使用版完成：** 用户已明确当前Windows 11单屏本机范围，管理员离线暂不授权并记录未验收；8小时检查取消。最终1.0包功能813项、GUI99项、普通启动与恢复211项、光标6项/64冷首帧均通过；快捷编辑P95=78.3373ms、截图首屏148.8766ms达标。用户数据13条目恢复，1146个包文件及ZIP校验一致，无测试进程残留。产品逻辑沿用rc.86，只调整版本号和文档。其他环境不在本次验收声明内。见[1.0交付验证](../artifacts/packages/SnapFusion-1.0.0-win-x64.validation.md)。下方为历史阶段记录。

**2026-11-12，rc.86 本机短时验收完成：** 单元303通过；完整集成1119通过/1个夹具前置条件失败/23跳过，该夹具定位问题修正后18项补验全部通过，包含64次冷首帧和8张区域首帧，产品源码与完整回归时哈希一致。快捷编辑36样本P95=58.0913ms，截图正常/受阻P95=125.4776/162.6889ms，视觉99项通过。固定包813项、GUI99项、普通启动211项、包内光标6项/64冷首帧及180秒短测已通过，全部1146个包文件最终哈希不变，用户数据13条目恢复。管理员离线验证及1.0支持范围待用户确认；用户取消8小时检查，不计通过。详见[本轮报告](reports/Local-Acceptance-2026-11-12.md)。以下为历史阶段记录。


**2026-11-12，录制光标修复推进（build-05）：** 用户已要求继续修复，不再沿用旧版“保留首帧问题”的豁免。窗口首内容保留、静态首帧补偿、光标归属回退与动画每相几何验证已实现；build-03本机定向16通过/0失败/0跳过，共享Windows Wait实际18相两轮快照/绘制与句柄生命周期补测通过。build-05新增动态背景软件ANI验证通过：77张输出含4张首图、67个递增背景标记，真实两相逐像素零错位且无内容/时间回退；静态背景的变热点/尺寸各4张首图也通过。区域夹具改自有CUR后，8个DXGI原始首帧均与独立GDI验证的WGC基准逐RGB零容差相等。ANI采用有界、可选的未文档化元数据探测，不可用时明确失败；本机证据不能代替Windows 10兼容性。首轮全量集成1082通过/12失败/26跳过，其他问题继续修复，仍待最终完整回归和实际包验收，不据此放行1.0。用户已明确取消本轮8小时长稳检查，仅保留短时检查；8小时项未执行、不计通过，也不再作为本轮阻塞。实现、负结果与边界见[ADR-0087](ADR/0087-preserve-first-window-content-and-validate-animated-cursor-geometry.md)。下列rc.85及更早结论保留为历史版本记录。

**2026-11-12，rc.85 发布前系统复查完成：** 六处新GUI与功能问题已修复；构建零警告/零错误，单元303通过。完整集成1076通过/2失败/15跳过；浏览器夹具问题已单独补验通过，剩余产品失败为用户已接受保留的窗口录制首帧缺光标，不宣称全量全绿。实际ZIP26组813项、快捷视觉26图/99项、普通启动/输出/恢复211项通过，快捷编辑两轮P95=69.9212/58.4451ms，截图首屏144.5663ms。原用户数据12条完整恢复，无测试进程遗留。见[复查报告](reports/Final-Audit-2026-11-12.md)及[交付说明](../artifacts/packages/SnapFusion-0.8.0-rc.85-win-x64.validation.md)。正式1.0外部环境门禁尚未全部验证。下方为历史固定结果。

**2026-11-12，rc.84 全界面布局本机验证完成：** 设置、历史、贴图和辅助工具内部布局已整理。build-08零警告/零错误；最终相关回归503通过、0失败、2项显式视觉/延迟包装跳过，这两项已另用实际包CLI覆盖。实际ZIP26组805项检查通过，39许可证及3运行时核验通过；截图首屏热30样本P95=121.111ms，395个源文件哈希一致。用户退出旧版后，快捷编辑26图/99项通过，两轮完整36样本P95为81.7229ms、79.1222ms，均≤100ms；普通启动、文件输出、贴图及崩溃恢复5组211项通过。原用户数据12个条目完整恢复、前后哈希一致，无遗留测试进程。见[布局报告](reports/Layout-2026-11-12.md)与[验证说明](../artifacts/packages/SnapFusion-0.8.0-rc.84-win-x64.validation.md)。

**2026-11-12，rc.83 导航整改本机交付完成：** 同窗导航、完整工具箱和功能归属修复已集成；快捷窗口在首次选区操作后隐藏初始化，最终选区绑定后显示。构建0警告/0错误，372项相关回归通过；实际ZIP的25组717项功能检查、26张状态图/99项视觉检查、普通启动与恢复211项通过。两轮完整36样本热P95为67.6949/67.4076ms，截图首屏P95为139.1404ms。393个源文件哈希一致，原用户数据12个条目完整恢复，无自有进程残留。首轮性能采样因自有窗口归属检查中止，未计作通过；该记录和rc.76–82失败均保留。录制首帧光标仍按用户决定保留问题记录，详见[导航整改报告](reports/Navigation-2026-11-12.md)及[交付验证](../artifacts/packages/SnapFusion-0.8.0-rc.83-win-x64.validation.md)。

**2026-11-12，rc.75 界面候选本机交付完成：** 工作台、设置、编辑器、原位工具条与原创应用图标精修已集成。构建0警告/0错误、241项相关回归通过；实际包24组519项、39许可证/3运行时、26张状态图/99项视觉检查及普通启动/恢复211项通过。完整36样本热P95=79.8573ms，达到100ms要求；389个源码哈希一致，原用户数据完整恢复，无自有包进程残留。详见[界面报告](reports/GUI-Polish-2026-11-12.md)及[交付验证](../artifacts/packages/SnapFusion-0.8.0-rc.75-win-x64.validation.md)。录制首帧光标按用户决定保留，未执行8小时长稳，正式外部环境验收仍开放。以下 rc.73 及更早内容均为对应版本的历史记录。

**rc.73当前固定候选：** Quick在松手后原计时内准备隐藏HWND后再显示。build49零警告/零错误，169项相关回归通过；实际包24组519项、39许可证/3运行时、普通入口/恢复211项、26PNG/95项通过。完整36样本热P50/P95=75.3708/93.2879ms，通过100ms门槛；短测5轮/6.0125161秒，未执行8小时。380个源码哈希一致，原用户日志恢复，无自有包进程遗留。录制首帧按用户决定保留问题记录，外部环境矩阵及正式发布验收仍待完成。[当前交付说明](../artifacts/packages/SnapFusion-0.8.0-rc.73-win-x64.validation.md)。下列rc.72及更早表述均为历史阶段，不再要求决定性能延期。

**rc.72当前固定候选：** build47零警告/零错误；实际包24组/519项、39许可证/3运行时、普通入口/恢复211项、视觉26PNG/95项通过。短测5轮/6.0014971秒，无自有进程遗留，原默认日志恢复一致。实际包完整36样本热P95=100.8215ms，性能仍未达到100ms；录制首帧按用户决定保留问题记录，性能项后续范围待决定。[交付说明](../artifacts/packages/SnapFusion-0.8.0-rc.72-win-x64.validation.md)。下列rc.70/71记录为历史。

**rc.71当前源码：** 在rc.70基础上避免重复初始DPI布局，build45零警告/零错误、51项相关回归通过；完整36样本热P95=89.6728ms，实际包待验。rc.70包101.0318ms失败保留，录制首帧问题按用户决定继续记录。

**rc.70 后续源码状态：** 选区到Quick的同线程交接及未Show时取消清理已修复，build44零警告/零错误，171项定向回归通过，26PNG/95项通过；完整36样本热P95=76.8925ms。实际固定包待验，录制首帧风险保留，详见[交接报告](reports/Remediation-Quick-Handoff-2026-11-11.md)。以下rc.69结论保持对应旧候选的独立范围。

**当前状态（2026-11-11）：rc.69 本地可测试候选已生成，正式验收未通过。** 实际ZIP的24项探针、519项常规检查、39份许可证、3个包内运行时全部通过，普通启动及受控崩溃恢复合计211项通过。包内M8覆盖层P95为182.3802ms，沿用原200ms测量片段；6秒短稳5轮完成、窗口释放，不是8小时长稳。产物位置与SHA256见[发布门禁](RELEASE_GATES.md)及[本轮报告](reports/Remediation-2026-11-11.md)，ZIP保留不覆盖，包中说明为打包时快照。

最近 build36 零警告/零错误，仅修正诊断初始前台条件，产品功能源码未变。此前build35第四轮全量为 **1042 通过 / 2 失败 / 14 跳过 / 1058 项（8分55秒）**；两项失败是新增UX前台窗口前置检查（命中预期自有窗口、前台Edge），延迟冷样本0即停。随后focused22为 **1通过 / 1失败**，两轮分别记录，不拼接为全量通过。

原位编辑、初始ROI外扩、显式窗口阴影边缘、普通HWND/HRGN表面、上下文属性、主题跟随与数据型扩展已有实现。本轮 NativeSurface、Quick39、ROI/核心流程、拖选提示及原生像素读取器8项通过；`visual08` 26张PNG逐张检查95/95通过。录制让路真实apphost正常/阻塞两组准备P95为27.5181/110.2591ms，合成就绪P95为105.6686/188.5111ms，满足原160/200ms门槛。

**Quick响应性能和录制首帧光标可靠性继续开放。** 最新交付包 `package-ux-rc69-01` 视觉26PNG、95项检查通过；延迟完整36样本（冷1、预热5、热30）的热P50为91.8405ms、P95为122.7807ms，未达100ms。打包前ux-final-10的P50 81.8641ms/P95 116.5243ms失败（冷120.5525ms、热最大124.4564ms）、Quick07的114.3266ms失败及08/09/full04未完成采样均保留，不以重复运行追单次绿色。首帧原时序与独立观察各8次本轮通过，但区域/窗口首帧历史反例仍开放。真实输入/中文IME、隔离剪贴板/外部粘贴、多屏DPI/HDR/RDP/Win10及恢复环境证据不能由本机通过替代。

详细证据和后续状态以[发布门禁](RELEASE_GATES.md)、[本轮整改报告](reports/Remediation-2026-11-11.md)与[任务清单](../tasks/Remediation-2026-11-11.md)为准。**下文是既有阶段的历史记录**；“最新”“运行中”“待决”等表述只代表当时状态，不替代本轮结论，也不将已实现的ROI外扩、阴影配置或扩展继续列作缺少功能。

**2026-11-10核心体验验收：不予放行。** 最新rc.65虽有大量开发侧自检证据，仍存在选区后强制转工作台、可编辑下拉框空白及画布/主题问题。下一轮优先执行[核心截图与GUI整改任务](../tasks/Handoff-UX-Core-Polish.md)，详见[图文验收方案](reports/UX-Acceptance-and-Remediation-2026-11-10.md)；暂停新增P2功能，旧问题不豁免。长稳按用户最新指示不默认执行。下列历史开发完成表述不是本次体验验收结论。

**最新界面 v2（2026-11-10，用户反馈“GUI 不美观、快捷键不能自定义”，指定参考 gpui-kit 技能）**：在 rc.64 视觉基线上按 gpui-kit 设计规范重构界面并冻结 rc.65（实现提交 `5d4a402`，版本 `77cf4df`）。要点：左侧常驻导航栏、扁平应用栏与分组命令行、语义化色板令牌（背景/表面/侧栏/悬停/按下/焦点/危险）、统一 8px 圆角与可见键盘焦点环、空状态图标+文案、矢量图标统一；**快捷键改为可录制**（键位胶囊显示、点“录制”后按键、Esc 取消、重置、重复组合即时提示），工作台应用栏常显当前截图快捷键。验证：构建 0/0；单测 202/202；完整集成 **843 PASS / 0 FAIL / 8 SKIP / 851**（`artifacts/handoff/UI2/dev-20261110-06/integration/integration.trx`，新增 `ShortcutRecordingTests`）；明/暗工作台布局探针各 32/32（`dev-20261110-02`），设置/工具窗口 20/20、35/35；rc.65 包验证 23 探针全 exit 0（`dev-20261110-07/package-validation`），包 151,186,193 B / SHA256 `63235FB9C33CC62877581D95EF250F6EC909F8C0C0A84C4BC98C375659D063FC`；性能 capture P50 102.92/P95 106.72ms、overlay P50 140.45/P95 150.04ms。**8 小时长稳按用户 2026-11-10 指示取消**（`UI2/dev-20261110-08-soak`，PID 21148，启动 2026-11-10 21:55:06 CST，418.21s / 41 轮后以 STOP 文件优雅取消，`outcome=cancelled`）；**后续未经用户明确要求不再执行 8 小时长稳测试**，交付以构建、单测、完整集成、布局/窗口探针与包验证为准，长稳按“未执行/已取消”如实登记。rc.63/rc.64 的成绩保留为历史，不借用于 rc.65。开放缺陷（G06B 浏览器接缝、G07A 首帧光标、CAP-004、T09、CAP-008、中文 IME/物理输入/多环境矩阵）全部保持待验，不宣称验收通过。

**最新 UI 重设计（2026-11-09，用户追加需求）**：在 rc.63 功能基线上完成现代视觉系统与明暗主题，冻结为 rc.64（`6898649` 代码提交；包 `SnapFusion-0.8.0-rc.64-win-x64.zip`）。新增 `UiTheme` + `Themes/Light|Dark.xaml`、统一控件样式/矢量图标/键盘焦点、工作台命令卡片与主题切换、设置“外观”页（浅色/深色/跟随系统）及持久化；编辑器在深色下保持浅色工具栏。验证：构建 0/0；单测 202/202；完整集成 **842 PASS / 0 FAIL / 8 SKIP**（`artifacts/handoff/UI/dev-20261109-07/integration/integration.trx`；此前 `dev-20261109-05` 的 6 项失败在隔离复跑 33/33 与全量复跑中均未复现，留档不删）；工作台布局探针明/暗各 32/32（`dev-20261109-03`），设置/工具窗口探针 20/20、35/35（`dev-20261109-04`）；rc.64 包验证 23 探针全 exit 0（含 workbench-layout/secondary-layout/tool-layout）、39 许可、3 运行时（`dev-20261109-08/package-validation`）；性能 capture P50 100.78/P95 107.63ms、overlay P50 140.61/P95 147.25ms。**8 小时长稳在 rc.64 上已真实运行满 28800s 并通过核验**（`dev-20261109-09-soak`，启动 2026-11-09 23:54:54 CST，`outcome=passed`、`elapsedLoadSeconds=28800.13`、`cycles=2825`、`workerRuns=471`、最大轮间隔 10.51s、`allWindowsReleased=true`、2825 行样本；`Verify-Soak.ps1` 14 项判据全部通过、exit 0）。rc.63 的包验证/性能/完整回归结果保留为前一候选历史，不借用于 rc.64。开放缺陷（G06B 浏览器接缝、G07A 首帧光标、CAP-004、T09、CAP-008、中文 IME/物理输入/多环境矩阵）全部保持待验，不宣称验收通过。

**最新顺序接手安排（2026-11-09）：用户希望另一账号Agent尽可能完成更多实际工作。现按[扩展接手任务卡](../tasks/Handoff-Extended-Completion.md)执行：先收尾当前批次及P0/P1，再推进有明确边界的P2，最后对实际交付版本统一验证、送原Codex验收。不是并发开发。旧文档G11必须结束/G12不授权的范围限制由扩展任务卡替代；需求基线、所有开放问题和禁止公开发布/push/merge等约束不变。下列旧调度保留历史含义。**

**最新执行授权（2026-11-08）：用户已改为G04至G11共10阶段连续开发、逐阶段自检留证、最终统一验收；不再逐阶段停等。G12、公开发布、push/merge不在授权内。详见[连续开发任务卡](../tasks/Handoff-G04-G11.md)与[总交接计划](DEVELOPMENT_HANDOFF.md)。此调整只改变协作顺序，不改变测试结果、需求标准或任何开放门禁；下列阶段放行限制为历史记录。**

G10/G11收尾（2026-11-09，连续开发批次，**非验收结论**）：最终候选 rc.62 已冻结（`b9270b4`）并发布 `SnapFusion-0.8.0-rc.62-win-x64.zip`（SHA256 `91751EAAC131189DC86F6C3DFEB2C6654D0567E48003EDE621A2AAAB011560D3`）；包验证（修复 `Validate-Package.ps1` PS5 兼容后重跑，`artifacts/handoff/Final/dev-20261109-02/package-validation-run2/`）exit 0：包内探针 m7=28/m6=19/m5=21/m4=69/m3=10/poc=11 全部通过、39 个许可证文件逐文件哈希一致、3 个自包含包内运行时（App/Worker/Recording.Worker）被观测。最近一次完整回归 `artifacts/handoff/Final/dev-20261109-01/`：单测 202 PASS、集成 829 PASS/0 FAIL/8 SKIP。P0/P1：G01 指针夹具加固、M4 转路由顺序修复（9b89c0a）、G07B 租约同步（caa7c97）。**8 小时长稳正在 rc.62 候选上真实运行**（`artifacts/handoff/G10/dev-20261109-01/`，PID/启动时间与核验步骤见 ACTIVE_HANDOFF），rc.62 的 `--m8-perf` 与最终回归安排在长稳结束后补跑，结果回填[统一交付报告](reports/Handoff-Extended-Final-2026-11-09.md)。P2：G12A 贴图管理/G12B 测试附件以核对既有实现通过（含 pin-management 19 checks、BugAttachment G08 证据）；G12C–F 未开始（边界卡 `tasks/Handoff-G12-P2.md`）。开放缺陷（G06B 浏览器接缝、G07A 首帧光标、CAP-004、T09、CAP-008、中文 IME/物理输入/多环境矩阵）全部保持待验，见统一交付报告清单。最终状态为"待原Codex统一验收"，无验收通过声明。

历史G03验收：**G03限定范围通过，仅放行G04，完成停等验收，G05及后续锁定。** 验收测试修复`49be068`，产品源码未改；EDT-001/002→EditorView/EditorSurface→EditorAnnotationTransformTests真实控件样式与命令路由，EDT-005→EditorSurface/AnnotationPreviewRenderer→PrivacyCompositionTests确定性旧帧拦截、超时与故障注入负对照（ADR-0033），EDT-003→ImageTransfer/WorkbenchWindow→透明PNG与真实保存框。构建0/0、单测202、专项437 PASS/1 SKIP、完整集成818 PASS/1 FAIL/5 SKIP，30例子集均通过，保存框52/52。唯一FAIL仍为G07B `.lease`；真实IME/物理输入、T09/CAP-008/实际剪贴板P95仍待验，不升级完整FR/发布状态。见[G03验收](reports/Handoff-G03-Acceptance-2026-11-08.md)与[G04任务](../tasks/Handoff-G04.md)。以下送验记录保留历史。

历史G02验收：G02限定范围通过，仅放行G03，完成停等验收。验收代码`4d40273`（含`cf7c679`、`d96ce54`）：修复全局alpha=0顶层候选，补强复杂窗口实际覆盖层、Shift恢复、非零移动/尺寸断言与真实就绪计时。构建0/0、单测202、定向37通过；完整集成781 PASS/2 FAIL/11 SKIP，G02子集17全部通过。CAP-004阴影/透明子窗/非矩形、真实输入/平台、录制租约和本次区域夹具越屏、全部SKIP仍开放；未打包，任何完整FR状态不升级。映射：CAP-004→Win32WindowLocator/NativeMethods→G02TransparentCandidateTests四例及G02WindowEnumerationCostTests；CAP-002→CaptureOverlayWindow/SelectionModel→G02CaptureStateTests。见[G02验收](reports/Handoff-G02-Acceptance-2026-11-08.md)与[G03任务](../tasks/Handoff-G03.md)。

G03开发送验（2026-11-08，**非验收结论**，状态“G03待原Codex验收，未进入G04”）：基线`f8bd587`，测试提交`ad73693`。EDT-001/002/004→EditorAnnotationTransformTests（九类×裁剪/旋转/边距/缩放移动缩放样式删除撤销重做18例、快速释放/Esc/捕获中断9例）、既有Annotation/EditorTransforms/EditorNativeGesture/Keyboard/Escape；EDT-005→PrivacyCompositionTests新增异步旧帧不显示未遮挡内容；EDT-003→ImageExportTests透明PNG逐字节、HistoryWindowTests及StartupProbe真实保存框52/52。构建0/0、单测202、新增29、G03专项436 PASS/1 SKIP/437、完整集成817 PASS/1 FAIL/5 SKIP/823。唯一FAIL为G07B `.lease`；T09独立窗口站`nativeError=183`待验，CAP-008真实HEX/RGB系统剪贴板、PNG/位图粘贴与截图到实际剪贴板P95未测。无产品代码变更、未打包。见[G03送验报告](reports/Handoff-G03-2026-11-08.md)。

G04开发自检（2026-11-08，连续开发批次，**非验收结论**）：基线`940e6c2`。PIN-001至005→PinWindow/PinManager/WorkbenchWindow；新增菜单前台宿主与键盘Up/Down/Enter/Esc、分组取消待处理滚轮；新增混合20贴图alpha/显示独立性、80次连续滚轮几何与菜单键盘测试。贴图专项92 PASS，真实`--pin-recovery`22/22、`--simulate-crash`41/41；构建0/0、单测202、完整集成821 PASS/2 FAIL/5 SKIP/828。FAIL为G07A区域录制光标与G07B `.lease`；外部剪贴板来源、物理输入、跨屏/长稳仍待验。未打包。见[G04报告](reports/Handoff-G04-2026-11-08.md)。

G05开发自检（2026-11-08，连续开发批次，**非验收结论**）：HIS-001/002、EDT-005、APP-001/002→HistoryRepository/HistoryWindow/HistoryService/EditableHistory；新增真实窗口搜索/收藏/标签/50条分页，以及自有临时目录ACL拒绝写入失败保留测试，产品代码未改。构建0/0、单测202、G05专项237 PASS、完整集成824 PASS/1 FAIL/5 SKIP/830。唯一FAIL为G07B `.lease`；真实磁盘满/小容量盘、近万条大库、物理输入与OCR文本端到端待验。未打包。见[G05报告](reports/Handoff-G05-2026-11-08.md)。

G06A开发自检（2026-11-08，连续开发批次，**非验收结论**）：OCR-001/002、AUX-001、T15/16→PaddleOcrProvider/TesseractOcrProvider/QrProvider/AdvancedToolsWindow；嵌入模型真实中英混排、Tesseract en/de实际推理、语言切换、缺包/损坏/取消/强杀恢复、二维码真实worker往返与保存/贴图；新增OCR文本关闭重开不保留回归。构建0/0、单测202、OCR/QR专项52 PASS、AdvancedTools 19 PASS、完整集成825 PASS/1 FAIL/5 SKIP/831。唯一FAIL为G07B `.lease`；干净机无VC++运行库、真实用户截图OCR、第三方扫码器与断网矩阵G09待验。未打包。见[G06A报告](reports/Handoff-G06A-2026-11-08.md)。

G06B开发自检（2026-11-08，连续开发批次，**非验收结论**）：SCR-001/002、T17/18→ScrollTarget/Driver/ScrollStitcher/ScrollWorkerSession/ScrollCaptureWindow；合成18例、采集8例、UI13例、worker6例及真实RichEdit/持久worker通过。新增真实Edge长页尝试：自有配置与本地HTML，GDI捕获到内容帧、定向滚轮送达，但拼接器未找到可靠重叠，明确SKIP并保存两帧证据，未改容差/算法。构建0/0、单测202、滚动36+18 PASS、完整集成825 PASS/1 FAIL/6 SKIP/832。唯一FAIL为G07B `.lease`；真实浏览器固定头/动态加载/横向变化仍待验。未打包。见[G06B报告](reports/Handoff-G06B-2026-11-08.md)。

G07A开发自检（2026-11-08，连续开发批次，**非验收结论**）：REC-001/002、M8-REC-CURSOR-003→WgcCapture；原生24会话诊断复现开启光标首帧 `CursorPixels=0`（1 FAIL/1 PASS），产品PNG光标测试2 PASS。新增不丢帧/不睡眠的 `IsCursorCaptureEnabled` 关开实验：10会话 baselineMissing=0/toggleMissing=1，负结果，未集成；ADR-0083。首帧光标、动画光标、区域背景偏差仍开放，未改产品/容差。见[G07A报告](reports/Handoff-G07A-2026-11-08.md)。

G07B开发自检（2026-11-08，连续开发批次，**非验收结论**）：REC-001/002、APP-002、T19/20→RecordingEngine/Worker/Journal；新增真实强杀后租约释放测试，实测 `WaitForExit` 返回后约52ms才释放排他 `.lease`，原失败为测试恢复竞态；新增2s有界同步（仍持有则抛错），未改产品租约/容差，ADR-0084。录制专项85 PASS/5 SKIP，完整集成826 PASS/1 FAIL/7 SKIP/834；唯一FAIL为G07A首帧光标。真实磁盘满、系统播放器、R218/R220、真实动画光标仍待验。见[G07B报告](reports/Handoff-G07B-2026-11-08.md)。

G08开发自检（2026-11-08，连续开发批次，**非验收结论**）：CMP-001/002、QA-001、T22→ImageDiff/ImageRegistration/ComparisonWindow/BugAttachment；新增不同尺寸手工整数偏移与全分辨率导出测试（PASS），物理HWND滑块拖动尝试因Thumb未启动明确SKIP；产品代码未改。G08专项30 PASS/1 SKIP；完整集成824 PASS/4 FAIL/8 SKIP/836，FAIL为G01外部指针移动2例、WorkerIsolation桌面顺序敏感1例（隔离复跑通过）、G07A光标1例。物理拖动、大图性能、系统ZIP查看待验。见[G08报告](reports/Handoff-G08-2026-11-08.md)。

G09开发自检（2026-11-08，连续开发批次，**非验收结论**）：采集Win11 build26200/2560×1440/100%环境；正常入口`--file-output`探针13次网络采样TCP/UDP=0、52/52检查与归档；源码无网络API命中。Win10、各DPI、双屏/负坐标、4K/HDR/RDP、睡眠唤醒/拔插、Explorer/登录启动、干净机无.NET/无VC++、禁网全流程、升级回滚均登记环境待验，未冒充通过。见[G09报告](reports/Handoff-G09-2026-11-08.md)。

历史G01验收：G01限定范围通过，允许仅进入G02。CAP-004→Win32WindowLocator/CaptureOverlayWindow→G01OverlayClosedLoopTests与窗口生命周期回归；验收人补修采集边界/冻结断言/测试资源隔离，代码`a74708a`。构建0/0、单测202、定向14通过，完整集成771 PASS/1 FAIL/5 SKIP；租约失败不关闭，未打包、完整FR不变。见[验收记录](reports/Handoff-G01-Acceptance-2026-11-08.md)和[G02任务](../tasks/Handoff-G02.md)。以下交接时状态与QA记录保留历史。

首次协作交接历史（2026-11-08，当前调度以文首为准）：后续开发由其他Agent承担，原Codex负责阶段验收与必要修复。先读[开发接手与验收计划](DEVELOPMENT_HANDOFF.md)，仅G01可开始，各阶段必须停等验收。`8b5934f`保存CAP-004兄弟子窗口遮挡过滤候选修复：旧版2 FAIL，专项5 PASS；未做完整回归/UI闭环/新包，未验收。RC60固定包不包含它。

G01（2026-11-08，工程实现阶段，状态「待原Codex验收」，**非验收结论**）：ADR-0079 追加十项审查结论与 Q1/Q3/Q6 裁定，状态仍「候选实现，待交接计划G01验收」；五个 `8b5934f` 源文件保持不动。`CaptureOverlayWindow.cs` 按主理人 U-2 批准的方案 A **仅新增 3 个 public 只读诊断属性**（`CandidateSnapshot`/`CandidateIndex`/`CandidateError`），`git diff` 可核验为「仅新增」、未被任何生产路径调用，**待验收人裁定 U-2**。新增 `tests/SnapFusion.Tests.Integration/G01OverlayClosedLoopTests.cs`：确认闭环 / Esc 取消与资源释放 / 零偏移映射定向三个 `[Fact]`，落地 A-1～A-16（覆盖层自身与同进程 HWND 不入候选、Tab N 次回绕与 `RenderTargetBitmap` 视觉反馈、冻结帧裁切与 PNG 编解码两段逐字节一致、Esc 无输出与句柄释放、5 次 `FindCandidates` 耗时）；零偏移用例仅作 NFR-003 **局部**证明，若 FAIL 按 U-6 先上报，未获单独书面授权不改 `ClipToAncestors`。`CandidateError` 实际异常注入触发标「未执行」，未伪造。任务卡 `tasks/Handoff-G01.md`、报告骨架 `docs/reports/Handoff-G01-2026-11-08.md`、证据 `artifacts/handoff/G01/20261108-022416-g01-eng01/`。历史证据（window-occlusion-before/after.log、两份 TRX、`artifacts/M8/rc60-full-cursor/`、RC60 ZIP 155,612,908 bytes 及 SHA256）完整存在并已核实，未重建、未覆盖。**未打包**、版本字段仍 `0.8.0-rc.60`、未生成候选包、未覆盖 RC60 ZIP；工程师仅做一次本地编译自检，完整构建/单测/集成由 QA 阶段独立执行，不臆造测试结果数字。四级口径：专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布；T01–T06/T14 仅回归参考；**不宣称 CAP-004 / NFR-003 / 任何 FR 完成**，不删 Windows 10 目标，CAP-004 阴影边缘语义留 G02、不删需求；仅矩形命中 ≠ 逐像素遮挡证明。**G01待原Codex验收，已停止，未进入下一阶段。**

G01-S4 QA 独立验证与送验报告收口（2026-11-08，状态「待原Codex验收」，**非验收结论**）：QA 按交接文档 §七 311–360 行在新建唯一证据目录 `artifacts/handoff/G01/20261108-025347-g01-qa01/` 独立执行 6 条命令并立即记录退出码：`dotnet --info` exit0（SDK 10.0.403/Runtime 10.0.14）；Release 构建 exit0、0 警告 0 错误；单测 exit0、**202 PASS / 0 FAIL / 0 SKIP**；定向集成（filter 已扩展为含 `G01OverlayClosedLoopTests`，已打开 `targeted.trx` 核对 3 个新 `[Fact]` 确实执行）**8 PASS / 3 FAIL / 0 SKIP**（该次 PowerShell 会话因 `$ErrorActionPreference='Stop'` 把 dotnet stderr 判为 NativeCommandError 中断，`$LASTEXITCODE` 未及落盘，TRX 为完整权威结果，日志/TRX 保留未删、退出码标 NOT_CAPTURED、不臆造数字）；完整集成（清理 `SNAPFUSION_CURSOR_STARTUP_EVIDENCE`/`RASTER_EVIDENCE`、设 `SNAPFUSION_CURSOR_EVIDENCE=<证据目录>/product-cursor`、产品光标断言默认执行未跳过）exit1、**766 PASS / 4 FAIL / 5 SKIP / 775 总计 / 5m56s**，`integrationExit` 与全部失败保留再分析；`git -c core.safecrlf=false diff --check` exit0。4 FAIL 逐一判定：3 个新增闭环 `[Fact]` 全部因**测试文件** `G01OverlayClosedLoopTests.cs:813` 的 `[DllImport("user32.dll", EntryPoint = "SetWindowPosW", ...)]` 抛出 `EntryPointNotFoundException`（QA 用纯字节扫描 `C:\WINDOWS\System32\user32.dll` 导出表坐实只导出 `SetWindowPos`、不导出 `SetWindowPosW`，项目其余 5 处声明均无 `EntryPoint`），属**测试代码 bug、非产品 `ClipToAncestors` 零偏移假阴性**，夹具在 `SetWindowPos` 平移自有窗口时即中止，`FindCandidates`/覆盖层/Tab/PNG 导出/`Assert.Equal<byte>` 逐字节断言全部未执行；第 4 个 FAIL 是交接文档 §六已登记的「录制租约共享冲突」已知开放问题（G07B）在本轮复现，不自行关闭、不因偶发复跑成功关闭。5 SKIP 逐一判定：按 ADR-0076 需显式变量的 4 例原生光标诊断按设计明确 SKIP + T09 隔离剪贴板窗口站已知 SKIP，均不算通过；产品光标断言 `CursorOptionChangesOnlyCursorPixelsInActualRecording(region: False/True)` 两例 **Passed**，`product-cursor/` 产出 41 文件。**U-6 硬约束**：零偏移用例 FAIL 字面触发，QA 已「立即回报 team-lead、保留原始日志/TRX/复现路径、保持不改码、把 FAIL 如实登记为开放问题交回验收人」，**本轮未修改任何产品代码或测试代码**；智能路由判定第 1 轮为 `QA`（测试代码 bug）但受 U-6 约束暂停，最多 2 轮、本轮仅用第 1 轮，第 2 轮回归留待验收人授权后的后续窗口。闭环专项 `confirm.png`/`tab-0.png`/`tab-1.png`/`sha256.txt`/`closed-loop.json`（5 次 `FindCandidates` 耗时与句柄数）/`zero-offset.json` **未产出**（6 个证据子目录实测均为空），如实写明、不伪造、不用历史包成绩填补。QA 独立静态核对确认 `Assert.Equal<byte>` 两段逐字节比对、PixelFormat/stride 校验、Tab 两帧不全等、Esc 无 PNG、`GetCursorPos` 前后一致、覆盖层 HWND/同进程 PID 排除等强断言确实存在；**独立发现** `Assert.Same(frozenReference, frozen)` 两处为恒真/弱断言，不足以证明「Tab 期间未重新冻结」，如实登记。两处夹具偏差如实写入 limitations：仅向本应用覆盖层 HWND 投递一条 `WM_MOUSEMOVE` 以触发既有 `pointerTimer`、冻结范围取「以指针为中心 clamp 到虚拟桌面的 320×240 小矩形」而非整个 parent 矩形，均不改产品行为、不冒充真实物理输入。对照 RC60 基线（单测 202 PASS；集成 755 PASS/2 FAIL/3 SKIP）不移植旧包成绩、不把定向结果叠加成新全量。历史证据（before/after 日志、两份 TRX、`rc60-full-cursor/`、RC60 ZIP 155,612,908 bytes 及 SHA256 `a9a5f8c0...`）本轮实测核实、未重建未覆盖。四级口径：专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布；32 条原始 FR 无一条正式全通过；AUX/NFR 派生项单列；**不写「已验证」「验收通过」**、不虚增完成率、不删 Windows 10 目标。CAP-004 阴影边缘语义留 G02、不删需求；`CandidateError` 实际异常注入标「未执行」；混合 DPI/多屏/Win10/4K/HDR/RDP/真实托盘/IME 标「未执行」留 G09/G02；完整入口隐藏清单与真实物理热键鼠标属 G02。**未打包**、版本字段仍 `0.8.0-rc.60`、未生成候选包、未覆盖 RC60 ZIP、未 push/merge。7 项送验材料见 `docs/reports/Handoff-G01-2026-11-08.md`，证据总索引 `artifacts/handoff/G01/20261108-025347-g01-qa01/qa-round1-verification-index.md`。**G01待原Codex验收，已停止，未进入下一阶段。**

G01-S4 QA 第 2 轮回归验证与最终送验收口（2026-11-08，状态「待原Codex验收」，**非验收结论**）：主理人书面裁定 (A) 澄清 U-6 立法意图是防止借「零偏移用例 FAIL」之名改动**产品代码** `ClipToAncestors` 的 last-error 判定或借机扩写 CAP-004 / 宣称 NFR-003 完成，**不覆盖**任务书 B 段已授予的「测试代码 Bug → QA 自行修复并用新证据目录重跑」授权；R1 的 FAIL 根因是测试夹具 P/Invoke 声明笔误、产品代码根本未被执行到，U-6 所指产品改码场景不成立。授权**仅**修 `tests/SnapFusion.Tests.Integration/G01OverlayClosedLoopTests.cs:813` 去掉 `EntryPoint = "SetWindowPosW", `（1 行、仅测试代码，`git diff --numstat`=`1 1`，与 `PinWindow.cs:400` 等 5 处既有声明一致）；未碰产品代码/断言/容差/alpha/PixelFormat/stride、未新增依赖。新建唯一证据目录 `artifacts/handoff/G01/20261108-033510-g01-qa02/`，全程 `$ErrorActionPreference='Continue'` 并立即捕获 `$LASTEXITCODE`，6 步确切退出码：`infoExit=0`、`buildExit=0`（0 警告 0 错误）、`unitExit=0`（**202 PASS / 0 FAIL / 0 SKIP**）、`targetedExit=0`（**11 PASS / 0 FAIL / 0 SKIP**，ResultSummary=Completed）、`integrationExit=1`（**768 PASS / 2 FAIL / 5 SKIP / 775 总计 / 6m**）、`diffCheckExit=0`；R1 step4 的 `NOT_CAPTURED` 保留在 qa01 历史、不抹去。定向 `targeted.trx` 11 项全 Passed，3 个新 `[Fact]`（确认闭环/Esc 取消/零偏移）全部**真正跑到断言并 PASS**（`EntryPointNotFound` 提及数 0、StdOut 均有闭环完成日志）；零偏移用例 PASS（`zero-offset.json`：`parentLeft/Top=0/0`、`noFalseNegative=true`、候选 3、0.9169 ms）→ **U-6 重新生效条件不成立，未改任何产品代码**。闭环真实证据产出并逐一复核：`confirm.png` 实测 SHA256 `c5c241050f52edef2ef4f6946d625823d7d01fe43d2d4d987904046928c8f224` 与 `sha256.txt`/`closed-loop.json` 三者一致；`tab-0.png`/`tab-1.png` 哈希不同且 `cmp -s` 确认 BYTES DIFFER；`frozenCropEqualsResult=true`、`pngRoundTripEquals=true`、格式均 `Bgra32`；**5 次 `FindCandidates` 耗时 `[0.3586,0.1215,0.0799,0.0624,0.0626] ms`、候选数 `[3,3,3,3,3]`、句柄 650→696、托管内存 2467040→2649344**（不宣称性能门禁达标）；cancel 记 `resultNull/noOutputFile/overlayHandleReleased` 全 true、无 `cancel.png`。R2 完整集成 2 FAIL 逐一判定：① `CoreCapturePauseTimeout...` 的 `.lease` IOException 为交接文档 §六已登记的「录制租约共享冲突」(G07B) 本轮复现（R1 亦复现、两个不同临时目录实例），**不是 G01 引入的回归**，不自行关闭、不因偶发复跑成功关闭、不放宽容差、不借本轮顺手修复；② `Win32CursorRasterPocReleasesCopiedIconsMasksAndDibResources` 为 **R2 新出现、R1 Passed** 的 FAIL（`Assert.Equal() Expected 29 / Actual 27` at `RecordingCursorRasterPocTests.cs:151`），QA 独立调查 R1 `gdi=25->25;user=23->23` vs R2 `gdi=29->27;user=22->22`，为**进程级 GDI 句柄计数基线漂移 / 待独立复核的开放问题**（下降 2 而非泄漏增长、USER 稳定、同进程基线 R1=25/R2=29 本身漂移），与仅改 1 行测试声明的 G01 范围无直接代码关联，但**不自行关闭、不宣称偶发、不放宽容差、不改码、不通过复跑刷绿**，如实登记交回验收人并附复核步骤。5 SKIP 两轮一致（4 个需显式诊断变量的光标 PoC + 1 个 T09 隔离剪贴板站），均 NotExecuted 不算通过；产品光标断言 `CursorOptionChangesOnlyCursorPixelsInActualRecording(region: False/True)` 两例 Passed，`product-cursor/` R2 产出 50 文件（R1 为 41）。对照 RC60 基线（单测 202 PASS；集成 755 PASS/2 FAIL/3 SKIP）不移植旧包成绩、不把定向结果叠加成新全量。**智能路由：R1=`QA`（测试代码 bug，U-6 字面触发后暂停并请示），R2=`NoOne`（对 G01 授权范围全部按预期）**；完整集成 2 FAIL 如实登记为开放问题交回验收人，不隐瞒。**最多 2 轮已用满（R1 发现问题、R2 回归验证），不进入第 3 轮**。QA 独立发现的两条恒真/弱断言（`G01OverlayClosedLoopTests.cs:236-237` `Assert.Same(frozenReference, frozen)` / `Assert.Same(frozenBytes, frozen.Bgra32)`）按主理人裁定**如实写入 limitations 与开放问题**（「Tab 期间未重新冻结」未获有效验证），**不自行改写或补强断言**；两处夹具偏差（仅本应用覆盖层 HWND 一条 `WM_MOUSEMOVE`、320×240 clamp 小矩形）如实写入 limitations，不冒充真实物理输入。第 1 轮 3 FAIL 与全部原始日志/TRX 原样保留在 `qa01/`，不得抹去；报告 `docs/reports/Handoff-G01-2026-11-08.md` 已明确区分「R1＝夹具缺陷失败证据基线，不作产品结论」与「R2＝送验依据」。四级口径：专项通过 ≠ CAP-004 通过 ≠ G01 通过 ≠ 正式发布；32 条原始 FR 无一条正式全通过；AUX/NFR 派生项单列；**不写「已验证」「验收通过」**、不虚增完成率、不删 Windows 10 目标。**未打包**、版本字段仍 `0.8.0-rc.60`、未生成候选包、未覆盖 RC60 ZIP、未 push/merge。最终送验 HEAD 见 `artifacts/handoff/G01/20261108-033510-g01-qa02/final-head.txt` 与 QA→team-lead 回执。**G01待原Codex验收，已停止，未进入下一阶段。**

G02（2026-11-08，状态「待原Codex验收」，**非验收结论**）：G02 专项新增 `G02CaptureStateTests`（按钮/热键入口、隐藏工作台与贴图管理、冻结、1 物理像素方向键、Shift 调整尺寸、R 重选、双击确认、真实前台切换失焦、Esc）、`G02WindowEnumerationCostTests`（2000 子控件/48 层深链成本、Windows 子窗口 50 层嵌套上限、64 候选上限未被实际触发）、`G02WindowShadowTests`（自有标准/无边框/工具窗 DWM 可见框、隐形调整边框、真实阴影）、`G02TransparentCandidateTests`（完全透明顶层分层窗口：WindowFromPoint 跳过、FindCandidates 仍按矩形命中）与 `G02CaptureExtrasTests`（5×5 边缘取色/24×、全黑提示、GDI SDR/受保护固定提示、3 秒非进入倒计时期间自有弹窗可捕获）。最终有效运行：G02 专项 **14 PASS**、含 G01/选区/冻结/捕获路径的定向回归 **33 PASS**；完整集成 **785 PASS / 1 FAIL / 5 SKIP / 791 总计**（唯一 FAIL 为既有 `.lease` 共享冲突，G07B）。CAP-004：默认候选边界=DWM 可见框，开启“包含系统调整边框”=GetWindowRect；标准窗实测隐形边框左右/下各 7px、阴影位于可见框外 12–69px，无边框窗无隐形边框且无阴影，工具窗阴影 1–16px；DWM 阴影无公开 API 可纳入候选，CAP-004「阴影边缘可配置」保留为限制，详见[ADR-0080](ADR/0080-window-frame-and-shadow-bounds.md)。枚举成本见[ADR-0081](ADR/0081-window-candidate-enumeration-cost.md)：2000 子控件直接枚举冷 63.57ms、热 3–7ms；48 层深链冷 12.81ms、热 2–4ms；Windows 实机第 50 层子窗口创建失败（错误 87），`Take(64)` 是界面防御上限而非实际截断，未改产品代码。`CapturePathProbe` 仅增加自有夹具置顶重提（诊断用途），不改变产品行为；既有 `.lease` 冲突在录制让路回归中仍 1 FAIL（G07B），未关闭。**未打包、版本仍 0.8.0-rc.60、未覆盖 RC60 ZIP、未 push/merge；物理热键/鼠标、真实菜单、HDR/RDP/多屏/混合 DPI/Win10 仍未执行。G02待原Codex验收，已停止，未进入下一阶段。**

2026-11-08光标补偿PoC：REC-001/002→WgcCapture（产品不变）→RecordingCursorRasterPocTests。静态16首帧精确匹配，但CopyIcon使本机等待动画21种帧退化为一种，不能接入产品。构建0/0、202单测、显式PoC10例通过；默认相关10 PASS/4 SKIP。M8-REC-CURSOR-003继续开放，见[报告](reports/M8-CursorRaster-2026-11-08.md)、ADR-0078。

长稳补充：固定RC47已完成28800.16秒自有20贴图负载，2826轮/471次worker，窗口全部释放、实际exit0；结束时1013个原归档文件哈希一致。NFR-002/PIN-002/APP-002→M8SoakProbe→固定包长测。见[八小时报告](reports/M8-RC47-EightHour-2026-11-08.md)。这是RC47证据，不覆盖当前RC60及完整日用验收。

RC60：已修复裁剪后新建/编辑文字与新编号超出可见区域。EDT-001/002/004/005→AnnotationLayout/EditorSurface/EditorView→EditorNativeTextTests；四旋转文字及编号旧版各4 FAIL，修复后边缘8 PASS、文字模态流程4 PASS。完整957 PASS/2 FAIL/3 SKIP（测试比较错误随后纠正，已知录制光标仍失败）；最终编辑相关170 PASS，固定实包484项、包内编辑85例和正常入口14项通过，见[报告](reports/M8-TextCrop-2026-11-08.md)、ADR-0077。

2026-11-08核心输入补验：EDT-001/002/004→EditorView/EditorSurface/AnnotationDocument→EditorNativeGestureTests新增九种拖动工具释放位置36例。修正自有夹具原生输入前置条件，产品不变；构建0警告/0错误、202单测、72原生手势及30键盘/Esc相关例通过，不是新全量。见[释放位置报告](reports/M8-EditorRelease-2026-11-08.md)。物理输入与完整FR仍待验。

2026-11-08诊断补充：REC-001/002→WgcCapture→RecordingRawCursorTests在96会话/840帧中保留四个缺光标首帧；原生开关正确、窗口/区域均复现。产品RC59不变，问题未修复；显式诊断两轮分别1 PASS/1 FAIL、0 PASS/2 FAIL，无归档变量则SKIP。成品光标逐帧测试继续执行。见[原生诊断报告](reports/M8-RawCursorStartup-2026-11-08.md)、ADR-0076。

最新改进：RC59将即时截图的录制暂停预算缩到80ms，并与80ms画面稳定等待重叠，普通暂停仍250ms。CAP-001/006、NFR-004→WorkbenchWindow/RecordingWindow/RecordingWorkerClient→RecordingCoreLatencyTests及既有让路/退出回归。直接入口受阻队列30热样本ContentRendered P95由425.8降至180.5ms，DwmFlush返回183.7ms；真实最大GIF直接截图121.4ms、确认帧完整且残留0。专项15+22例通过，固定RC58实际按钮反例合成返回P95=433.3ms；完整910 PASS+1 SKIP；实际按钮受阻场景DwmFlush返回P95=184.0ms。RC59实包484项、正常入口14项、包内专项16例通过；固定包实际按钮受阻场景DwmFlush返回P95=184.0155ms（RC58对照433.2737ms）。M8及既有缺陷仍开放。见[延迟报告](reports/M8-CorePriorityLatency-2026-11-07.md)、ADR-0075。

最新改进：RC58修复强制终止后遗留编码临时文件：验证所有权/清单并持有排他租约后有限回收，确认PNG及成功导出保留。REC-002、NFR-004→RecordingJournal→RecordingExportCleanupTests/RecordingAbandonedExportTests/LargeGifCapturePriorityTests；日志34例、真实worker专项13例通过，最大尺寸截图374.2ms返回且临时残留为0。完整回归906 PASS/1 FAIL/1 SKIP（单测202，集成704/1/1）；新增窗口光标零像素失败，随后专项两例通过但不关闭缺陷。RC58实包484项、正常入口14项、包内专项13例通过；确认临时回收修复，但光标失败及重载截图约420ms继续开放，M8未关闭。见[回收报告](reports/M8-AbandonedExports-2026-11-07.md)、ADR-0074。

最新改进：RC57减少不透明GIF输入的额外合成缓冲。4096×4096六帧样例峰值工作集下降约63.91MiB，私有内存峰值几乎未变；3例大图/核心压力和原GIF回归共18例、输入所有权五例通过。REC-001/002、NFR-004→BgraGifWriter→LargeGifWorkerTests/LargeGifCapturePriorityTests，见[压力报告](reports/M8-LargeGif-2026-11-07.md)、ADR-0073。完整895 PASS + 1 SKIP；固定RC57实包484项、正常入口14项、包内大图/动画专项八例通过。真实高负载截图415.2ms返回、确认帧可恢复，但留下约23MB未完成导出；M8-REC-TEMP-001待修复，并保留两项间歇性问题。M8仍开放。

最新改进：RC56用透明像素保留连续复杂GIF帧的静止区域颜色，120帧样例静止区变化降为0，文件减少74.45%；低色数仍精确。REC-001/002、NFR-004→BgraGifWriter/NativeGifWriter→GifAnimationTests/GifAnimationWorkerTests，相关57例、最终专项五例通过，含独立GDI+播放采样；720p实际worker约4.05秒、后段私有内存增长约4.62MiB。完整892 PASS + 1 SKIP；RC56实包484项、正常入口14项、包内动画/让路13例通过，见[动画报告](reports/M8-GifAnimation-2026-11-07.md)、ADR-0072。M8仍开放。

最新改进：RC55修复编码在核心截图期间仍继续运行的问题：EncodingPaused保留同一编码器进度，实际按钮可继续/取消，关闭保留确认帧；首帧前校验可暂停。REC-001/002、NFR-004→RecordingEngine/RecordingWorkerClient/RecordingWindow→RecordingEncodingPriorityTests八例、相关53例通过；完整887 PASS + 1 SKIP，RC55实包484项、正常入口14项及包内组件八例通过。见[编码让路报告](reports/M8-EncodingPriority-2026-11-07.md)、ADR-0071。M8仍开放。

最新改进：RC54采用逐帧精确/自适应GIF调色板，低色数录制样例平均色差由约10降至0，渐变14.30→2.73；专项14 PASS、1080p三帧真实worker约1.51秒/峰值约87MiB。完整879 PASS + 1 SKIP，固定包484项、正常入口14项及包内录制组件3例通过。见[GIF保真报告](reports/M8-AdaptiveGif-2026-11-07.md)、ADR-0070。M8未完成。

最新验证：RC53产品不变，真实窗口/区域录制的12个GIF/MP4导出完成实际解码和原始帧哈希检查。光标专项通过；相关回归曾17 PASS/2 FAIL，已修正按钮测试时序并新增只读租约诊断，最终相关20 PASS，单测192 PASS，构建0警告/0错误。见[导出报告](reports/M8-RecordingCursorExport-2026-11-07.md)、ADR-0069；间歇性问题与M8仍开放。

最新验证：RC53产品代码不变，新增窗口/区域录制静止指针的实际PNG帧开关检查。专项两例、最终相关19例与单测192例通过；保留一次区域背景像素异常待复现，见[光标帧报告](reports/M8-RecordingCursor-2026-11-07.md)。不是完整FR验收，M8未完成。

最新进展：RC53明确提示录制文件占用后的刷新/重试方式，真实窗口GIF/MP4两条流程通过，原始帧哈希不变；完整869 PASS+1 SKIP，实包21组484项与正常入口14项通过。原RC52间歇性共享冲突12次复查未复现，仍开放，见[录制占用报告](reports/M8-RecordingLease-2026-11-07.md)、ADR-0068。M8未完成。

上一候选：RC52阻止清理失败后重新开启恢复时复活隐藏旧图，专项7 PASS；单测192 PASS，完整集成674 PASS/1 FAIL/1 SKIP（录制日志共享冲突，单独复查15 PASS，仍开放）。实包21组484项、正常恢复102项及输出52项分别通过，见[策略清理报告](reports/M8-PinPolicyClear-2026-11-07.md)、ADR-0067。M8未完成。

上一候选：RC51修复启动容量不足及快照暂时无法读取时遗漏旧图的两处数据保留缺陷；完整865 PASS+1 SKIP，实包21组484项、正常入口恢复102项与输出52项分别通过。失败证据、预算/策略清除与测试边界见[不完整恢复报告](reports/M8-IncompletePinRecovery-2026-11-07.md)、ADR-0066。M8未完成。

更新时间：2026-11-08（Asia/Shanghai）。基线00–12、原始Git `63b32cc`。M0–M7为可运行切片，环境/人工验收缺口保留；M8进行中。RC47修复录制让路队列超时后仍显示正在录制的问题：终止状态不可被迟到回复覆盖，排队命令取消，首次刷新可恢复连接并重新录制；保留录制/长截图控制窗原有动画策略。新增四例，定向124 PASS，实际App18项通过；完整796 PASS+1 SKIP，实包21组483项、39许可哈希和3个包内运行时通过。见[录制让路报告](reports/M8-RecordingPriority-2026-11-07.md)。固定M7八小时负载已完成，范围及哈希见[长测报告](reports/M8-EightHour-2026-11-07.md)，不覆盖当前候选。隔离剪贴板T09、Win10/多屏等完整门禁见[发布门禁](RELEASE_GATES.md)。**没有任何完整FR或正式发布验收被宣称通过。**

状态定义：**未开始**＝没有可验收实现；**进行中/部分实现**＝仅列出的子范围存在，不能算 FR 完成；**待验证**＝有实现但缺必要环境/证据；**已验证**＝所述范围有可复现代码、测试及实际结果。只有整条输入/行为/失败处理/测试均满足，才能将 FR 标为完成。

表中所有“计划”代码/测试均为目标路径，可能尚不存在，不是证据。实际文件和命令结果必须在阶段报告中核对后更新。需求计数：**32 条原始 FR：P0 15、P1 15、P2 2**。派生项单列，不混入原始 FR 完成率。

M0可运行切片已本地提交`f838e95`。以下M1映射仍标“部分实现”，区分已通过的单元/集成子范围与未执行的真实人工场景。可运行切片不等于整条FR完成；使用说明见[USER_GUIDE.md](USER_GUIDE.md)。

M1基线提交`d3c7a7b`。M2最终构建8项目exit0、0警告/0错误；Unit31 PASS，Integration50 PASS、0 FAIL、1 SKIP（共51）。首轮GDI失败、无效脉冲及软件冷批次假设失败档案保留，修复后的五批640×360×20探针10项通过、GDI固定43；详情见[M2报告](reports/M2-2026-11-07.md)。Alpha2包65,384,367 bytes，包内重复验证已通过；M3与M4随后已分别交付Beta1/Beta2切片，通过范围与完整FR继续区分。

M2提交`79979ed`。M3已接入真实SQLite、配置schema2、四热键设置、脱敏诊断与默认关闭的贴图快照。源码探针使用隔离目录和自建图片，未使用用户剪贴板、真实鼠标、登录启动项或混合DPI设备；硬件/完整交互验收保持待验。

M3提交`82c6ae4`。M4全量构建0警告/0错误，Unit98 PASS；Integration126 PASS、0 FAIL、1 SKIP（共127项，58秒）。Beta2包111,615,210 bytes，SHA256 `8B2F7EC9C4130269C7A2A5744FED55D66AD6087379F38302D0EC41A5C4C0D762`；实际源码/包内M4探针均14项PASS、包内基础11项PASS，27份许可证据与源SHA256一致，见[M4报告](reports/M4-2026-11-07.md)。切片交付不等于完整FR或正式发布完成。

M5基线`e66e49f`，已**交付可运行Beta3切片**：最终构建0警告/0错误，Unit116 PASS、Integration163 PASS+1 SKIP（共164项，77秒），源码/实际解压包M5探针均21项PASS。定向拼接18例、会话/UI22例（9+13）、采集兼容11例均PASS；真实Rich Edit滚动、WPF无位移降级续拼、纯色栏明确行数和有纹理栏检测分别有证据。ZIP为111,712,872 bytes，SHA256 `74B7B84CFA530E58468EBDDDD5221E02EBD0F9B943884672C189EF1550AED7BB`，27份许可证文件与源码哈希一致；基础探针另有1项SEPARATE_PROBE，不计通过。首轮探针15/19、WPF假设失败及首次全量旧文案断言失败均保留。真实浏览器/硬件完整验收仍待做；当前转M6，见[M5报告](reports/M5-2026-11-07.md)、[M5任务](../tasks/M5.md)及[M6任务](../tasks/M6.md)。

## 原始 FR → 代码 → 测试

下列源路径均相对项目根；验收编号来自 `07_TEST_ACCEPTANCE.md`。证据栏“无”即没有通过证据。

| 需求 ID | 优先级 / 阶段 | 行为与失败处理要点 | 代码映射 | 测试映射 | 状态 / 证据 |
|---|---|---|---|---|---|
| CAP-001 | P0 / M1,M3 | 自定义/禁用热键；冲突保持旧绑定 | 已有App `Services/HotkeyService.cs`、`SettingsWindow.cs`、`WorkbenchWindow.cs`；Infrastructure `AppSettings.cs` | `M0ProbeTests.cs`、Unit `ConfigurationTests.cs`、Integration `PersistenceIntegrationTests.cs`、`WorkbenchPersistenceTests.cs`、`WorkbenchHotkeyConflictTests.cs`；T05/T14 | 部分验收：四热键互换及独立进程真实占用下的回滚、启动提示、释放后重新注册与退出释放已验证，见[跨进程热键报告](reports/M8-HotkeyConflict-2026-11-07.md)；实际全局按键触发及完整T05待人工 |
| CAP-002 | P0 / M1 | 拖选、Esc、Enter、物理像素方向键 | 已有Core `Geometry/PixelRect.cs`、`DpiTransform.cs`、`Capture/SelectionModel.cs`；App `CaptureOverlayWindow.cs`、`Diagnostics/M1SelectionProbe.cs` | 已有 `CaptureGeometryTests.cs`、`SelectionModelTests.cs`、Integration `SelectionUiTests.cs`；产品鼠标UI步骤见tasks/M1；T01/T02/T03/T06 | 部分实现：模型12例PASS，实际覆盖层定向Esc/箭头/Enter/裁剪/释放在M3回归9项true（含Shift下Esc）；真实鼠标/混合DPI待验  G02（2026-11-08，待验收）：`G02CaptureStateTests` 新增原生消息方向键 1 物理像素、Shift 调整尺寸、R 重选、双击确认、真实前台切换失焦、按钮/热键入口与 Esc 恢复；`G02CaptureExtrasTests` 增加 5×5 屏幕边缘取色；物理鼠标/键盘仍未执行 |
| CAP-003 | P0 / M1,M3 | 当前/指定屏/虚拟桌面；负坐标 | 已有 `DisplayGeometryService.cs`、`GdiCaptureProvider.cs`、App `WorkbenchWindow.cs` | 已有 `CaptureGeometryTests.cs`、`M0ProbeTests.cs`；当前/指定/全屏UI步骤见tasks/M1；T01/T02/T03 | 部分实现：M1显示器入口已写；M0小图PASS，多屏/产品完整截图仍待验 |
| CAP-004 | P0 / M1 | 窗口/子窗口候选、Tab、阴影配置 | 已有 `Win32WindowLocator.cs`、App `CaptureOverlayWindow.cs`、`SettingsWindow.cs` | 已有 `SelectionModelTests.cs`的窗口选区裁剪；候选/Tab/边框UI待验；`WindowLocatorLifecycleTests.cs`新增三例真实跨进程生命周期与裁剪通过 | 部分实现：候选切换与包含系统调整边框选项已写；阴影语义/真实窗口完整验证待做  G01（2026-11-08，待原Codex验收，**非验收结论**）：ADR-0079 追加十项审查结论与 Q1/Q3/Q6，五个 `8b5934f` 源文件不动；`CaptureOverlayWindow.cs` 仅新增 `CandidateSnapshot`/`CandidateIndex`/`CandidateError` 三个只读诊断属性（U-2 待验收人裁定）；新增 `G01OverlayClosedLoopTests.cs` 覆盖层闭环专项（A-1～A-16）与零偏移映射局部证明；`CandidateError` 异常注入触发标「未执行」、未伪造；未打包、未改 RC61、未覆盖 RC60 ZIP。专项通过 ≠ CAP-004 通过 ≠ G01 通过；阴影语义留 G02、不删需求；不宣称 CAP-004 或 NFR-003 完成  G02（2026-11-08，待原Codex验收）：`G02WindowShadowTests` 实测标准/无边框/工具窗的 DWM 可见框、隐形调整边框与可见框外阴影；默认候选=DWM 可见框、包含边框选项=GetWindowRect；DWM 阴影无公开 API 可纳入候选，CAP-004 阴影配置保留为限制（ADR-0080）。`G02WindowEnumerationCostTests` 实测 2000 子控件/48 层深链与 Windows 50 层嵌套上限，未触发 `.Take(64)` 截断（ADR-0081）。`G02CaptureStateTests` 覆盖入口/Tab/重选/双击/失焦/Esc；仍不宣称 CAP-004 或 NFR-003 完成 |
| CAP-005 | P0 / M1 | 放大镜、RGB/HEX、尺寸、可配倍率 | 已有Core `CaptureFrame.cs`、App `CaptureOverlayWindow.cs`、`SettingsWindow.cs` | 已有 `CaptureGeometryTests.cs`；放大镜RGB/倍率UI步骤见tasks/M1；T04 | 部分实现：M1放大镜已写，真实颜色/倍率UI待验；M0采样单测通过  G02（2026-11-08，待验收）：5×5 屏幕边缘冻结帧、24× 倍率、方向键移动与 HEX/Enter 确认 1 像素通过；4K/200% 与真实吸管仍待验 |
| CAP-006 | P0 / M1,M3 | 冻结画面；黑屏/HDR/受限反馈 | 已有 `GdiCaptureProvider.cs`、App `WorkbenchWindow.cs`与`CaptureOverlayWindow.cs` | 已有 `M0ProbeTests.cs`；`FrozenWindowCaptureTests.cs`两例真实变色/关闭源窗冻结交付通过；复杂动态应用及受保护/HDR手工待验 | 部分实现：M1从一次冻结帧选区，保留GDI限制提示；不能检测所有保护内容  RC9将确认移至冻结/选区完成后，取消/失败保留，见[替换流程报告](reports/M8-ReplacementFlow-2026-11-07.md)、ADR-0025；真实菜单/热键待验  G02（2026-11-08，待验收）：按钮入口真实 GDI 冻结后源窗变绿不影响冻结像素；全黑帧显示可理解提示；GDI 固定 SDR/受保护内容提示未伪造 HDR 检测；动态受保护内容与真实 HDR 未执行 |
| CAP-007 | P1 / M4 | 3/5/10 秒延时；取消；菜单弹窗策略 | App `CaptureCountdownWindow.cs`、`WorkbenchWindow.cs` | Integration `CaptureExtrasTests.cs`；菜单/弹窗实际交互待验 | 部分实现：非激活倒计时、取消按钮/临时Esc及冲突说明已实现，相关8例截图辅助测试PASS；实际菜单/弹窗待验  G02（2026-11-08，待验收）：3/5/10 秒与取消沿用 CaptureExtrasTests；新增 3 秒非激活倒计时期间自有弹窗显示并被 GDI 冻结采集；真实系统菜单/右键菜单未执行 |
| CAP-008 | P1 / M4 | 拾色、HEX/RGB 复制 | App `CaptureOverlayWindow.cs`的pickColor模式、`WorkbenchWindow.cs` | `CaptureExtrasTests.cs`冻结1×1像素/键盘/Enter/Esc；T04 | 部分实现：真实冻结像素选择及HEX/RGB主动复制入口已接，截图辅助8例PASS；外部剪贴板和4K200%仍待验  G02（2026-11-08，待验收）：屏幕原点 5×5 冻结帧取色、HEX 可见、原生方向键与 Enter 返回精确 1 像素；外部剪贴板/4K 未执行 |
| EDT-001 | P0 / M2 | 形状/文字/编号/画笔/隐私遮挡 | 已有 `src/SnapFusion.Editor/AnnotationObject.cs`、`AnnotationRenderer.cs`、`AnnotationLayout.cs`、`EditorView.cs`、`EditorSurface.cs` | 已有 `tests/SnapFusion.Tests.Integration/AnnotationTests.cs`；T07/T08完整手工待验  `EditorNativeGestureTests.cs`；| 部分实现：标注21例PASS，9工具合成、半透明/小数遮挡、长文字/预算已验证；任意敏感文字效果与真实鼠标全流程待验  RC16遮挡取样当前合成内容，防止重新带回被遮住底图，缓存跟随前置编辑，见[遮挡报告](reports/M8-PrivacyComposition-2026-11-07.md)、ADR-0031  RC17的AnnotationRenderer逐行读取及直接栅格导出由PrivacyPerformanceTests固定哈希/分配回归和实包大图诊断验证，见[内存报告](reports/M8-PrivacyMemory-2026-11-07.md)、ADR-0032；大图界面阻塞仍待解决  RC18的AnnotationPreviewRenderer/EditorSurface按最新快照后台预览；AsyncPreviewTests的11例及实际4K应用验证，见[预览报告](reports/M8-AsyncPreview-2026-11-07.md)、ADR-0033；同步输出在RC19继续实现  RC25：WorkbenchWindow常用/折叠操作、EditorView受限工具高度与视口变化后适应，由WorkbenchLayoutTests新增12例和WorkbenchLayoutProbe17项验证；定向54+3项通过，见[布局报告](reports/M8-WorkbenchLayout-2026-11-07.md)、ADR-0040。物理键盘/鼠标及混合DPI仍待验  RC47补验：矩形原生窗口消息画图/移动/缩放/Esc/捕获中断36例，含裁剪、四旋转、三编辑缩放，见[手势报告](reports/M8-EditorNativeGestures-2026-11-07.md)；物理输入与系统DPI仍待验 |
| EDT-002 | P0 / M2 | 对象选中/变换/样式/删除/撤销重做 | 已有 `src/SnapFusion.Editor/AnnotationDocument.cs`、`EditorView.cs`、`EditorSurface.cs` | `AnnotationTests.cs`含有界历史/10次往返/样式同步/失败重试；T07/UI待验  `EditorNativeGestureTests.cs`；| 部分实现：自动化对象变换/删除/撤销像素一致与属性同步PASS；RC5新增取消/属性恢复/Esc 5例和待提交丢弃确认2例，定向58 PASS；见[编辑恢复报告](reports/M8-EditorRecovery-2026-11-07.md)、ADR-0021；RC7再补属性未提交保护和小数精度保持，见[输出安全报告](reports/M8-OutputSafety-2026-11-07.md)、ADR-0023；RC8补旋转后键盘缩放方向及未提交手势保护，见[报告](reports/M8-EditorKeyboard-2026-11-07.md)、ADR-0024；真实鼠标与键盘完整交互待验  RC25：WorkbenchWindow常用/折叠操作、EditorView受限工具高度与视口变化后适应，由WorkbenchLayoutTests新增12例和WorkbenchLayoutProbe17项验证；定向54+3项通过，见[布局报告](reports/M8-WorkbenchLayout-2026-11-07.md)、ADR-0040。物理键盘/鼠标及混合DPI仍待验  RC47补验：矩形原生窗口消息画图/移动/缩放/Esc/捕获中断36例，含裁剪、四旋转、三编辑缩放，见[手势报告](reports/M8-EditorNativeGestures-2026-11-07.md)；物理输入与系统DPI仍待验 |
| EDT-003 | P0 / M1,M2 | PNG/位图剪贴板、PNG/JPEG、可用时 WebP；覆盖确认/错误保留 | 已有 `src/SnapFusion.App/Services/ImageTransfer.cs`、`WorkbenchWindow.cs`；WebP无编码器且UI不展示 | 已有 `M0ProbeTests.cs`、`ClipboardProbeTests.cs`、`tests/SnapFusion.Tests.Integration/ImageExportTests.cs`；T09/T10 | 部分实现：PNG/JPEG实际编码/源像素与锁定旧文件保留等6例PASS；RC7新增保存/复制版本保护、成功/取消/失败与并发编辑回归，见[输出安全报告](reports/M8-OutputSafety-2026-11-07.md)；RC9导入成功后确认最新编辑，取消/坏文件保留；UI覆盖确认待测；剪贴板仍SKIP  RC13图片复制重试接收窗口/操作取消；新增七例与两项程序检查，见[复制取消报告](reports/M8-CopyCancellation-2026-11-07.md)、ADR-0029。真实剪贴板仍待验  RC19的ExportAsync/OutputCurrentAsync和异步编码/文件写入，固定点击快照、取消与历史版本隔离，由AsyncOutputTests新13例、迁移后的WorkbenchPersistenceTests及实际4K探针验证，见[输出报告](reports/M8-AsyncOutput-2026-11-07.md)、ADR-0034；真实剪贴板/对话框仍待验  RC20的ImageTransfer.LoadFileAsync/Workbench.OpenImageAsync由ReplacementFlowTests新增12例与ImportPerformanceProbe九项映射验证；见[导入报告](reports/M8-AsyncImport-2026-11-07.md)、ADR-0035；完整548 PASS+1 SKIP、实包200项通过 |
| EDT-004 | P1 / M4 | 裁剪/旋转/涂抹/放大/背景边框 | Editor `ImagePresentation.cs`、`AnnotationDocument.cs`、`AnnotationRenderer.cs`、`EditorView.cs`、`EditorSurface.cs` | Integration `EditorTransformsTests.cs`20例；旧`AnnotationTests.cs`21例PASS；ADR-0011 | 部分实现：精确像素裁剪/90°旋转/实色涂抹/2×安全放大/背景边框、10步混合撤销/预算/失败遮挡阻断20例PASS；真实鼠标/大图性能待验  RC8旋转后键盘方向与边界/撤销回归见[键盘几何报告](reports/M8-EditorKeyboard-2026-11-07.md)，真实Shift/鼠标仍待验  RC25：WorkbenchWindow常用/折叠操作、EditorView受限工具高度与视口变化后适应，由WorkbenchLayoutTests新增12例和WorkbenchLayoutProbe17项验证；定向54+3项通过，见[布局报告](reports/M8-WorkbenchLayout-2026-11-07.md)、ADR-0040。物理键盘/鼠标及混合DPI仍待验 |
| EDT-005 | P0 / M2,M3 | 标注合成；可编辑历史与原图隐私 | Editor `AnnotationRenderer.cs`/`AnnotationDocument.cs`；App统一Export、`Services/HistoryService.cs`；History `HistoryRepository.cs` | `AnnotationTests.cs`、`HistoryRepositoryTests.cs`、`M3SecurityTests.cs`、`Diagnostics/M3Probe.cs`；T08 | 部分实现：合成/失败阻止导出与同ID遮挡历史像素一致PASS；默认不保留可编辑原图/图层，ADR-0003/0006/0008；RC7防止旧输出混入新会话历史；完整隐私交互待验  RC11旧文档迟到事件不影响当前版本/待写历史，见[隔离报告](reports/M8-EditorIsolation-2026-11-07.md)、ADR-0027  RC16遮挡取样当前合成内容，防止重新带回被遮住底图，缓存跟随前置编辑，见[遮挡报告](reports/M8-PrivacyComposition-2026-11-07.md)、ADR-0031  RC17的AnnotationRenderer逐行读取及直接栅格导出由PrivacyPerformanceTests固定哈希/分配回归和实包大图诊断验证，见[内存报告](reports/M8-PrivacyMemory-2026-11-07.md)、ADR-0032；大图界面阻塞仍待解决  RC18的AnnotationPreviewRenderer/EditorSurface按最新快照后台预览；AsyncPreviewTests的11例及实际4K应用验证，见[预览报告](reports/M8-AsyncPreview-2026-11-07.md)、ADR-0033；同步输出在RC19继续实现  RC19的ExportAsync/OutputCurrentAsync和异步编码/文件写入，固定点击快照、取消与历史版本隔离，由AsyncOutputTests新13例、迁移后的WorkbenchPersistenceTests及实际4K探针验证，见[输出报告](reports/M8-AsyncOutput-2026-11-07.md)、ADR-0034；真实剪贴板/对话框仍待验  RC24：WorkbenchWindow/HistoryWindow/HistoryService、EditorView与HistoryRepository/EditableHistoryData增加按次原图保存/对象恢复/默认回收；EditableHistoryRepositoryTests13例、EditableHistoryIntegrationTests8例及M3SecurityTests新增3例映射，实际App10项，完整610 PASS+1 SKIP；见[可编辑历史报告](reports/M8-EditableHistory-2026-11-07.md)、ADR-0039。原图可恢复的隐私提示、人工交互及断电仍待验 |
| PIN-001 | P0 / M2 | 截图/剪贴板/文件多贴图；坏输入报错 | 已有 `src/SnapFusion.Pin.Windows/PinManager.cs`、App `WorkbenchWindow.cs`、`ImageTransfer.cs` | `PinWindowTests.cs`6例、`ImageImportTests.cs`3例PASS；T11 | 部分实现：图像导入/坏输入、数量/像素/显示面积限额与回收PASS；真实剪贴板待专用会话  RC19的ExportAsync/OutputCurrentAsync和异步编码/文件写入，固定点击快照、取消与历史版本隔离，由AsyncOutputTests新13例、迁移后的WorkbenchPersistenceTests及实际4K探针验证，见[输出报告](reports/M8-AsyncOutput-2026-11-07.md)、ADR-0034；真实剪贴板/对话框仍待验  RC20的ImageTransfer.LoadFileAsync/Workbench.OpenImageAsync由ReplacementFlowTests新增12例与ImportPerformanceProbe九项映射验证；见[导入报告](reports/M8-AsyncImport-2026-11-07.md)、ADR-0035；完整548 PASS+1 SKIP、实包200项通过  RC21的PinPlacement.Fit/PinWindow初始尺寸由PinPlacementTests14例、PinWindowTests大图例和PinCapacityProbe17项验证，见[大图报告](reports/M8-PinCapacity-2026-11-07.md)、ADR-0036；完整563 PASS+1 SKIP、实包217项通过 |
| PIN-002 | P0 / M2 | 滚轮鼠标中心缩放、拖动、菜单、关闭 | 已有 `src/SnapFusion.Pin.Windows/PinWindow.cs` | `PinWindowTests.cs`、`PinResourceIsolationTests.cs`、App `Diagnostics/M2Probe.cs`；T11  `PinNativeInputTests.cs`；| 部分实现：真实HWND缩放锚点/关闭、五批资源PASS；真实鼠标拖动/菜单与大型图交互待验  RC10低比例与原生尺寸边界修复见[尺寸报告](reports/M8-PinGeometry-2026-11-07.md)、ADR-0026，真实滚轮/混合DPI待验  RC21的PinPlacement.Fit/PinWindow初始尺寸由PinPlacementTests14例、PinWindowTests大图例和PinCapacityProbe17项验证，见[大图报告](reports/M8-PinCapacity-2026-11-07.md)、ADR-0036；完整563 PASS+1 SKIP、实包217项通过  RC22的PinWindow.SetBounds一次原生提交由PinWindowTests两例消息/几何断言与PinCapacityProbe20项验证，见[缩放报告](reports/M8-PinResize-2026-11-07.md)、ADR-0037；完整565 PASS+1 SKIP、实包220项通过  RC23的PinWindow.HandleWheel/ApplyWheelZoom由PinWindowTests新增21例和PinWheelProbe10项映射，见[滚轮报告](reports/M8-PinWheel-2026-11-07.md)、ADR-0038；物理滚轮/持续输入待验，完整586 PASS+1 SKIP、实包230项通过  RC47补验：原生滚轮消息、右键菜单取消排队缩放与原生点击关闭、WM_CLOSE和受限预算复用，六例通过，见[贴图输入报告](reports/M8-PinNativeInput-2026-11-07.md)；菜单Esc探针未取得有效键盘焦点，T06保留待验 |
| PIN-003 | P0 / M2 | 置顶/透明度/快捷键/适用时不抢焦点 | 已有 `PinWindow.cs`、`PinManager.cs`、App三个Pin热键与错误边界 | `PinWindowTests.cs`、`M2Probe.cs`；M8 `PinInteractionProbe.cs`/`PinInteractionProbeTests.cs` | 部分实现：20窗创建/变换/穿透恢复期间前台HWND保持已实测；夹具未获前台，真实键盘输入/菜单仍待验  RC23的PinWindow.HandleWheel/ApplyWheelZoom由PinWindowTests新增21例和PinWheelProbe10项映射，见[滚轮报告](reports/M8-PinWheel-2026-11-07.md)、ADR-0038；物理滚轮/持续输入待验，完整586 PASS+1 SKIP、实包230项通过 |
| PIN-004 | P1 / M2 | 穿透及托盘恢复、旋转/镜像/原始尺寸 | 已有 `PinManager.cs`、`PinWindow.cs`、App托盘/工作台/热键恢复命令 | `PinWindowTests`新增四角度菜单/导出像素回归；跨进程 `PinInteractionProbe.cs`新增旋转后镜像检查；ADR-0020；**T12按P0门禁** | 部分实现：WindowFromPoint实际命中在20窗穿透后落到独立自有进程，恢复后回到贴图；RC4源码修正旋转90°/270°后水平镜像方向，修复前2 PASS/2 FAIL、定向33 PASS，见[镜像报告](reports/M8-PinMirror-2026-11-07.md)；真实点击/托盘恢复T12仍待验  RC10低比例与原生尺寸边界修复见[尺寸报告](reports/M8-PinGeometry-2026-11-07.md)、ADR-0026，真实滚轮/混合DPI待验  RC23的PinWindow.HandleWheel/ApplyWheelZoom由PinWindowTests新增21例和PinWheelProbe10项映射，见[滚轮报告](reports/M8-PinWheel-2026-11-07.md)、ADR-0038；物理滚轮/持续输入待验，完整586 PASS+1 SKIP、实包230项通过 |
| PIN-005 | P1 / M3 | 可配恢复布局；断屏移回可见区域 | PinWindow显示改变；App `Services/PinSessionService.cs`、`WorkbenchWindow.cs`；`DisplayGeometryService.cs` | `PinWindowTests.cs`、`PersistenceIntegrationTests.cs`、`Diagnostics/M3Probe.cs`；T13 | 部分实现：默认关闭、快照像素/变换/安全穿透状态、坏图隔离/预算/junction/离屏恢复子范围PASS；真实重启交互、断电/拔屏/唤醒待验  RC10低比例与原生尺寸边界修复见[尺寸报告](reports/M8-PinGeometry-2026-11-07.md)、ADR-0026，真实滚轮/混合DPI待验 |
| PIN-006 | P2 / M8余力项 | 分组/锁定/批关/布局预设 | `PinLayout.cs`、`PinManager.cs`、`PinWindow.cs`；App `PinManagementWindow.cs`、`Services/PinLayoutStore.cs`/`PinSessionService.cs` | `PinManagementTests.cs`15项、`PinManagementProbeTests.cs`、App `Diagnostics/PinManagementProbe.cs`19项；ADR-0022 | 部分实现：真实列表与操作、纯布局元数据、预算原子预检、坏文件保留、schema1/2恢复子范围通过；实包/全量见[报告](reports/M8-PinManagement-2026-11-07.md)，物理键鼠/混合DPI待验  RC23的PinWindow.HandleWheel/ApplyWheelZoom由PinWindowTests新增21例和PinWheelProbe10项映射，见[滚轮报告](reports/M8-PinWheel-2026-11-07.md)、ADR-0038；物理滚轮/持续输入待验，完整586 PASS+1 SKIP、实包230项通过 |
| OCR-001 | P1 / M4 | 本地中英混排、可用置信度、编辑复制 | `src/SnapFusion.Ocr/OcrContracts.cs`/`PaddleOcrProvider.cs`；`SnapFusion.Worker/Program.cs`；App `Services/WorkerClient.cs`/`AdvancedToolsWindow.cs` | Integration `OcrProviderTests.cs`12例、`WorkerIsolationTests.cs`7例、`AdvancedToolsWindowTests.cs`6例、App `Diagnostics/M4Probe.cs`；T16/T15 | 部分实现：内置CPU中英混合模型真实结果/坐标/缺包/取消与App引擎隔离已验证；置信为null并明确不可用，结果可编辑/主动复制，工具UI6例PASS；真实复杂图与常用应用复制待验 |
| OCR-002 | P1 / M4,M8 | 切换语言；缺包反馈；默认不存识别文本 | `TesseractOcrProvider.cs`与既有Paddle提供者、Worker路由、`AdvancedToolsWindow.cs`语言选择；ADR-0019 | `TesseractProviderTests`4项、`TesseractWorkerIsolationTests`2项、工具UI新增2项；真实`LanguageProbe`17项；T16/T23 | 源码已实现内置中英/英语/德语真实切换，缺失/损坏/运行库反馈、默认仅内存结果、切换/关闭清除；全量384 PASS+1 SKIP。RC3实际包内语言17项通过；清洁系统/VC前提和完整隐私审计保留，见语言接入报告 |
| HIS-001 | P1 / M3,M4 | 本地时间/缩略图/可关来源/标签搜索/收藏/删除/清理 | History `HistoryRepository.cs`/`HistoryEntry.cs`；App `HistoryWindow.cs`/`Services/HistoryService.cs`/`SourceApplication.cs`/`SettingsWindow.cs` | Unit `HistoryRepositoryTests.cs`33例（M4新增17）；Integration `HistoryWindowTests.cs`2例、`WorkbenchPersistenceTests.cs`来源关闭回归；T21/T23 | 部分实现：标签/来源字面搜索、收藏过滤、元数据/迁移33例仓库、历史UI2例及来源关闭1例PASS；50条分页96px缩略图，来源默认关闭仅.exe名；完整手工/硬件待验  RC12预览/图片操作就绪状态及坏图恢复入口见[预览报告](reports/M8-HistoryPreview-2026-11-07.md)、ADR-0028  RC24：WorkbenchWindow/HistoryWindow/HistoryService、EditorView与HistoryRepository/EditableHistoryData增加按次原图保存/对象恢复/默认回收；EditableHistoryRepositoryTests13例、EditableHistoryIntegrationTests8例及M3SecurityTests新增3例映射，实际App10项，完整610 PASS+1 SKIP；见[可编辑历史报告](reports/M8-EditableHistory-2026-11-07.md)、ADR-0039。原图可恢复的隐私提示、人工交互及断电仍待验 |
| HIS-002 | P1 / M3,M4 | 原子写入/索引修复/上限/敏感模式 | History `HistoryRepository.cs`/`PngValidation.cs`；App `Services/HistoryService.cs`、`WorkbenchWindow.cs` | `HistoryRepositoryTests.cs`、`PersistenceIntegrationTests.cs`、`M3SecurityTests.cs`、M3Probe；T21/T23 | 部分实现：M3pending/配额/敏感屏障全量回归PASS；M4侧车v1读取/v2写入、索引迁移及坏schema重建子范围PASS。不承诺降级M3无损；断电/压力/人工待验  RC11旧文档迟到事件不影响当前版本/待写历史，见[隔离报告](reports/M8-EditorIsolation-2026-11-07.md)、ADR-0027  RC12预览/图片操作就绪状态及坏图恢复入口见[预览报告](reports/M8-HistoryPreview-2026-11-07.md)、ADR-0028  RC24：WorkbenchWindow/HistoryWindow/HistoryService、EditorView与HistoryRepository/EditableHistoryData增加按次原图保存/对象恢复/默认回收；EditableHistoryRepositoryTests13例、EditableHistoryIntegrationTests8例及M3SecurityTests新增3例映射，实际App10项，完整610 PASS+1 SKIP；见[可编辑历史报告](reports/M8-EditableHistory-2026-11-07.md)、ADR-0039。原图可恢复的隐私提示、人工交互及断电仍待验 |
| SCR-001 | P1 / M5 | 自动/手动滚动、重叠、预览、停/取消 | `src/SnapFusion.Scroll/ScrollStitcher.cs`/`ScrollContracts.cs`；App `Services/ScrollTarget.cs`/`ScrollCaptureDriver.cs`/`ScrollWorkerSession.cs`、`ScrollCaptureWindow.cs`、`WorkbenchWindow.cs`；Worker `Program.cs`/Protocol `WorkerMessages.cs` | Unit `ScrollStitcherTests.cs`；Integration `ScrollCaptureDriverTests.cs`/`ScrollWorkerSessionTests.cs`/`ScrollCaptureWindowTests.cs`；App `Diagnostics/M5Probe.cs`及Integration `M5ProbeTests.cs`；T17/T18 | 部分实现：定向拼接18例、会话/UI22例、采集兼容11例及最终全量回归PASS；源码/解压包应用探针均21项PASS。真实Rich Edit自动滚动、WPF无位移后手动续拼、取消/暂停与拒绝覆盖后重试已有证据；真实浏览器/硬件完整场景待验 |
| SCR-002 | P1 / M5 | 固定头尾/动态内容/失败/内存上限与降级 | Scroll `ScrollOptions`/`ScrollAppendResult`/`ScrollStitcher.cs`；App `ScrollWorkerSession.cs`/`ScrollCaptureWindow.cs`；Worker `Program.cs`，沿用`WorkerClient.WorkerJob` | `ScrollStitcherTests.cs`的固定栏golden/歧义/动态/横移/反向/无重叠/限额/取消；`ScrollWorkerSessionTests.cs`的真实进程故障/恢复/协议限额；`ScrollCaptureWindowTests.cs`的失败保留/暂停/核心截图让路；T17/T18 | 部分实现：接受帧≤100、输出≤16,777,216像素且单边≤16,384、预览≤320×640；失败不推进结果、worker取消/强杀/共享入口释放PASS。最终21项真实应用探针含纯色栏拒绝猜测/明确行数与有纹理栏自动检测的逐像素验证PASS；首轮失败保留。真实动态网页、极限内存压力/长时仍待验 |
| REC-001 | P1 / M6 | 区域/窗口，开始/暂停/恢复/停止；GIF/MP4 | `src/SnapFusion.Recording/`、`SnapFusion.Recording.Worker/`、`RecordingWindow.cs` | `RecordingWorkerTests.cs`11项、MP4/GIF/PNG23项、Apphost11项；T19  RC55/56新增 `RecordingEncodingPriorityTests.cs`、`GifAnimationTests.cs`、`GifAnimationWorkerTests.cs`，见[编码让路](reports/M8-EncodingPriority-2026-11-07.md)与[动画报告](reports/M8-GifAnimation-2026-11-07.md)；| 部分/范围内已验证：单屏区域/窗口、暂停/输出/预览、系统实际播放、Beta4包通过；硬件应用/Windows10/完整播放器矩阵待验，见M6报告  编码可为截图暂停并保留进度；120帧动画静止区域色差0，WIC合成与独立GDI+采样通过；不等于完整FR验收。|
| REC-002 | P1 / M6 | 帧率/尺寸/鼠标；失败清理与恢复；音频后续 | `RecordingOptions`、`RecordingEngine`、`Journal/`、`RecordingWorkerClient` | `RecordingJournalTests.cs`24项、worker强杀/resize/取消重试/锁文件/损坏作业/HD同进程、`RecordingRecoveryLockTests.cs`两例GIF/MP4占用反馈与同进程重试、`RecordingCursorTests.cs`/`RecordingCursorExportTests.cs`窗口/区域静止指针原帧与12个最终GIF/MP4文件解码；T20 | 部分：确认帧恢复、预算/显式清理/取消、短时1080p资源压力通过；静止指针开关两模式已观察验证（一次背景像素异常待复现）；移动/特殊指针、长时与物理磁盘满待验，无音频 |
| CMP-001 | P1 / M7 | 并排/叠加/滑块/阈值差异 | `src/SnapFusion.Compare/ImageDiff.cs`、App `ComparisonWindow.cs`、Worker/Worker.Protocol | Unit `ImageDiffTests.cs`/`ComparisonWireTests.cs`；Integration `ComparisonTests.cs`；App `Diagnostics/M7Probe.cs`；T22 | 部分实现：四模式实际像素、阈值边界/透明度/不同尺寸、最新任务和worker强杀恢复已验证；真实拖动/完整键盘与大图压力待验 |
| CMP-002 | P1 / M7 | 原始/居中/手工配准；差异导出 | Compare `ImageRegistration.cs`；App `ComparisonWindow.ExportDifferenceAsync`、Services `ImageTransfer.SaveAsync` | 同上：负偏移/中心取整、实际控件偏移、PNG独立回读、原文件保护；T22 | 部分实现：整数像素配准、全分辨率PNG实际4080已知差异验证；不缩放/不承诺自动特征或感知颜色配准，手工鼠标流程待验  RC15保护实际A/B来源文件，拒绝目录联接覆盖并支持恢复，见[原图保护报告](reports/M8-SourceProtection-2026-11-07.md)、ADR-0030 |
| QA-001 | P2 / M7 余力项 | 附件/备注/经确认非敏感环境信息 | App `BugAttachmentWindow.cs`、Services `BugAttachmentExport.cs`、Workbench入口 | Integration `BugAttachmentTests.cs` 5项；M7Probe含真实入口/清单/默认关闭环境/可选ZIP验证 | 部分实现：本地预览、UTF-8备注、三字段环境显式选择、原子ZIP与哈希已验证；首次关闭重入失败已修复，实际保存对话框/人工隐私确认待验 |
| APP-001 | P0 / M1,M3,M8 | 设置/托盘/可选启动/诊断/手动升级 | App `Services/TrayService.cs`/`DiagnosticExport.cs`、`SettingsWindow.cs`、`WorkbenchWindow.cs`；Infrastructure `AppSettings.cs`/`StartupRegistration.cs`/`SafeDiagnosticsLog.cs` | `ConfigurationTests.cs`/`InfrastructureTests.cs`/`TrayInteropTests.cs`/`PersistenceIntegrationTests.cs`/`M3SecurityTests.cs`；T13/T15  `tests/SnapFusion.StartupProbe/Program.cs`；| 部分实现：迁移备份/诊断过滤/设置UI子范围PASS，启动项用替身测试；实际登录启动/Explorer重启/手动升级完整验收待做  RC25：WorkbenchWindow常用/折叠操作、EditorView受限工具高度与视口变化后适应，由WorkbenchLayoutTests新增12例和WorkbenchLayoutProbe17项验证；定向54+3项通过，见[布局报告](reports/M8-WorkbenchLayout-2026-11-07.md)、ADR-0040。物理键盘/鼠标及混合DPI仍待验  RC47正常入口14项、7个无参数进程均exit0，配置不变并恢复默认目录不存在，见[正常启动报告](reports/M8-NormalStartup-2026-11-07.md)、ADR-0063；真实用户数据及物理/硬件完整验收仍待验 |
| APP-002 | P0 / M1,M3,M8 | 单实例/崩溃恢复/退出资源清理 | App `App.xaml.cs`、`WorkbenchWindow.cs`；`Services/InstanceActivation.cs`/`PinSessionService.cs`/`HistoryService.cs`及退出标记 | 既有资源/持久化测试、M3Probe；M8 `InstanceActivationTests.cs`4项与`ActivationProbe.cs`5项；T14  `tests/SnapFusion.StartupProbe/Program.cs`；| 部分实现：正常退出/快照回读及同账户同会话唤回已验证，含30次连续请求与超时/未知命令；RC47受控新配置下完整正常启动/第二实例/界面退出已验证，断电/硬件恢复仍待验  RC13图片复制重试接收窗口/操作取消；新增七例与两项程序检查，见[复制取消报告](reports/M8-CopyCancellation-2026-11-07.md)、ADR-0029。真实剪贴板仍待验  RC47正常入口14项、7个无参数进程均exit0，配置不变并恢复默认目录不存在，见[正常启动报告](reports/M8-NormalStartup-2026-11-07.md)、ADR-0063；真实用户数据及物理/硬件完整验收仍待验  显式故障模式补验22项通过：8进程exit0、1个指定故障exit−1；正常入口未完成退出提示和资源清理通过，见[受控恢复报告](reports/M8-NormalCrashRecovery-2026-11-07.md)，不含图像/历史/贴图内容恢复 |

## 基线派生追踪项

以下 ID 仅为使无原始 ID 的基线内容可追踪，不是新增需求或承诺。

| 派生 ID | 源 / 阶段 | 可验收结果与预期测试 | 状态 |
|---|---|---|---|
| AUX-001 | 01 P1、06 / M4 | `SnapFusion.Qr/QrProvider.cs`、Worker、App `AdvancedToolsWindow.cs`；Unit `QrAndWorkerWireTests.cs`、Integration `AdvancedToolsWindowTests.cs`与M4Probe | 部分实现：真实QR生成/识别文本回读及javascript文本不执行、工具UI子范围PASS；主动复制/保存/贴图UI已接，外部剪贴板与完整手工流程待验  RC13图片复制重试接收窗口/操作取消；新增七例与两项程序检查，见[复制取消报告](reports/M8-CopyCancellation-2026-11-07.md)、ADR-0029。真实剪贴板仍待验 |
| AUX-002 | 01 P2 / M7 余力项 | 截图自动编号；计划规则/冲突测试 | 未开始 |
| AUX-003 | 01 P2 / M7 余力项 | 批量处理；按最小切片实现多文件贴图、取消及单项失败保留其他输出 | 已实现；本轮最终回归见整改报告 |
| AUX-004 | 01 P2 / M8 余力项 | 插件扩展；ADR-0085限定为本地数据型输出预设，显式导入、启用及许可声明 | 已实现；解析、存储、窗口和工作台撤销回归已通过，本轮最终包待验 |
| NFR-001 | 01/06 / M0 基线、M8 门禁 | 热路径覆盖层 P95≤200ms；截图到剪贴板 P95≤300ms（2560×1440，排首次）；记录样本/机器/口径 | M8PerformanceProbe源码30热样本：含80ms准备等待的采集至真实覆盖层呈现P95=153.1606ms；当时完整热键投递/隐藏/录制让路/剪贴板目标未测，不能以该片段替代；RC46另测真实按钮与工作台/管理窗隐藏至覆盖层，实包热P95=153.3481ms，19项流程检查通过，见[截图流程报告](reports/M8-CapturePath-2026-11-07.md)。全局热键、活动录制让路和实际剪贴板仍待验  RC18另测4K异步预览625.8809ms期间UI心跳22次、最大间隔70.8437ms；仅预览片段，见[报告](reports/M8-AsyncPreview-2026-11-07.md)  RC19另测4K异步保存/复制准备约1.1秒期间分别42/43次UI心跳，最大间隔约55/49ms；不是实际剪贴板或端到端P95，见[报告](reports/M8-AsyncOutput-2026-11-07.md)  RC20的ImageTransfer.LoadFileAsync/Workbench.OpenImageAsync由ReplacementFlowTests新增12例与ImportPerformanceProbe九项映射验证；见[导入报告](reports/M8-AsyncImport-2026-11-07.md)、ADR-0035；完整548 PASS+1 SKIP、实包200项通过 |
| NFR-002 | 01/06 / M0 基线、M8 门禁 | 空闲 Private Bytes/Working Set，目标≤150MB；20 贴图流畅；8 小时稳定性 | M8SoakProbe无图工作台60秒Private=62779392/WS=118001664 bytes；固定M7实际20×640×360窗口负载28800.64秒、2803轮、468次worker、全部窗口释放；见[八小时报告](reports/M8-EightHour-2026-11-07.md)。当前候选长稳和真实鼠标仍待验；M2/M6短时证据继续保留  RC17另测3200万像素两层遮挡：实包峰值905.8MiB，首次约3.89秒；仅局部内存改善，不能关闭响应/长稳门禁，见[内存报告](reports/M8-PrivacyMemory-2026-11-07.md)  RC21的PinPlacement.Fit/PinWindow初始尺寸由PinPlacementTests14例、PinWindowTests大图例和PinCapacityProbe17项验证，见[大图报告](reports/M8-PinCapacity-2026-11-07.md)、ADR-0036；完整563 PASS+1 SKIP、实包217项通过  RC22的PinWindow.SetBounds一次原生提交由PinWindowTests两例消息/几何断言与PinCapacityProbe20项验证，见[缩放报告](reports/M8-PinResize-2026-11-07.md)、ADR-0037；完整565 PASS+1 SKIP、实包220项通过  RC23的PinWindow.HandleWheel/ApplyWheelZoom由PinWindowTests新增21例和PinWheelProbe10项映射，见[滚轮报告](reports/M8-PinWheel-2026-11-07.md)、ADR-0038；物理滚轮/持续输入待验，完整586 PASS+1 SKIP、实包230项通过 |
| NFR-003 | 04 / M0,M3 | PerMonitorV2，物理坐标；负坐标/混合 DPI 单测和真实硬件 | 实际apphost PMv2探针与DPI几何单测通过；真实混合DPI/多屏待验 |
| NFR-004 | 04/06 / M4–M6 | 高级 worker 崩溃/取消/压力不损害核心；故障注入 | M4真实进程强杀/取消/超时、重启、主进程不载OCR/QR引擎、失败后自有窗口捕获和贴图继续可用PASS；M5 `ScrollWorkerSessionTests.cs`9例真实持久进程/取消/强杀/协议拒绝/共享入口复用PASS，UI13例含核心截图让路。Job768MiB/单进程已设置，极限压力/长时待测；ADR-0004/0010/0012 |
| NFR-005 | 00/05/06 / 各阶段 | 无屏幕/剪贴板/OCR 上传、无遥测；日志脱敏；敏感模式不落盘 | M3日志字段白名单/诊断内容排除/敏感策略屏障/自建图案不落盘子范围PASS；完整网络运行审计仍待验，ADR-0003/0008/0009 |
| NFR-006 | 05 / M1基础、M3,M4完整 | 版本化配置/迁移/回滚、原子写入；历史默认建议2GB且可配 | M3 schema1→2、有效备份/损坏恢复/新版只读与真实SQLite配额/故障恢复子范围PASS；工作台敏感设置保存失败仍限制后续输出PASS；实际断电待验 |
| NFR-007 | 06 / M3,M8 | Win10 支持条件、Win11、100/125/150/200%、双屏/4K/HDR/RDP/唤醒/Explorer 重启 | 只有本机环境审计；兼容测试未完成 |
| NFR-008 | 00/06/10 / 持续 | 无 REA/逆向/提权/注入/DRM 绕过；不可信文件校验；依赖先审许可证 | 执行约束生效；依赖审查见 DEPENDENCIES.md；不等于全量安全测试 |
| NFR-009 | 12 / M8 | 可复现包、版本变更、手册、干净系统安装/卸载、已知限制 | `scripts/Validate-Package.ps1`与CHANGELOG/USER_GUIDE/RELEASE_GATES；RC2解压七组89项功能检查及性能/短负载通过、27许可一致，三个运行时来自包本身；干净系统/升级卸载/正式发布仍待验 |
| NFR-010 | 03 / 各 UI 阶段 | 键盘导航、主题、可访问性、错误可理解，退出入口可靠 | 部分实现：选区键盘探针、编辑/设置截图布局及错误反馈子范围已有证据；完整键盘/焦点/高对比主题待验  RC25：WorkbenchWindow常用/折叠操作、EditorView受限工具高度与视口变化后适应，由WorkbenchLayoutTests新增12例和WorkbenchLayoutProbe17项验证；定向54+3项通过，见[布局报告](reports/M8-WorkbenchLayout-2026-11-07.md)、ADR-0040。物理键盘/鼠标及混合DPI仍待验 |

## 验收案例账本

所有案例仍待相应完整场景执行；M0 的局部证明不直接提升案例状态。

| 验收 | 范围 | 阶段 | 当前证据 / 缺口 |
|---|---|---|---|
| T01 | 单屏100%尺寸 | M1 | 待 UI 与导出尺寸证据 |
| T02 | 双屏100%+150%跨屏 | M1/M3 | 待真实混合DPI设备；几何单测不能替代 |
| T03 | 左侧负坐标屏 | M1/M3 | 待实际左屏布局截图 |
| T04 | 4K200%放大镜颜色 | M1/M3 | 待4K/200%测试 |
| T05 | 热键冲突回退 | M1 | 待两实例/占用测试 |
| T06 | Esc全程退出 | M1/M2 | M3覆盖层定向Esc/返回null/释放及Shift下Esc取消PASS；所有鼠标编辑状态仍待验 |
| T07 | 10次撤销重做 | M2 | 标注自动化十次往返像素一致PASS；真实交互全流程待验 |
| T08 | 隐私遮挡合成与历史 | M2/M3/M4 | 半透明/边界/源图保持/导出阻止PASS；M3合成像素历史一致与旧版本恢复协议PASS；任意敏感文字效果、历史重开完整人工仍待验 |
| T09 | PNG剪贴板常用应用 | M1/M2 | M0隔离站创建native183，自动往返SKIP；专用测试会话与常用应用粘贴待验 |
| T10 | 保存失败保留编辑 | M1/M2 | M1无效目标/独占锁定失败保留源像素与旧文件PASS；产品错误UI/磁盘场景待验 |
| T11 | 20贴图交互 | M2 | 五批640×360×20真实窗口/API动作/关闭资源PASS；真实鼠标与大型图待验 |
| T12 | 穿透托盘恢复 | M2/M8 | P0门禁；20窗跨进程WindowFromPoint命中/穿透/恢复PASS，真实鼠标点击与手工托盘恢复仍待验 |
| T13 | 唤醒/拔插 | M3 | 待硬件交互 |
| T14 | 单实例/退出释放 | M1/M3 | M3正常退出贴图/标记及锁标记仍关闭窗口/贴图回归PASS；完整单实例与异常退出生命周期待验 |
| T15 | 无网络 | M1及M4–M8回归 | 待断网运行；不以未添加网络代码代替 |
| T16 | OCR中英/缺包 | M4 | M4三行中英合成图真实识别、缺语言/缺失损坏模型、null置信反馈子范围PASS；只内置中英混合，更多语言与真实复杂图质量仍待验 |
| T17 | 长截图固定栏 | M5 | 部分证据：18例算法含真实文字页/固定栏逐像素golden，9例worker含自动/指定头尾往返；最终21项真实应用探针PASS，含GDI指定34/22行固定栏、纯色栏拒绝猜测、有纹理栏检测和完整golden。首轮4项失败原样保留；真实浏览器/混合DPI完整场景待验 |
| T18 | 动态拼接失败 | M5 | 部分证据：算法动态变化/重复/无重叠拒绝且结果不推进PASS，UI13例含像素变化暂停/重叠失败保留预览/手动重试，采集11例含WPF无位移降级续拼。实际动态加载网页、权限/硬件/压力完整场景待验 |
| T19 | GIF/MP4播放与时长 | M6 | 部分：实际编码/独立解码/自建系统播放器可见画面、帧数/颜色/时间线与包内恢复UI通过；真实应用/播放器完整矩阵待验 |
| T20 | 录制取消/磁盘满 | M6 | 部分：配额/锁文件/确认前缀/强杀恢复/取消重导/另存失败保护/短时HD压力通过；真实低磁盘与长时待验 |
| T21 | 历史容量/重建 | M3/M4 | M3真实SQLite配额/收藏保护、坏索引/中断文件协议回归PASS；完整实际存储故障/压力和人工UI待验 |
| T22 | 比较尺寸/阈值 | M7 | 部分：19项算法/协议单测、4项真实进程/控件测试及M7实际应用探针通过；320×180与304×180自建图手工X=16得到4080差异，PNG回读一致。完整真实鼠标/色彩配置/大图压力待验 |
| T23 | 关闭历史不落盘 | M3/M4 | M3关闭/敏感模式目录检查、策略屏障及实际WPF输出探针PASS；全部入口与长时/故障完整验收待做 |

## 阶段证据与缺陷

- 环境事实及冲突见 [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md)。
- [M0实际报告](reports/M0-2026-11-07.md)：`./scripts/Build.ps1` exit0，5项目0警告0错误；`./scripts/Test.ps1 -NoBuild` exit0，Unit13 PASS、Integration1 PASS+1 SKIP。10项桌面探针PASS；实际工作台1000×720渲染与视觉检查正常，真实热键占用提示可见。
- [M1实际报告](reports/M1-2026-11-07.md)：同一构建脚本exit0，6项目0警告0错误；测试exit0，Unit31 PASS、Integration9 PASS+1 SKIP；实际覆盖层8项定向消息检查true，工作台/覆盖层图片已检查。真实鼠标、多屏、外部应用粘贴、Explorer重启等仍待验。
- [M2报告](reports/M2-2026-11-07.md)：最终`./scripts/Build.ps1` exit0、8项目0警告0错误；`./scripts/Test.ps1 -NoBuild` exit0、Unit31 PASS、Integration50 PASS+1 SKIP（共51）。首轮Pin GDI35→79等失败原样保留；局部软件渲染与固定基线五批门禁通过。Alpha2发布与包内基础/M2探针exit0，SHA256 `6F2FBCF3703AA56CED27ED9556DAB025C00E056068CE5BBE26B60D989097E07B`；未签名、未外发。
- [M3报告](reports/M3-2026-11-07.md)：最终构建0警告/0错误；Unit70 PASS，Integration70 PASS+1 SKIP（71条），源码10项PASS、843.7721ms；Beta1包66,806,815 bytes、包内基础11项/M3十项PASS（806.5347ms）。初轮断言/坏快照及第二轮Esc失败档案保留。
- [M4报告](reports/M4-2026-11-07.md)：最终构建0警告/0错误、Unit98 PASS、Integration126 PASS+1 SKIP。源码/包内M4探针均14项PASS，1000×360自建图冷OCR含进程启动分别607.8924/809.8714ms，仅单次样本。Beta2包111,615,210 bytes、基础11项PASS，27份许可证据一致；前置原始置信PoC失败保留。
- [M5报告](reports/M5-2026-11-07.md)：最终[构建](../artifacts/M5/full-run/build.log)exit0、0警告/0错误，[全量测试](../artifacts/M5/full-run/test.log)Unit116 PASS、Integration163 PASS+1 SKIP（164项，77秒）；[真实应用探针21项PASS](../artifacts/M5/full-run/integration-probe/m5-probe.json)。定向[拼接18 PASS](../artifacts/M5/first-run/ScrollUnit.trx)、[会话/UI22 PASS](../artifacts/M5/second-run/SessionUi.trx)、[采集兼容11 PASS](../artifacts/M5/second-run/DriverCompatibility.trx)。保留[首轮WPF假设失败](../artifacts/M5/first-run/ScrollUiDriver.trx)、[首轮探针15 PASS/4 FAIL](../artifacts/M5/second-run/failed-app-probe/m5-probe.json)、[首次全量旧文案断言失败](../artifacts/M5/full-run-first/SnapFusion.Tests.Integration.trx)；后续验证真实降级与固定栏边界，不以消息送达冒充滚动、不放宽像素算法。[Beta3解压包验证](../artifacts/M5/package-validation.json)四探针均exit0，M5/M4/M3/基础21/14/10/11项PASS、27许可哈希一致；可运行切片交付，转M6。
- 本地已生成自包含`0.1.0-alpha.1`候选ZIP，65,300,455 bytes，实际随包运行时探针exit0；详见M1报告与哈希。未签名、未外发；当前本地Beta3仍是开发候选包，无正式RC/V1.0。完整FR验收完成率当前仍为P0 0/15、P1 0/15、P2 0/2。
- [M6报告](reports/M6-2026-11-07.md)：最终Unit146 PASS、Integration197 PASS/1 SKIP；Beta4 ZIP 148,905,275 bytes，SHA256 `2D5814A9F612A78D27BA78D7CF7B3893FD72B0A1BF3CC9EAE6AB78508D2EFBBF`；实际解压五探针67 PASS，27许可一致，三个运行时均来自包本身。保留早期像素/读取夹具/压力失败；修复转换调度、编码器内存、损坏作业清理及实际WPF白屏。下一阶段M7。
- M0–M6可运行切片交付，保留剪贴板隔离创建183及硬件/人工验收缺口。[ADR-0005](ADR/0005-isolated-clipboard-validation.md)要求自动化不读取/写入用户剪贴板内容、不提权，T09留待专用会话。没有把SKIP、候选包或定向UI探针等同完整FR/T01–T23通过。


## RC26补充映射

基线03 Editing/键盘优先、EDT-001/002/004、APP-001 → `EditorView.cs`和`EditorSurface.cs` → `EditorEscapeTests.cs`14例、原`EditorTransformsTests.cs`、App `Diagnostics/M4Probe.cs`新增4项。下拉框优先关闭、取消回到选择工具、空闲Esc到达既有工作台命令；已提交文档与后续替换确认保留。定向52 PASS、完整636 PASS+1 SKIP、真实App M4的48项及实包261项通过，见[Esc报告](reports/M8-EditorEscape-2026-11-07.md)、[ADR-0041](ADR/0041-editor-escape-routing.md)。物理键盘/输入法/托盘及其他设备门禁仍待验。


## RC27补充映射

基线03布局/可访问性、APP-001、EDT-001/004、NFR-010 → `WorkbenchWindow.cs`命令滚动区、`WorkbenchWindow.WorkArea.cs`尺寸/位置/DPI约束 → `CompactWorkbenchTests.cs`12例、原布局/历史/替换回归、App `WorkbenchLayoutProbe.cs`32项。定向77+3项、完整648 PASS+1 SKIP，见[工作区报告](reports/M8-WorkArea-2026-11-07.md)、[ADR-0042](ADR/0042-workbench-work-area.md)。真实混合DPI、物理导航、任务栏/断屏和其他对话框适配仍待验，实包17组276项通过，39许可哈希和三个包内运行时通过。


## RC28补充映射

基线03布局/可访问性、APP-001、HIS-001/002、EDT-005、PIN-006、NFR-010 → `Services/WindowWorkArea.cs`、`HistoryWindow.cs`、`SettingsWindow.cs`、`PinManagementWindow.cs`及工作台入口 → `SecondaryWindowLayoutTests.cs`14例、原工作区/历史/管理/设置回归、App `SecondaryWindowProbe.cs`20项。定向48项、完整662 PASS+1 SKIP，见[独立窗口报告](reports/M8-SecondaryWindows-2026-11-07.md)、[ADR-0043](ADR/0043-secondary-window-work-areas.md)。设置隐私说明与已有按次可编辑原图能力一致；实包18组296项、39许可哈希和3个包内运行时通过，物理键盘/多屏DPI/其他工具窗口继续待验。

## RC29补充映射

OCR-001/002、AUX-001、CMP-001/002、SCR-001/002、REC-001/002、QA-001、NFR-010 → AdvancedToolsWindow、ComparisonWindow、ScrollCaptureWindow、RecordingWindow、BugAttachmentWindow和共享WindowWorkArea → ToolWindowLayoutTests新增17例、既有工具业务/通知回归及ToolWindowProbe实际App35项。定向70 PASS；QR完整预览、长结果/反馈及录制未显示关闭重入已修复，见[工具窗口报告](reports/M8-ToolWindows-2026-11-07.md)、[ADR-0044](ADR/0044-tool-window-work-areas.md)。完整679 PASS+1 SKIP，实包19组331项、39许可哈希和3个包内运行时通过；真实设备/物理输入仍待验。

## RC30补充映射

PIN-005、APP-002 → WorkbenchWindow启动/退出、PinSessionService合并快照 → StartupPinRecoveryTests六例与原持久化回归、StartupPinRecoveryProbe实际App12项。启动时立即退出保留旧图与本次新图，正常删除不复活，镜像/旋转仍触发非强制写入，合并超限保留旧代。定向39项、App12项通过；完整685 PASS+1 SKIP，实包20组343项、39许可哈希和3个包内运行时通过，见[启动恢复报告](reports/M8-StartupPinRecovery-2026-11-07.md)、[ADR-0045](ADR/0045-startup-pin-recovery-exit.md)。

## RC31补充映射

PIN-005、APP-002 → WorkbenchWindow退出预提交、关闭拦截、周期快照与隐私策略 → ExitSnapshotFailureTests五例及StartupPinRecoveryProbe扩展12项（共24项）。写入失败取消退出，保留主图/贴图，启动超限的未打开帧继续参与周期保存，主动删除及敏感策略生效。定向44项、App24项通过，见[退出失败报告](reports/M8-ExitSnapshotFailure-2026-11-07.md)、[ADR-0046](ADR/0046-cancel-exit-on-snapshot-failure.md)。完整690 PASS+1 SKIP，实包20组355项、39许可哈希和3个包内运行时通过。

## RC32补充映射

APP-001、APP-002、PIN-005 → WorkbenchWindow共享可重试初始化、设置隐私策略、周期写保护和缓冲恢复 → StartupStorageFailureTests五例、StartupStorageRecoveryProbe新增18项（恢复入口共42项）。定向49项、App42项通过，完整695 PASS+1 SKIP，实包20组373项、39许可哈希和3个包内运行时通过。见[初始化恢复报告](reports/M8-StartupStorageFailure-2026-11-07.md)、[ADR-0047](ADR/0047-retry-failed-storage-startup.md)。HIS-001另验证恢复后成功输出可写入历史。

## RC33补充映射

APP-002、PIN-005、NFR-010 → WorkbenchWindow失败操作条与DiscardFailedExitAsync/FinishExitAsync、DiscardSessionDialog → DiscardFailedExitTests九例、DiscardExitProbe新增12项（恢复入口总54项）。默认取消，明确确认才关闭；旧快照保留，取消恢复保存策略。定向58项、App54项通过，完整704 PASS+1 SKIP，实包20组385项、39许可哈希和3个包内运行时通过。见[放弃退出报告](reports/M8-DiscardFailedExit-2026-11-07.md)、[ADR-0048](ADR/0048-explicit-discard-after-failed-exit.md)。

## RC34补充映射

APP-002、HIS-001、PIN-005 → WorkbenchWindow.OnClosing/FinishExitAsync清理屏障与阶段提示 → ExitCleanupBarrierTests四例、ExitCleanupProbe新增10项（恢复入口总64项）。等待期间重复关闭不能提前释放主窗/贴图；解除等待后接受的历史落盘、HWND释放。定向62项、App64项通过，完整708 PASS+1 SKIP，实包20组395项、39许可哈希和3个包内运行时通过，见[退出清理报告](reports/M8-ExitCleanupBarrier-2026-11-07.md)、[ADR-0049](ADR/0049-block-close-until-exit-cleanup-finishes.md)。

## RC35补充映射

APP-002、PIN-001/002/005、HIS-001、EDT-003 → ExitInteractionBarrier、Workbench工具交付/导入输出/退出、PinWindow禁用状态 → ExitInteractionTests六例、ExitInteractionProbe新增10项（总74项）。拒绝退出期间迟到结果，暂停辅助窗口与贴图，失败/取消后恢复原状态。定向68项、App74项通过，完整714 PASS+1 SKIP，实包20组405项、39许可哈希和3个包内运行时通过，见[退出交互报告](reports/M8-ExitInteraction-2026-11-07.md)、[ADR-0050](ADR/0050-freeze-session-interactions-during-exit.md)。

## RC36补充映射

CAP-002/006/007/008、SCR-001、REC-001、APP-002 → WorkbenchWindow捕获取消源、选区返回检查与退出失败恢复 → CaptureExitTests十三例、CaptureExitProbe六场景18项（恢复入口总92项）。退出开始即取消截图/取色/长截图/录制选区，拒绝迟到帧并关闭覆盖层；保存失败恢复工具且可重新截图。新增13例、定向112项、实际App92项通过；完整727 PASS+1 SKIP，实包20组423项、39许可哈希和3个包内运行时通过。见[捕获退出报告](reports/M8-CaptureExit-2026-11-07.md)、[ADR-0051](ADR/0051-cancel-capture-selection-on-exit.md)。

## RC37补充映射

CAP-006、EDT-003、HIS-001、SCR-001、APP-002 → WorkbenchWindow.ConfirmReplace版本/重入保护及CaptureAsync确认后取消检查 → ReplacementConfirmationTests八例、M4Probe新增四项（总52项）。替换确认绑定图片会话和编辑修订，拒绝嵌套确认；截图在确认后再次检查取消。新增八例、定向116项、实际App52项通过，完整735 PASS+1 SKIP，实包20组427项、39许可哈希和3个包内运行时通过。见[替换确认报告](reports/M8-ReplacementConfirmation-2026-11-07.md)、[ADR-0052](ADR/0052-bind-replacement-confirmation-to-editor-version.md)。

## RC38补充映射

AUX-001、EDT-003、PIN-001、APP-002 → AdvancedToolsWindow交付回执与WorkbenchWindow接收回调 → AdvancedDeliveryTests四例、WorkbenchToolDeliveryTests两例、M4Probe四项（总56项）。二维码贴图/返回编辑器明确确认交付结果，拒绝或异常保留结果并可重试。新增六例、定向114项、实际App56项通过，完整741 PASS+1 SKIP，实包20组431项、39许可哈希和3个包内运行时通过。见[工具交付报告](reports/M8-ToolDelivery-2026-11-07.md)、[ADR-0053](ADR/0053-acknowledge-tool-image-delivery.md)。

## RC39补充映射

HIS-001、PIN-001、EDT-003、APP-001 → HistoryWindow.Deliver、SafeDiagnosticsLog.HistoryDeliveryFailed → HistoryDeliveryTests四例、M4Probe新增四项（总60项）。历史打开/贴图/原图恢复的接收方故障与读取故障分离，容量提示可操作，保留原记录与重试。新增四例、定向121项、实际App60项通过，完整745 PASS+1 SKIP，实包20组435项、39许可哈希和3个包内运行时通过。见[历史交付报告](reports/M8-HistoryDelivery-2026-11-07.md)、[ADR-0054](ADR/0054-separate-history-read-and-delivery-failures.md)。

## RC40补充映射

HIS-001、EDT-003、APP-002 → HistoryWindow导出/操作清理、ImageTransfer.SaveAsync、Workbench历史窗口清理集合 → HistoryExportTests五例、HistoryExportExitTests两例、M4Probe四项（总64项）。历史导出把取消传入原子保存，退出等待当前和先前关闭窗口的操作清理；写入失败保留原文件与历史。新增七例、定向119项、实际App64项通过，完整752 PASS+1 SKIP，最终退出顺序73项定向通过，实包20组439项通过。见[历史导出报告](reports/M8-HistoryExport-2026-11-07.md)、[ADR-0055](ADR/0055-cancel-and-drain-history-exports.md)。

## RC41：二维码保存取消与工具清理

二维码保存传递取消令牌，取消或失败保留生成结果并支持重试；退出等待当前及已经关闭工具窗口的操作，忙碌命令不覆盖待完成任务。新增七例、定向92项、实际App68项通过；完整759 PASS+1 SKIP，实包20组443项、39许可哈希和3个包内运行时通过。见[二维码保存报告](reports/M8-QrExport-2026-11-07.md)、ADR-0056。AUX-001、APP-002、NFR-004 → AdvancedToolsWindow保存/操作跟踪、Workbench清理集合 → AdvancedExportTests、AdvancedExportExitTests及M4Probe四项。原生文件框、慢设备与平台矩阵仍待验。

## RC42：图片对比导出取消与退出清理

图片对比导出可主动取消，失败或取消保留预览、参数与A/B原图；退出等待当前及已关闭重开窗口，并先完成录制关闭。新增七例、定向93项、实际App23项通过；完整766 PASS+1 SKIP，实包20组447项、39许可哈希和3个包内运行时通过。见[对比导出报告](reports/M8-ComparisonExport-2026-11-07.md)、ADR-0057。CMP-002、APP-002、NFR-004 → ComparisonWindow导出/任务跟踪、Workbench清理集合 → ComparisonExportTests、ComparisonExportExitTests、M7Probe四项。原生文件框、慢设备与平台矩阵仍待验。

## RC43：核心输出退出清理

核心贴图和编辑器输出统一登记清理任务；退出取消并等待全部输出，快照保存失败后新输出可重试。贴图保存占用目标时保留旧文件并明确重试。新增10例、定向144项、实际App13项通过；完整776 PASS+1 SKIP，实包20组451项、39许可哈希和3个包内运行时通过。见[核心输出报告](reports/M8-CoreOutputExit-2026-11-07.md)、ADR-0058。EDT-003、PIN-002、APP-002 → Workbench输出跟踪和贴图回调 → CoreOutputExitTests及OutputPerformanceProbe四项。真实剪贴板、原生文件框和平台矩阵仍待验。

## RC44：嵌套消息循环输出清理

复现并修复二维码、对比和历史同步命令在嵌套消息循环中提前清理的问题，改为先登记任务再执行操作。新增六例，初始三例FAIL保留；修复后定向172项通过，M4/M7实际App共93项通过，完整782 PASS+1 SKIP，实包20组453项、39许可哈希和3个包内运行时通过。见[嵌套清理报告](reports/M8-NestedOutputCleanup-2026-11-07.md)、ADR-0059。APP-002、HIS-001、AUX-001、CMP-002 → RegisteredUiOperation及三个命令入口 → NestedOutputCleanupTests、M4/M7新检查。原生系统保存框仍待人工验收。

## RC45：问题附件输出清理

问题附件先登记任务并拒绝保存框内重入，取消/失败保留内容可重试；退出先结束录制，再等待附件清理。新增九例，保留首次三例FAIL和复验2 PASS/1 FAIL；最终定向104项、实际App28项通过，完整791 PASS+1 SKIP，实包20组457项、39许可哈希和3个包内运行时通过。见[附件输出报告](reports/M8-AttachmentOutput-2026-11-07.md)、ADR-0060。APP-002、QA-001、NFR-004 → BugAttachmentWindow保存流程/Workbench退出顺序 → AttachmentOutputTests及M7Probe四项。原生文件框和平台矩阵仍待验。

## RC46：截图按钮流程与窗口过渡

RC46在截图隐藏前临时关闭本应用窗口过渡，修复窗口IsVisible已为false但采集仍带残影的问题；取色、长截图和录制选区复用。新增真实按钮流程探针19项、37帧，定向94 PASS、50秒；完整792 PASS+1 SKIP，实包21组476项、39许可哈希和3个包内运行时通过。见[截图流程报告](reports/M8-CapturePath-2026-11-07.md)、ADR-0061。CAP-002/006/008、SCR-001、REC-001、NFR-001 → CaptureWindowTransitions及Workbench三入口 → CapturePathProbeTests/真实App。全局热键、物理输入、活动录制让路和平台矩阵保持待验。

## RC47：活动录制让路与恢复

RC47修复录制让路队列超时后仍显示正在录制的问题：终止状态不可被迟到回复覆盖，排队命令取消，首次刷新可恢复连接并重新录制；保留录制/长截图控制窗原有动画策略。新增四例，定向124 PASS，实际App18项通过；完整796 PASS+1 SKIP，实包21组483项、39许可哈希和3个包内运行时通过。见[录制让路报告](reports/M8-RecordingPriority-2026-11-07.md)、ADR-0062。NFR-004、REC-001/002、CAP-006、APP-002 → RecordingWorkerClient中断状态/RecordingWindow重连/Workbench过渡作用域 → RecordingCapturePriorityTests与M6Probe。自有窗口故障检查不替代真实目标、平台矩阵与当前候选长稳。

RC47已固定`f3e87ca`并于北京时间2026-11-07 16:59启动新八小时测试，PID/启动时间/包哈希已核对；当前仍运行，不能计为通过。见[RC47长测记录](reports/M8-RC47Soak-2026-11-07.md)。

## RC47补验：冻结画面与窗口生命周期

新增五例：跨进程原生父/子窗口裁剪及隐藏/最小化/销毁，源窗变色/关闭后的冻结像素交付。定向8 PASS、单测192 PASS、构建零警告/错误；产品源代码和固定候选包未改变，未重跑全量。见[窗口生命周期报告](reports/M8-WindowLifecycle-2026-11-07.md)。CAP-004/CAP-006 → Win32WindowLocator/CaptureOverlayWindow → WindowLocatorLifecycleTests/FrozenWindowCaptureTests。真实应用、混合DPI、物理输入仍待验；八小时负载继续运行。

## RC47补验：跨进程热键冲突

新增五例独立进程真实热键占用测试：四动作交换冲突回退、配置保留、启动提示、释放后重新注册及退出释放。工作台/热键定向98 PASS，单测192 PASS，构建零警告/错误；产品和固定RC47包未变。CAP-001 → HotkeyService/WorkbenchWindow → WorkbenchHotkeyConflictTests，实际全局物理按键仍待验。见[热键补验报告](reports/M8-HotkeyConflict-2026-11-07.md)。

## RC47补验：编辑器原生消息手势

新增36例自有HWND定向鼠标/键盘消息测试，覆盖裁剪/留白、四旋转、三编辑缩放下的矩形创建、移动、缩放、Esc和捕获中断，验证导出像素与撤销/重做。相关回归97 PASS、单测192 PASS、构建零警告/错误；产品代码及固定RC47包未变。EDT-001/002仍需物理输入、其他工具和混合DPI验收。见[手势报告](reports/M8-EditorNativeGestures-2026-11-07.md)。

## RC47补验：贴图原生滚轮和菜单

新增六例自有HWND原生滚轮/右键菜单/关闭测试；贴图相关回归77 PASS、单测192 PASS、构建零警告/错误。实际菜单鼠标点击关闭和同一受限管理器资源复用通过；菜单Esc消息探针未取得有效键盘焦点，失败记录保留，T06及物理输入仍待验。产品与固定RC47包未改变。见[贴图输入报告](reports/M8-PinNativeInput-2026-11-07.md)。

## RC47补验：正常启动与单实例

新增显式独立正常启动探针，直接运行未修改RC47包的空参数入口。14项检查通过、7个App进程exit0；关闭到托盘、隐藏/最小化唤回、三个同时第二实例、界面退出和重启均有证据。配置字节不变，默认目录恢复不存在；只保留本轮带标记的新数据。构建零警告/错误、单测192 PASS、协议回归4 PASS。见[正常启动报告](reports/M8-NormalStartup-2026-11-07.md)、ADR-0063。真实用户数据迁移、异常退出/硬件矩阵仍待验，M8开放。

## RC47补验：受控异常退出后的正常启动

显式受控终止模式共22项通过：8个正常App进程exit0，1个指定故障进程exit−1。正常入口识别未完成会话并显示提示，再退出释放窗口/互斥体/会话标记；配置不变。构建零警告/错误、单测192 PASS、协议回归4 PASS。历史与贴图恢复未启用，不能宣称内容恢复通过。见[恢复报告](reports/M8-NormalCrashRecovery-2026-11-07.md)。产品及固定包未变，下一步补正常入口的真实图像/贴图内容恢复；M8开放。

## RC47补验：正常入口贴图内容恢复

通过实际文件框打开生成图并从界面贴图、正常重启恢复；移动并开启穿透后等待真实周期快照，指定进程异常退出，再正常启动恢复图片/位置并关闭穿透。41项检查通过；八个正常App进程exit0、一个指定故障exit−1；四份落盘快照解码像素一致。完整构建零警告/错误，单测192 PASS、定向集成116 PASS。PIN-001/004/005、APP-002 → Workbench/PinManager/PinWindow快照与正常恢复 → StartupProbe的PinRecovery模式。产品和固定RC47包未变；写入中断/断电、物理输入、多屏和完整日用验收仍开放。见[内容恢复报告](reports/M8-NormalPinRecovery-2026-11-07.md)。下一步补正常入口原生保存框与输出内容核验。

## RC47补验：正常入口原生保存框

实际保存框取消、PNG/JPEG导出、覆盖提示拒绝保留原字节/确认才替换，共29项实包检查通过，七个App进程exit0。PNG逐像素一致，JPEG实际解码并核对误差；完整构建零警告/错误，单测192 PASS、定向回归154 PASS。EDT-003、APP-002 → WorkbenchWindow.SaveImageAsync/ImageTransfer.SaveAsync → StartupProbe.FileOutput。固定产品包未改变；复杂编辑后导出、权限/磁盘满、剪贴板和平台矩阵仍待验。见[正常保存报告](reports/M8-NormalFileOutput-2026-11-07.md)。下一步补正常编辑后输出与原生保存失败恢复，M8开放。

## RC48：正常编辑后保存与占用恢复

修复文件被占用而原子替换失败时只提示权限不足的问题，通用访问拒绝提示同时涵盖权限、只读和占用。正常入口通过真实裁剪对话框、旋转、撤销/重做和保存框验证像素；编辑后保存失败仍保留旧文件与当前编辑，释放占用后可重试。源码正常入口52项通过，构建零警告/错误，完整848 PASS+1 SKIP（隔离剪贴板）。EDT-002/003、APP-002、T07/T10 → UiErrors/Workbench/ImageTransfer/EditorView → StartupProbe.FileOutput/EditedOutput。见[编辑输出报告](reports/M8-NormalEditedOutput-2026-11-07.md)、ADR-0064。无新增依赖；RC48包M6采样被长测窗口遮挡而失败，证据保留；RC49改为移动自有测试源并核对采样点所属PID，实包19项通过；最终单测192、录制定向15 PASS，包21组484项及正常入口52项通过，39许可哈希/三个包内运行时通过。RC47长测保持原进程，版本范围分开记录。M8开放。

RC49最终候选ZIP SHA256为`F8F4A7240BA7D0E529FD7BA6359025C669132104068C3CE7E353EEA577C4ECEB`。真实按钮热路径P95=156.2626ms；旧采集片段口径143.699ms分开记录。下一步审计贴图置顶/取消置顶的原生样式与实际命中；八小时、物理输入及平台门禁仍开放。

## RC49补验：贴图原生置顶与真实前台

新增两例原生样式回归，贴图相关78 PASS、单测192 PASS、最终构建零警告/错误。未修改RC49包正常入口32项通过：真实菜单取消/恢复置顶、跨自有进程窗口遮挡、菜单后保持另一窗口前台、NOACTIVATE和原HWND保留；七个App进程exit0，默认配置目录恢复不存在。PIN-003 → PinWindow/PinManager → PinNativeTopmostTests与StartupProbe.PinTopmost。普通激活失败、外部置顶遮挡和夹具Z序假设的失败证据均保留；最终公开UIA焦点操作只在前台仍属于本轮进程时请求。见[原生置顶报告](reports/M8-NativePinTopmost-2026-11-07.md)、ADR-0063补充。产品代码、固定包及依赖未变。物理快捷键/托盘组合、Win10和混合DPI仍待验；下一步继续透明度调整及输入焦点路径，M8开放。


## 2026-11-07：贴图透明度实际合成与原生保存补验

PIN-003 → PinWindow.SetOpacity/菜单/NOACTIVATE → StartupProbe.PinOpacity：未修改RC49包正常入口36项通过，六次透明度菜单操作的18个桌面采样点符合预期（最大通道差1），保持另一自有窗口前台；50%透明度下从贴图菜单保存PNG，全像素仍等于原图。最终构建零警告/错误、单测192 PASS，共用置顶菜单32项、文件输出52项回归通过；每轮七个正常App进程均exit0，默认配置目录恢复不存在。首轮重复阶段计数键已纠正并保留证据。详见[透明度报告](reports/M8-NativePinOpacity-2026-11-07.md)、ADR-0063补充。产品和候选包未改，物理Ctrl+滚轮/持续打字、源图alpha及多设备矩阵仍未验收；下一步检查透明源图显示与保存，M8继续开放。


## 2026-11-07：未编辑透明图导出保真，RC50

本轮发现并修复实际缺陷：任意RGB透明图即使没有编辑，也会因预乘alpha往返改变颜色；512像素专项每例956个非零alpha颜色字节变化，旧RC49正常入口亦复现保存不一致。AnnotationRenderer仅在HasEdits=false时复制到新的96-DPI BGRA位图，保留全部像素并去除文件元数据；标注、隐私遮罩及其他编辑仍走合成。EDT-002/003/005、PIN-001/003 → AnnotationRenderer/EditorView/PinWindow → AnnotationTests三例与StartupProbe.PinAlpha/PinOpacity。完整853 PASS+1 SKIP；RC50包23进程exit0、21组484项通过、39许可哈希及3包内运行时通过；正常透明图59项、文件输出52项分别通过。见[修复与证据](reports/M8-PinAlpha-2026-11-07.md)、ADR-0065。

候选为`SnapFusion-0.8.0-rc.50-win-x64.zip`，SHA256 `5790C7679F9FBDC2A9287DCCADC5893AB791C7552DCF2F6B14B5F925ED261D7A`。RC49旧失败样本与初始纯色样本通过记录均保留，不能用后者掩盖任意RGB缺陷。RC47八小时进程独立继续运行，尚非RC50长测。物理输入、Win10/混合DPI和隔离剪贴板门禁仍开放；下一步检查透明贴图旋转/镜像及恢复后的保存内容。


## 2026-11-07：透明贴图变换与恢复实包补验

产品与RC50固定包未改。新增PIN-004八种旋转/镜像组合的全alpha/BGRA回归首次通过；单测192 PASS、贴图/管理/持久化定向172 PASS、最终构建零警告/错误。PIN-003/004/005、APP-002 → PinWindow/PinSessionService/Workbench恢复 → StartupProbe真实菜单、正常重启与周期快照后受控终止：最终102项通过。恢复后的50%透明度由实际桌面采样验证，三次实际保存的160×256变换图全字节相等，故障前后位置(160,160)保持；八个正常App exit0、一个指定故障进程exit−1。菜单消息在移动窗口后超时的失败证据保留，修正为先菜单再移动，只影响探针。见[完整报告](reports/M8-TransformedPinRecovery-2026-11-07.md)、ADR-0063补充。

本轮不是全量套件重跑，不把新增八例叠加进上一轮853 PASS+1 SKIP冒充新的全量结果。写盘中断/断电、物理输入、Win10、多显示器与混合DPI继续待验；RC47原八小时进程独立运行。下一步审计多贴图恢复容量与失败路径，M8仍开放。


## 2026-11-07：不完整贴图恢复的数据保留修复，RC51

发现并复现两处真实丢失：启动恢复遇50张容量上限时旧图未进入待恢复集合；快照PNG被共享锁阻止读取时按损坏跳过，退出已替换清单后才清理失败。修复为保留已解码未打开图、区分暂时无法读取条目并在后台重试；成功读取但尚未显示的图持续加入后续快照，数量/像素/字节预算及策略清除一并覆盖。PIN-005/APP-002/PIN-001 → WorkbenchWindow恢复、PinSessionService → StartupPinRecoveryTests新增四例。原始失败日志、ADR-0066及[完整报告](reports/M8-IncompletePinRecovery-2026-11-07.md)保留。

最终构建零警告/错误；完整865 PASS+1 SKIP，实包23进程exit0、21组484项通过、39许可哈希和3个包内运行时通过；正常入口变换恢复102项与文件输出52项分别通过。固定`SnapFusion-0.8.0-rc.51-win-x64.zip`，SHA256 `2606862AA942F1A760C33A61906BC9DA047C8F0164A983C4987D35EA63290110`。新共享锁/容量故障注入属于源码真实WPF集成测试，不冒充实包重复注入。M8仍开放，RC47长测独立继续，真实ACL/磁盘满/断电及跨设备/物理输入待验；下一步检查恢复失败后的继续使用与多次策略切换边界。
