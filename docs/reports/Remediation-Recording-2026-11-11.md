# 录制专项整改：区域光标采集、首帧保留与窗口风险

**状态：DXGI 区域采集与首帧保留改进已接入，但全量及 focused-11 又观察到 DXGI 首帧光标像素为 0；捕获管线与夹具实际呈现时序的责任边界尚未确认。区域首帧问题未闭环，窗口 WGC 历史问题也未关闭。撤销此前“区域已完成修复”的结论；本文不关闭 G07A / M8-REC-CURSOR-003，也不是完整发布验收报告。**

- 日期：2026-11-11。关联：[本轮整改总报告](Remediation-2026-11-11.md)、[G07A 历史报告](Handoff-G07A-2026-11-08.md)、[M8 原生首帧诊断](M8-RawCursorStartup-2026-11-08.md)、ADR-0076/0078/0083。
- 本轮证据根：`artifacts/remediation-20261111/`。目录没有可用 Git 历史，不编造提交号。
- 当前环境快照：`artifacts/remediation-20261111/environment-full-03.json`，采集于 2026-11-11 20:55:55.9869 +08、full03 运行期间，但已晚于该轮性能失败用例的结束时间 20:50:28.1807 +08。它是当时的当前环境记录，**不是失败瞬间的 snapshot，也不能回填历史首帧反例的环境**。只关联该轮及环境未变时的后续包验证；记录 OS 26300.9711 / 26H2、显卡与驱动、200% 显示缩放及 console 会话，HDR 等未可靠读取项明确为 unknown。
- 本机桌面验证为当前 200% 缩放环境；光标夹具采用实际 HWND 物理尺寸 320×200，第 6 节核心截图性能证据实测完整显示器为 2560×1600。当前门禁读取实际显示器全范围，不再要求固定分辨率，也不缩小采集面积。不能把历史 100% 环境数据与本轮结果当成同一次运行。
- 以下只列已经完成的专项执行。后续完整单元、集成和打包成绩由总报告登记；没有执行用户明确排除的 8 小时长稳。

## 1. 产品变更与边界

### 区域带光标录制

`RecordingEngine` 对“区域 + 录入鼠标指针”选择新的 `DesktopRegionCapture`；区域关闭光标和所有窗口录制仍使用 WGC。窗口采集没有被替换成桌面裁剪，保留被其他窗口部分遮挡时仍录制目标窗口自身内容的语义。

新实现按目标显示器枚举所属 adapter，在对应 D3D11 设备上创建 DXGI duplication；GPU 先复制所选物理 ROI，再回读和处理旋转，不把整屏原始像素复制到托管数组。设备、帧、映射和指针形状均由录制 worker 的单一 actor 管理。构造失败、设备丢失和释放失败进入明确错误路径，释放资源并清零未交付像素；已确认 PNG 保留供恢复。初始化不可用报告 `CURSOR_CAPTURE_UNAVAILABLE`，运行中丢失报告 `CURSOR_CAPTURE_LOST`，界面说明可以关闭光标后重试，不静默回退到旧带光标 WGC 路径。

DXGI 支持光标已经嵌在桌面图像内，也支持单独提供指针平面。产品保留已嵌入图像，仅在元数据表示存在可见的独立指针时合成，避免双光标；隐藏时不读取 API 未定义的位置。独立指针支持 MONOCHROME 的 AND/XOR、MASKED_COLOR 的替换/XOR、COLOR 的 alpha 混合，校验格式、长度、pitch、坐标与裁剪。位置按物理显示器坐标处理，不重复减去 hotspot。[官方桌面复制与指针说明](https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api)、[指针格式](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ne-dxgi1_2-dxgi_outdupl_pointer_shape_type)、[隐藏时位置的有效性](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_pointer_position)

`AcquireNextFrame(0)` 不等待下一帧，循环和逐行拷贝检查取消；静止内容继续沿用已确认画面及原有录制时钟。GPU `Map` 仍是同步调用，不能据此宣称整个采集函数绝不阻塞。核心截图让路仍依赖既有 worker 隔离和超时终止保护，不提高原有限额。[AcquireNextFrame 的超时语义](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutputduplication-acquirenextframe)

### 第一份输出保留第一份原生帧

原 `CaptureTick` 每次读取最多两帧并取最后一帧，第一次输出也会丢掉队列中的第一帧。新增 `CaptureFrameSelector`：首个成功输出只读取一帧；后续最多读取两帧以控制延迟。是否为首次由成功提交的 `frameCount` 决定，空读、异常或取消不会提前推进首次状态；丢弃和异常路径清零已获取缓冲区。

这是独立、可确定复现的内容保留修复。它没有证明 WGC 原生首帧光标缺失的根因已经解决；恰好相反，新的测试直接保留并检查第一帧，不通过消费后面的帧掩盖缺失。

涉及产品文件：`src/SnapFusion.Recording/Capture/` 下的 `IRecordingCapture.cs`、`DesktopRegionCapture.cs`、`DesktopPointerCompositor.cs`、`DesktopFrameGeometry.cs`、`CaptureFrameSelector.cs`、`WgcCapture.cs`，以及 `src/SnapFusion.Recording.Worker/RecordingEngine.cs`。公开 WGC 构造路径仍采用原初始化顺序。

## 2. DXGI 路线的真实证据

最初“只取 DXGI 指针形状，再覆盖到关闭光标的 WGC 图像”的 PoC 在本机失败。`dxgi-pointer-test-02/dxgi-pointer-02.trx` 两例均因首个形状为空而失败，不能计作通过。第二轮额外读取自有夹具的 DXGI ROI 后，证据明确显示本机光标已嵌入桌面像素：

| 原生 PoC | DXGI ROI 帧数 | 首帧光标像素 | 指针区域图像种类 | 其他观测 |
|---|---:|---:|---:|---|
| 静态箭头 | 158 | 493 | 1 | 指针区域外差异为 0；WGC 关闭光标的首帧为 0 光标像素 |
| 等待动画 | 116 | 1104 | 17 | 指针区域外差异为 0；WGC 关闭光标的首帧为 0 光标像素 |

两组均为 `SeparatePointerVisible=false`，显式 `GetFramePointerShape` 返回成功但所需长度为 0。这符合嵌入指针的 API 分支，不能把“无独立形状”当成“桌面没有光标”。产品因此采用完整 DXGI 区域图像并兼容独立指针平面，而不是继续依赖单独形状。

原始证据：`dxgi-pointer-02/static/metadata.json`、`dxgi-pointer-02/animated/metadata.json`、同目录 PNG、`dxgi-pointer-02.log` 与上述失败 TRX；第一轮原始证据仍保留在 `dxgi-pointer-01/` 和 `dxgi-pointer-test-01/`。实验属于显式 opt-in 诊断，默认跳过不能计作通过。

## 3. 已完成的定向验证

下表路径均相对于本轮证据根。数字来自对应 TRX 的结果与标准输出，没有借用历史包成绩。较早的局部 PASS 保留为具体运行结果，不能覆盖后续 FAIL。

| 验证 | 实际结果 | 原始证据 |
|---|---|---|
| 首帧选择单测 | 6/6 PASS；首次/后续、空读、读取失败、读取前后取消 | `unit-05/unit-05.trx`，`CaptureFrameSelectorTests` |
| 指针合成与旋转单测 | 合成 9/9、几何 9/9 PASS；覆盖 AND/XOR、MASKED、alpha、padding、负坐标/极值裁剪、错误格式与取消、四种旋转 | `unit-05/unit-05.trx`，`DesktopPointerCompositorTests`、`DesktopFrameGeometryTests` |
| 产品 DXGI 8 个新采集会话 | 每次第一份原生帧均为 493 光标像素；取消读取断言通过 | `focused-07/focused-07.trx`，`DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor` |
| 区域真实等待动画与导出 | 11 个确认帧、10 种指针图像；首时间戳 0；GIF 逐帧平均 RGB 误差最大值 0，MP4 光标保留率最小值 0.9923 | 同上，`DesktopRegionAnimatedCursorSurvivesRecordedPngGifAndMp4` |
| 区域/窗口光标开关产品回归 | 两例 PASS；关闭时光标像素 0，开启时每帧 493；原始 PNG 哈希在导出后不变 | 同上，`CursorOptionChangesOnlyCursorPixelsInActualRecording` |
| 窗口 WGC 默认初始化 | 48 个新会话，第一帧均 493 光标像素，缺失 0、区域外差异 0 | `focused-09/focused-09.trx`；`window-cursor-startup-01/baseline/first-frames.json` 及全部首帧 PNG |
| 窗口 WGC 启动前 false→true 实验 | 48 个新会话，第一帧均 493 光标像素，缺失 0、区域外差异 0；没有观察到优于默认的证据 | 同上；`window-cursor-startup-01/before-start-transition/first-frames.json` 及全部首帧 PNG |
| 窗口动画，无遮挡 | 12 帧、9 种指针图像；首时间戳 0；GIF 误差 0，MP4 最小光标保留率 0.9923 | `focused-09/focused-09.trx`，`WindowAnimatedCursorPreservesOwnPixelsAndExportsEvenWhenPartlyCovered(covered: False)` |
| 窗口动画，部分遮挡 | 12 帧、9 种指针图像；首时间戳 0；GIF 误差 0，MP4 最小光标保留率 0.9936；录制仍保留被遮挡目标的原背景 | 同上，`covered: True` |
| 窗口 8 个独立冷 worker | 8 个不同进程，无先行关闭光标阶段；每个首 PNG 均为 493 光标像素，时间戳均为 0 | `focused-10/focused-10.trx`，`WindowRecordingColdWorkerSessionsKeepTheirFirstCursorPng` |
| 原有原生窗口/区域/开关切换序列 | 默认/禁用自有过渡各 24 会话，共 48 会话、456 帧；两例 PASS，`missingEnabled=0`、`unexpectedBackground=0` | `raw-wgc-startup-test-01/raw-wgc-startup-01.trx`；`raw-wgc-startup-01/transitions-default/`、`transitions-disabled/` 的 JSON 和 PNG |
| 全量中的区域原生首帧回归 | FAIL：光标像素为 0；当时还未加入逐会话证据，不能补造失败会话编号 | `integration-final-01/integration-final-01.trx`，`DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor` |
| 原时序区域首帧留证复测 | FAIL：Session 0 第一帧 0、其后 8 帧均 493，Session 1–7 首帧均 493 | `focused-11/focused-11.trx`；`dxgi-firstframe-investigation-01/first-frames-634506f91303450d94fe6973cdfdc8fb/` |
| 新夹具直接采集 / WGC 观察后 / DXGI 观察后 | 三组各 8 首帧均 493，实验 PASS；本次 baseline 自身未复现，不能证明观察或预热修复了问题 | `dxgi-presentation-test-01/dxgi-presentation-01.trx`；`dxgi-presentation-01/presentation-eb255163c72e474b999343a5a38ad0dc/` |
| 真实 worker 后端/退出方式切换 | 实验 FAIL，但 12/12 目标首帧均 493；3 项失败是捕获前句柄仍为 Wait、读取后已为 Arrow 的夹具前置断言，**不是 3 个缺光标首帧** | `native-evidence-12/native-evidence-12.trx`；`backend-switch-01/backend-switch-ca8840d9a75e43fcbe01f13607baffc4/` |
| 同一稳定夹具、真实 worker 退出后立即切换 | PASS：独立观察首帧 493，DXGI/WGC 目标共 12 首帧均 493、区域外差异 0；真实退出到创建间隔 0.0569–0.7398 ms | `focused-13/focused-13.trx`；`stable-backend-01/stable-transition-5e79726d7cc34c7795ccfb05e711c2d4/` |
| 新夹具后端诊断的输入同步复测 | FAIL：捕获前显式读回仍为 Wait 65541，未通过 Arrow 65539 前置条件；没有产生新的目标首帧缺光标证据 | 同上，`DesktopRegionFirstFramesAfterRealWorkerBackendShutdownAndTermination` |
| 第二轮全量中的两种默认区域首帧回归 | 独立观察后 8 首帧均 493；保留原时序的即时 8 首帧本次也均 493，区域外差异全部为 0；两例 PASS，不能覆盖首轮与 focused-11 失败 | `integration-final-02/integration-final-02.trx`；`dxgi-full-02/observed-first-frames-e22a173378df43c7a236b5e941f49c5b/`、`first-frames-6d0399c246a4446a9dc65b0dd55caaa9/` |

产品动画测试逐一解码确认 PNG 与导出的 GIF/MP4，检查光标存在、动画图像变化、背景及导出前后 PNG 哈希；有损 MP4 使用既有逐帧质量门槛，不把它写成无损相等。遮挡夹具另用实际 `WindowFromPoint` 确认绿色遮挡窗存在，录制中保留目标原有背景，因此桌面裁剪不能冒充窗口采集通过。测试只使用自有夹具，不移动系统指针；显示中的箭头/等待光标在结束后恢复。

较早产品测试的临时 PNG/导出由测试目录生命周期清理，长久保留的是 TRX/日志中的断言与统计；原生 PoC、48+48 初始化实验、原 raw 序列及后续首帧/呈现/后端切换诊断显式保留相应 PNG/JSON。新的区域首帧测试无显式证据目录时将保留到系统临时目录并把完整路径写入 TRX；有 `SNAPFUSION_DESKTOP_REGION_EVIDENCE` 时保留到指定目录的唯一子目录。不要把不同测试的证据保留方式混淆。

## 4. 新区域反例、对照实验与当前归因边界

### 原时序反例是真实图像现象，尚未证明是产品漏画

focused-11 的 `cursorSetQpc=15049636692533`，Session 0 在设置箭头后 2.0649 ms 开始构造 DXGI，28.3415 ms 构造完成。失败原生首帧的 `LastPresentQpc=15049637033753`，即设置后 34.1220 ms、构造完成后 5.7805 ms；42.7285 ms 时收到并保存，图像是完整原背景、没有光标。下一原生帧在设置后 66.9646 ms 已有 493 个光标像素，其后记录的 7 帧也为 493。Session 1–7 的第一原生帧都为 493。

失败帧与成功后续帧的 Win32 光标标志均为 1、句柄为 65539、位置未动且 `WindowFromPoint` 是自有夹具；DXGI `LastMouseUpdateQpc=0`、独立指针不可见、形状长度为 0，区域外差异为 0。这排除了“设置光标之前的旧画面”这一简单解释，却不能证明失败帧生成时真实桌面已显示箭头。测试当时只在 Show/SetWindowPos 后等待 Dispatcher idle，再 SetCursor 并立即创建采集；没有独立图像观测证明设置后的光标已经呈现。[SetCursor 的公开语义](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setcursor)没有提供合成器完成屏障；[DXGI 帧信息](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)说明鼠标更新时间为 0 时位置字段无效，也不等同于“嵌入光标已就绪”。

原生首 PNG 及异常后续始终保留，不被第二帧替换。当前只能登记“DXGI 首帧观察到缺光标、归因未确认”，不能仅以夹具时序的可能性撤销 FAIL，也不能把它直接定性为产品合成算法遗漏。

### 三组呈现观察没有提供改善的因果证据

实验固定先执行 8 个全新夹具直接采集，再执行 8 个全新夹具经独立 WGC 观察到背景与光标后采集，最后执行 8 个全新夹具经独立 DXGI 观察后采集。观察者先销毁，再创建全新的目标采集，目标第一原生帧不丢弃；所有观察帧与目标首帧都存档。

本次三组 24 首帧全为 493。baseline 的 Session 0 在 SetCursor 后 1.3007 ms 构造、30.0625 ms 原生呈现，与 focused-11 的失败时序接近，并没有新增固定等待。观察后目标的首次创建分别延后至约 41.9040 ms、36.2994 ms，但 baseline 自身已通过，所以不能从这些结果推导观察有效。观察者还会预热 D3D/WGC/DXGI，这个混杂因素被明确记录，未把它引入产品来冒充修复。

### 12 次后端切换没有复现缺光标，暴露了另一个夹具前置问题

前序均为真实录制 worker，显示等待动画并确认至少 3 个 PNG；正常分支先 Stop/Shutdown 释放采集，终止分支在 Recording 中终止专属 Job。之后关闭旧夹具并创建箭头新夹具。6 种条件执行正反两轮：

| 前序 / 退出方式 | 两次目标首帧光标像素 | 严格前置状态结果 |
|---|---|---|
| DXGI 开光标 / 正常停止 | 493、493 | 两次捕获前仍读到 Wait 65541，读取后为 Arrow 65539 |
| WGC 开光标 / 正常停止 | 493、493 | 两次前后均 Arrow |
| WGC 关光标 / 正常停止 | 493、493 | 两次前后均 Arrow |
| DXGI 开光标 / 活动中终止 | 493、493 | 两次前后均 Arrow |
| WGC 开光标 / 活动中终止 | 493、493 | 第二次捕获前 Wait、读取后 Arrow |
| WGC 关光标 / 活动中终止 | 493、493 | 两次前后均 Arrow |

12 个首帧像素哈希相同，区域外差异均为 0；没有触发异常像素后的后续采样，`frames` 总数就是 12。三项 FAIL 来自前后句柄必须等于预期 Arrow 的断言，不应写成新的缺光标反例。元数据都为鼠标更新时间 0、独立指针不可见、形状长度 0；原生呈现时间在设置后 22.0501–28.8639 ms。前序退出到目标创建实际为 66.3308–82.9443 ms，新夹具 Show/Close 等过程引入了间隔，因此也未检验极短退出切换。

这组结果不支持“WGC 前序必然导致 DXGI 缺光标”的判断。TRX 中前后测试开始/结束只隔约 2 ms 也不等于两次原生采集只隔 2 ms：例如窗口动画测试先 Stop 释放 WGC，再执行 GIF/MP4 导出，最后才结束测试。

针对新后端诊断的自有 WPF 窗口尝试了 `Mouse.Synchronize` / `Mouse.UpdateCursor` 与显式句柄读回，仍保留原断言。focused-13 在该前置检查就读到 Wait 而失败，说明同步尝试不充分，本次并未产生可据以评价的新目标首帧；不能把它写成产品修复或新的像素缺失。该诊断继续表示“即时切换后的夹具状态尚未满足”，不通过强行等待某个目标帧出现而变绿。[Mouse.Synchronize](https://learn.microsoft.com/en-us/dotnet/api/system.windows.input.mouse.synchronize)、[Mouse.UpdateCursor](https://learn.microsoft.com/en-us/dotnet/api/system.windows.input.mouse.updatecursor)

### 稳定前置下的短间隔切换验证通过，但不关闭即时与历史风险

`StableVisibleCursorSurvivesImmediateWorkerToNativeBackendTransitions` 使用同一 HWND/Arrow，先由独立 WGC 图像观察到 493 个光标像素后关闭观察者；之后不重建夹具、不再 SetCursor。6 种真实前序正常/终止退出后，分别立即创建 DXGI 或 WGC 目标。focused-13 的 12 个目标首帧均为 493，区域外差异均为 0，前后句柄都是 Arrow，未消费第二个目标帧来判定通过。

| 前序 | 到 DXGI 目标的实际退出间隔 | 到 WGC 目标的实际退出间隔 | 两个目标首帧 |
|---|---:|---:|---|
| DXGI 开光标 / 正常停止 | 0.7398 ms | 0.0839 ms | 均 493 |
| WGC 开光标 / 正常停止 | 0.0823 ms | 0.0569 ms | 均 493 |
| WGC 关光标 / 正常停止 | 0.1326 ms | 0.3604 ms | 均 493 |
| DXGI 开光标 / 活动中终止 | 0.7089 ms | 0.1110 ms | 均 493 |
| WGC 开光标 / 活动中终止 | 0.1646 ms | 0.1714 ms | 均 493 |
| WGC 关光标 / 活动中终止 | 0.0596 ms | 0.1469 ms | 均 493 |

这说明本组已有光标图像证据、稳定窗口与形状的前提下，后台正常或异常退出并未必然导致下一个原生首帧漏光标。它不证明 focused-11 已修，也不能建立跨环境概率保证。观察者会预热图形 API，WGC 图像观测不等于物理显示器最终输出的直接测量；这些局限都写入原始 JSON。

另新增独立的默认回归 `DesktopRegionFirstFramesPreserveAnIndependentlyObservedStationaryCursor`：同一夹具经独立 WGC 观察后关闭观察者，保持窗口/光标不变，再检查 8 个全新 DXGI 的第一原生帧。第二轮全量中独立观察的第一帧和 8 个目标首帧均为 493，区域外差异为 0。原 `DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor` **名称、即时设置时序、原首帧断言和默认执行均不变**，本轮其 8 帧也均为 493；没有转为 SKIP 来消除全量失败。该次通过不撤销首轮与 focused-11 的反例，原即时风险仍未归因。没有增加其他重复矩阵。

产品 `RecordingWindow.StartAsync` 的 `PendingOperation` 保证命令处理完成，不保证光标已进入合成图像；正常框选、设置和点击开始通常提供自然稳定时间，但代码没有 cursor-ready 像素屏障。因此“已独立观察到稳定光标的首帧保留”与“即时 Win32 状态变更后的第一系统图像”应分开描述，不能用任一组替代另一组验收。

## 5. 窗口历史风险为何仍保留

历史失败不只发生在区域模式。`artifacts/M8/cursor-raw-clock/transitions-default/observations.json` 的窗口 Session 17，以及 `transitions-disabled/observations.json` 的窗口 Session 1，均出现开启光标但首帧光标像素为 0。原生时间戳分别晚于构造完成 3.126 ms 和 3.0846 ms；原生开关读回正确，光标可见、未移动、仍位于自有夹具。不能用“构造前旧缓存帧”解释，也不能以禁用窗口过渡或本轮通过撤销历史反例。完整背景与下一帧证据见 [M8 历史报告](M8-RawCursorStartup-2026-11-08.md)。

历史夹具只 Show/Move 一次，等待 200 ms 后在同一窗口执行 24 会话循环，循环内不调用 SetCursor。default 的 Session 17 缺失出现在 sweep 约 9377 ms；前面的 Session 15 区域开光标最后一张原生 PNG 已有 402 个光标像素，距离该缺失帧原生时间仅 578.1613 ms，中间是窗口关光标会话，没有重建夹具或更换形状。disabled 的 Session 1 也已在 sweep 约 645.7 ms。故不能将这些历史窗口反例统一解释成“刚显示新夹具、刚设置形状还未呈现”；它与本轮 DXGI 新夹具反例需要分开归因。

本轮 48 默认、48 启动前切换、8 冷 worker 和原序列 48 会话没有重现，是明确的本机结果，不是故障率统计或跨环境可靠性证明。默认与实验都通过，没有证据证明切换顺序修复了根因。`primeCursorBeforeStart` 仅内部诊断调用可开启，产品保持 `false`；历史“启动后切换”也曾出现反例，见 ADR-0083。

官方资料研究没有建立以下候选做法能修复该历史问题的证据，因此未合并：

- **等待事件或刷新合成器。** `FrameArrived` 表示帧进入池；`DwmFlush` 只等待调用方排队的 DirectX 更新，不刷新整个会话。不能据此推导出外部目标窗口的“光标已进入首帧”屏障。[FrameArrived](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.direct3d11captureframepool.framearrived?view=winrt-26100)、[DwmFlush](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)
- **手工补画当前动画帧。** `CURSORINFO` 仅提供状态、句柄与屏幕位置；`DrawIconEx` 的 `istepIfAniCur` 由调用者指定帧序号，文档没有给出查询当前系统动画相位的保证。历史 CopyIcon PoC 只有一帧而真实等待动画有多帧，不能用静态覆盖声称修复动画。[CURSORINFO](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-cursorinfo)、[DrawIconEx](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-drawiconex)
- **猜测性增加 MultithreadProtected。** 官方接口用于多线程共享 immediate context；本项目 Engine 使用单一 MTA actor，`TryRead`/`Dispose` 检查 owner，context 不向外暴露，未确认并发缺口。Microsoft 录制样例有多个事件线程与共享纹理，样例开启保护本身不足以证明本产品必须开启，更不能证明它修复光标问题。[ID3D11Multithread](https://learn.microsoft.com/en-us/windows/win32/api/d3d11_4/nn-d3d11_4-id3d11multithread)、[官方录制样例](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/screen-capture-video)
- **依赖新 ConfigurationIteration 属性。** 公开属性资料未给出首帧完整光标保证，本轮没有引入该属性，也没有为诊断增加会排除 Windows 10 的硬依赖。[帧属性](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.direct3d11captureframe.configurationiteration?view=winrt-26100)、[会话属性](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.configurationiteration?view=winrt-26100)

未加入固定睡眠、无条件丢首帧、强迫移动指针、静态覆盖或放宽原生像素断言。公开 WGC 初始化保持原行为，新的冷会话回归继续直接检查首 PNG。

## 6. 真实 apphost 的录制让路与恢复验收

`verified-apphost-03/recording-priority-perf/report.json` 和 `verified-apphost-03/recording-priority-blocked/report.json` 均为 `passed=true`、`stage=completed`、`failure=null`，每组 11 项检查全部通过、31 个样本完整保存。每组 `sample-00.json` 至 `sample-30.json` 与汇总报告内的对应记录逐项一致。本节只核对既有运行证据，没有再次执行性能矩阵。

### 入口、渲染模式与计时口径

这次由真实 App 启动入口运行 `RecordingPriorityProbe`，加载正常主题，并读取而不改写 `Program.Main` 已设置的进程级 `SoftwareOnly`。两组 JSON 均记录 `processRenderMode=SoftwareOnly`。夹具 HWND 的 `fixtureRenderMode=Default` 表示窗口未单独覆盖渲染选项，不推翻进程级软件模式。此选择只作用于主程序 WPF；隔离录制 worker 仍走原生 WGC/D3D 采集。

两组均在 192 DPI 下确认实际 HWND / GDI 截图范围为 `(0,0,2560,1600)`，源颜色与独立桌面读回均为 RGB `(220,40,60)`。截图通过正常工作台“区域 / 窗口截图”按钮进入，使用实际 `GdiCaptureProvider`；逐像素验证完整内域的 BGRA 四通道，仅排除四周 8 像素录制指示边框，未缩小截图范围、采样替代全域比较或放宽像素容差。背景录制使用界面原有默认最大边 1280，因此持久化录制 PNG 为 **1280×800**；这与被测核心截图的 **2560×1600** 是两个不同尺寸，不能混写。

每次先由真实 worker 确认至少两帧，再触发截图。阻塞组只锁住自有 client 的命令 exchange，检验原有 80 ms 让路预算、失败状态与专属 Job 终止路径；没有修改产品期限。计时从按钮入口前开始，依次记录 GDI 进入、GDI 返回、严格像素校验结束、实际 `ContentRendered`，以及随后 Dispatcher idle / `DwmFlush` 返回。恢复检查、写证据文件和下一次启动录制均在本次计时结束后进行。

11 项检查覆盖：既有软件模式、2560×1600 物理范围、1 冷 + 30 暖样本、31 次内域精确像素匹配、读回时主窗与录制窗隐藏、呈现时两窗隐藏、同一任务正确暂停/失败、取消后恢复窗口并释放原生 overlay、正常停止/异常终止后的已确认帧保留，以及准备 P95 `<160 ms`、最终呈现 P95 `≤200 ms`。

### 耗时、分段与 GC

下表为 30 个暖样本的累计时间 P95，取排序后第 29 个值；冷样本另列，没有被伪装为暖样本。所有 62 个样本的各累计时点均单调递增。

| 从按钮入口累计到 | 正常暂停 | exchange 阻塞 / 终止 |
|---|---:|---:|
| GDI 进入（准备） | 43.1369 ms | 110.0291 ms |
| GDI 返回 | 78.8190 ms | 146.1031 ms |
| 严格像素校验完成（`VerifiedMs`） | 79.9330 ms | 147.0911 ms |
| `ContentRendered` | 129.7402 ms | 184.1718 ms |
| idle / `DwmFlush` 完成 | **132.8885 ms** | **189.6536 ms** |

另按每一个样本的相邻累计时点相减，再对各段独立排序，得到下列分段 P95；**没有用两个累计 P95 相减，也不能把各段 P95 相加当作端到端 P95**。

| 实际分段 | 正常暂停 | exchange 阻塞 / 终止 |
|---|---:|---:|
| 准备 | 43.1369 ms | 110.0291 ms |
| GDI 调用 | 47.3496 ms | 39.2541 ms |
| 返回后范围检查及完整像素校验 | 1.5806 ms | 1.5652 ms |
| 校验完成至 `ContentRendered` | 56.2463 ms | 43.8379 ms |
| `ContentRendered` 后 idle / `DwmFlush` | 7.5645 ms | 7.4449 ms |

正常组冷样本准备 / 最终呈现为 48.3359 / 174.7162 ms；阻塞组为 113.3637 / **236.7682 ms**。正常暖样本最大值 134.6960 ms；阻塞暖样本最大值 **202.5019 ms**，30 个暖样本中有 1 个超过 200 ms。结论是既定暖 P95 门槛通过，不是全部单次延迟均小于 200 ms，也不是冷启动上限已经通过。

GC 计数在计时前后分别读取，没有强制收集或删除发生 GC 的样本。两组各 30 个暖样本均观察到至少一次 GC；正常组 Gen0/1/2 次数增量累计为 **32/30/30**，阻塞组为 **31/30/30**；两组冷样本均为 **1/1/1**。这些计数不能直接换算成 GC 暂停时间，但足以说明本次 P95 没有排除 GC 样本。

### 已确认帧与恢复证据

正常组 31 个任务在截图前均确认 2 帧，取消截图后正常停止并返回 `Recorded`，每个任务 manifest 均有 2 帧，共 **62 个 PNG**。`ProcessExited=null` 是正常分支不要求终止 worker 的记录语义，不应写成缺少异常退出证据。

阻塞组 31 个任务也均在截图前确认 2 帧，全部记录 `ProcessExited=true`。探针同时检查原 client 已中断、旧进程退出、独占 lease 可打开；再由新的真实 worker 刷新列表，确认原任务不再 active 且可恢复帧数至少为已确认帧数。独立读取 manifest 和 PNG 校验版本/任务身份、顺序、首时间戳 0、后续严格递增、长度、SHA-256 及 PNG 解码尺寸，不向 App 引入 Recording 程序集依赖。最终 1 个任务恢复 2 帧、30 个任务恢复 3 帧，共 **92 个 PNG**；额外帧可以在最近一次状态确认之后提交，没有丢失此前确认帧。

本次文档复核另只读检查两组全部 **62 份 manifest、154 个 PNG**：任务身份、1280×800 尺寸、样本恢复计数、文件顺序、时间戳、文件长度、PNG 头尺寸和 SHA-256 均相符。实际 PNG 解码由上述已通过的阻塞探针执行。所有原始文件仍位于各组 `local-data/recordings/<job-id>/`，没有只凭任务列表的计数宣称内容可恢复。

### 保留此前测试宿主的性能反例

`integration-final-02/integration-final-02.trx` 的 `RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation(blocked: True)` 仍是 **FAIL**：准备 P95 109.4 ms，`ContentRendered` P95 214.2 ms，最终呈现 P95 **248.5 ms**，超过既有 200 ms 门槛。同轮正常分支 PASS，分别为 37.1 / 138.4 / 170.8 ms。原 TRX 与全部样本均保留，没有将这项硬件/默认渲染测试宿主的失败改判为通过。

测试宿主没有走产品 `Program.Main` 的全局 `SoftwareOnly` 初始化；本次 apphost 则验证真实产品已有的模式。两者同时存在渲染路径、运行顺序和诊断实现等差异，不能只凭两次总时间相减认定某项产品代码加速。新的共享 `ExactScenePixelVerifier` 将诊断的逐点读取改为精确向量比较，仍覆盖所有内域 BGRA，并单独记录 `VerifiedMs`；这减少的是计时内的**验证器开销**，不是截图产品提速。当前证据支持“真实 apphost、当前本机及指定暖 P95 口径下两组通过”，不支持删除此前失败、宣称硬件默认路径已修复或扩大成所有机器的性能保证。

### focused-15：默认渲染测试宿主的后续定向结果

build25 后，`focused-15/focused-15.trx` 中上述正常/阻塞两例均 PASS。原始逐次证据为 `priority-latency-focused-15/recording-overlay-False.json`、`recording-overlay-True.json`；每组完整 31 样本，物理截图范围均为 2560×1600，记录 `renderMode=Default`、`requestedRenderMode=null`、`oracle=exact-vector-all-interior-BGRA`，没有为这次执行强制切换到软件模式。

| 30 个暖样本的 P95 | 正常暂停 | exchange 阻塞 / 终止 |
|---|---:|---:|
| 准备 | 24.7929 ms | 97.7379 ms |
| `ContentRendered` | 104.1841 ms | 182.7508 ms |
| idle / `DwmFlush` 完成 | **121.8833 ms** | **194.3783 ms** |

两组冷样本最终呈现分别为 120.7885 / 172.0364 ms，暖样本最大值为 136.9810 / 194.7453 ms；本次暖样本全部 ≤200 ms。按各样本 `VerifiedMs-CapturedMs` 计算的完整像素校验阶段 P95 为 1.5606 / 1.5888 ms。正常组暖样本有 25 个发生 GC，Gen0/1/2 增量累计 26/24/24；阻塞组有 27 个，累计 31/27/27；发生 GC 的样本仍参与计算。

这补充了“同一默认渲染测试宿主在采用精确向量验证器后的本次定向执行通过”的证据。`Default` 是记录的进程渲染选项，不是对每次实际 GPU 执行的独立测量。没有把验证器减少的计时开销算成产品提速，也没有用这次 PASS 改写 full02 的 **248.5 ms FAIL**；后续不得把两次不同运行拼接成无失败的完整回归。

### full03：再次保留默认测试宿主的阻塞性能失败

`integration-final-03/integration-final-03.trx` 已完成，结果为 **1009 PASS、1 FAIL、16 SKIP**。唯一失败是 `RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation(blocked: True)`；原始逐次证据为 `priority-latency-full-03/recording-overlay-True.json`。该用例于 2026-11-11 20:50:04.8746–20:50:28.1807 +08 执行，仍为 `renderMode=Default`、`requestedRenderMode=null`、`oracle=exact-vector-all-interior-BGRA`，实际截图 2560×1600，完整保留 1 冷 + 30 暖样本。

该组暖样本准备 P95 为 **97.7515 ms**，`ContentRendered` P95 为 **184.8548 ms**，最终 idle / `DwmFlush` 呈现 P95 为 **223.2642 ms**，因此按原有 200 ms 门槛判定 FAIL。没有因为准备或 `ContentRendered` 通过就把最终呈现超时判成通过，也没有删除发生 GC 或超时的样本。该反例与 full02 的 248.5 ms 失败同时保留，focused-15 的定向通过不能覆盖它。

### focused-18：真实 apphost 门禁与完整显示器口径

当前 `RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation` 默认启动真实 `SnapFusion.exe` apphost，沿用产品 `Program.Main` 已有的 `SoftwareOnly` 与主题初始化。原进程内 `Default` 测试宿主仍可通过 `SNAPFUSION_PRIORITY_HOST=alternate-host` 显式执行；没有把它改成 SKIP、删除失败或在该宿主上临时切换渲染模式来取得通过。默认分支不允许用 `SNAPFUSION_PRIORITY_RENDER_MODE` 覆盖产品渲染策略。

探针的物理范围前提由固定 `2560×1600` 改为实际显示器的**完整物理 bounds**，对应检查名为 `benchmark-is-the-complete-physical-display`。宽、高必须大于 16，以保留扣除四周 8 像素后的非空校验内域；实际 HWND 范围、GDI 请求及返回范围必须与该显示器一致，仍逐像素精确校验整个内域，没有以较小 ROI 适配设备。输出记录实际范围；本机 2560×1600 通过不表示其他分辨率、DPI 或显示布局已验证。

`focused-18/focused-18.trx` 中正常、阻塞两项录制性能回归均 PASS。两组各有 31 样本、11 项检查，均为 `processRenderMode=SoftwareOnly`、192 DPI、完整 `(0,0,2560,1600)`；实际结果如下：

| 30 个暖样本的 P95 | 正常暂停 | exchange 阻塞 / 终止 |
|---|---:|---:|
| 准备 | 46.7586 ms | 111.4363 ms |
| `ContentRendered` | 127.1357 ms | 179.1492 ms |
| idle / `DwmFlush` 完成 | **130.0457 ms** | **186.2725 ms** |

原始报告及逐次 `sample-00.json` 至 `sample-30.json` 分别位于：

- `priority-apphost-focused-18/recording-priority-apphost-False-20261111-125859-f8d0f564dfcd4ebe91d781662f0cf58b/`
- `priority-apphost-focused-18/recording-priority-apphost-True-20261111-125914-8a68cdbacb70445e91eabb8a6de38a1a/`

正常组 31 个任务各确认并恢复 2 帧，共 62 帧；阻塞组 31 个任务各确认 2 帧、恢复 3 帧，共 93 帧，全部 `ProcessExited=true`，没有任务的恢复计数低于已确认计数。通过的探针包含原有真实 worker 恢复、manifest/PNG 校验；本次文档更新只读核对报告，没有重跑桌面或把报告计数写成新的独立 PNG 审计。

apphost 包装门禁另验证：样本索引必须为 0–30 且仅第 0 个为冷样本、任务身份唯一、累计时点有限且递增、GC 计数不倒退、确认帧至少 2 且恢复不少于确认帧；31 个独立样本文件必须与汇总逐项完全一致。暖 P95 仍仅取原有 30 个暖样本排序后的第 29 个值，独立重算并检查准备 `<160 ms`、最终呈现 `≤200 ms`。没有重试取最好值、增加热身、丢弃慢样本、扣除像素验证时间，或用 `ContentRendered` 替代最终呈现。

这里的 PASS 只指 focused-18 的两项录制性能回归；该 TRX 整组为 16 PASS、1 FAIL，另一个 Quick 交互延迟用例失败由总报告登记，不能把整组写成通过。默认门禁改为真实 apphost 是产品执行口径对齐，**不是 Default 宿主性能失败已修复，也不是诊断校验优化等于产品提速**。本次更新未登记 full04 的结果，其成绩须以完成后的原始证据另行登记。

## 7. 需求状态与后续验证边界

| 项目 | 本轮可确认状态 | 仍不能据此确认 |
|---|---|---|
| REC-001/002：区域带光标 | DXGI 已接入；有局部首帧/动画/导出通过，也有全量和 focused-11 首帧缺光标观察；归因与闭环未完成 | 区域首帧可靠性已经修复，或所有环境均可靠 |
| 首帧内容保留 | 首次只读取一份原生帧，确定性测试通过 | WGC 或 DXGI 原生帧自身必含光标 |
| 窗口光标与遮挡 | 本机当前冷启动、动画、遮挡和导出通过；窗口仍用 WGC | 历史首帧缺失根因已修复 |
| G07A / M8-REC-CURSOR-003 | 区域和窗口首帧风险均继续记录；保留新实现、原始反例及有效的局部通过证据 | 区域或整个缺陷已经关闭 |
| NFR-004：核心截图优先 | worker 隔离与原有 80 ms 让路预算保留；默认门禁使用真实 SoftwareOnly apphost 和实际完整显示器；focused-18 两组各 31 样本及恢复检查通过，暖呈现 P95 为 130.0457 / 186.2725 ms；此前 apphost03 为 132.8885 / 189.6536 ms，focused-15 默认宿主为 121.8833 / 194.3783 ms；仍保留 full02 的 248.5 ms、full03 的 223.2642 ms 失败 | Default 宿主性能问题已修、GPU Map 的硬实时上限、冷启动/每次都 ≤200 ms、以验证器开销变化证明产品提速或所有硬件性能 |

独立指针平面的真实硬件采集、混合 DPI、多 GPU、负坐标多屏、实际旋转显示器、Windows 10、HDR/RDP/桌面切换等仍需匹配环境验证。当前几何与合成单测证明输入规则和像素算法，不能替代这些硬件矩阵。后续针对历史窗口首帧问题应保留第一原生帧、开关读回、QPC、指针状态和环境信息，以复现条件及可证实改进为依据，不凭重复通过或猜测性初始化宣称修复。

## 8. 首帧光标的最终技术判断与继续修复的前提

2026-11-11 后续决定：用户确认暂无额外稳定复现步骤或第二台机器证据，并明确要求“保留问题记录”。因此本轮按已知限制交付，保留全部反例和下述后续条件；这不是缺陷已经修复或录制门禁通过的声明。

在“不丢第一原生帧、不固定等待、不用静态光标替代系统动画、不把窗口录制改成桌面裁剪”的约束下，本轮没有找到尚未尝试且有证据保证正确的产品补丁。这不是“Windows 永远无法实现”的结论，也不能直接把责任归给驱动；现有信息不足以证明一个新的通用修复。

关键缺失是**该帧 QPC 时刻真实已呈现的光标像素/动画相位，以及它是否已包含在捕获图像中**。本机 DXGI 嵌入分支的成功帧和缺失帧都可能是 `LastMouseUpdateTime=0`、独立指针不可见、形状长度 0；先前直接查询形状也得到成功但长度 0。单靠这些字段无法给任意真实桌面判定“光标已完整录入”。WGC 的 `IsCursorCaptureEnabled=true` 表达采集选项，并不提供独立指针图层或首帧光标完成标志；`ConfigurationIteration` 的公开说明也没有给出这种屏障。[DXGI 帧元数据](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)、[桌面与独立指针两种分支](https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api)、[WGC 光标选项](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.iscursorcaptureenabled?view=winrt-26100)、[ConfigurationIteration](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.configurationiteration?view=winrt-28000)

尚未引入的“常驻预热采集”只能改变启动状态，无法证明每次首帧的动态光标正确，还会增加后台采集及资源生命周期；两条采集管线拼接则缺少相同 QPC 的形状、背景和遮挡同步保证，可能出现重影、错误动画相位或把遮挡窗内容带入目标窗口。它们不是现阶段可证实的修复。`DrawIconEx` 接受调用者指定的动画帧序号，不能据此得到当前系统相位；不能用自行计时播放来冒充同一时刻的原生光标。[DrawIconEx](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-drawiconex)

继续推进需要以下具体新证据，而不是相同矩阵的无假设重复：

1. **绑定失败运行的环境记录。** 完整 Windows build/UBR 与更新号、GPU adapter/LUID 与驱动版本、显示输出及 DPI/HDR、会话是否远程、光标方案和前序 WGC/DXGI 生命周期。事后读取当前机器信息不能回填历史失败时的环境；系统或驱动升级也必须保留前后版本及对照结果，不能预先声称升级必然解决。
2. **不预热目标的首帧参照。** 在失败帧对应时间证明自有夹具的光标已经实际呈现，区分“系统还没画”与“捕获漏画”。现有 WGC/DXGI 观察器会预热图形状态，且自身也属于受调查的捕获路径；GetCursorInfo 只证明 Win32 状态。需要可同步到该时间段的独立显示输出证据，或 OS/GPU 提供的指针图层/合成追踪与可用时间语义，不能把一个句柄读回当作像素参照。
3. **可检验的修复依据。** 能稳定触发的最小原生复现，或 Microsoft/GPU 厂商确认的具体接口顺序、系统/驱动修复；据此只改变一个变量，保留首帧及后续帧，验证动画、静态、遮挡与 on/off。若未来提供可靠的独立形状与时间同步，才可重新评估窗口 WGC 关闭光标后叠加该原生指针平面的路线。

当前可交付的缓解仍是：保留原生首帧及时间戳，保留已确认 PNG 和恢复能力；区域采集不可用/丢失时明确错误，不静默换回旧路径；不需要光标时可由用户关闭该选项。需要光标的录像应检查实际首帧与播放效果；重录或预览通过只能证明该次结果，不能保证下一次。现有脱敏诊断包不含截图；光标专项的像素证据仅使用自有图案、显式开启的有界诊断，不自动保存用户屏幕来填补证据缺口。后续完整回归即使通过，也不覆盖本文已经登记的原生反例。
