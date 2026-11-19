# ADR-0080：窗口可见框、隐形调整边框与 DWM 阴影边界

- 日期：2026-11-08
- 状态：2026-11-11 已实现显式四边外扩并通过本机定向验证；下文 G02 未实现结论保留为历史，完整 CAP-004 环境矩阵仍未关闭
- 关联：CAP-004、NFR-003、T02/T04；沿用[ADR-0079](0079-filter-occluded-child-window-candidates.md)

## 2026-11-11 实现与验证更新

CAP-004 的“窗口阴影边缘可配置”已补为明确的手动边缘设置：截图设置页提供左、上、右、下各 **0–512 物理像素**，默认均为 0，“不外扩”清零；配置独立校验并持久化。它在原有可见框或系统调整边框外保留当前冻结图像中的真实阴影与周围内容，不生成透明阴影、不声称自动定位完整阴影，也不补绘被遮挡画面。

`WindowCaptureMargins.ApplyTo` 仅扩展顶层窗口的输出矩形，使用 long 中间值后夹到已有冻结源。候选命中、子窗口裁剪、Tab 排序继续使用基础矩形；悬停预览、窗口选择、Tab 后范围与确认输出共用扩边结果。子窗口、自由拖选、滚动和录制区域不应用此设置。没有新增原生截图或扩大冻结源，没有提高 128 MiB 限额，默认 0 保持原范围。截图选区返回到快捷编辑时同样使用已经预览的扩边范围。

这条方案采用现有公开窗口几何与桌面 GDI 冻结像素，不依赖不存在的阴影检测承诺。最新公开 `DWMWA_VISIBLE_FRAME_BORDER_THICKNESS` 查询的是边框宽度；`DWMWA_BORDER_MARGINS` 是设置向内边框并裁剪内容，且限新 Windows 11，不是查询外部阴影包围盒。[官方属性说明](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)

本轮 `artifacts/remediation-20261111/focused-16/focused-16.trx` 的 `WindowShadowSettingsTests` 一例与 `WindowShadowSelectionTests` 三例均 PASS。验证包括四边输入/纠错/重置、基础候选不变、Tab 顶层扩边与子窗不扩、自有跨进程标准/无边框/工具窗的实际 GDI 冻结像素。冻结后隐藏源窗，再用真实 overlay HWND 的 Enter 确认，输出逐字节等于原冻结裁图；预览实际渲染的边缘像素也精确匹配。测试仅注入候选/光标模型，不把它冒充人工鼠标输入。

证据保存在 `artifacts/remediation-20261111/window-shadow-16/20261111-204530-configured-window-shadow-a087f560/`（不包含调整边框）与 `20261111-204532-configured-window-shadow-c9151a6a/`（包含调整边框）。两目录各含三类窗口的 frozen/preview/output PNG 与 JSON。四边设置为 31/23/47/79；可见框模式在标准/工具窗外保留的非背景像素计数为 68,877 / 19,484，无边框窗为 0；这些是本机实际像素观察，不是通用阴影分类器或最大阴影边界保证。

以下“尚未实现”的表述描述 2026-11-08 送验状态，不再代表当前配置功能。第三方应用、复杂透明/非矩形窗口、多屏混合 DPI、实际物理输入及 Windows 10 等完整矩阵仍需相应证据；本次定向通过不自动关闭整个 CAP-004。

## 问题

CAP-004 要求“鼠标悬停识别窗口/子窗口边界，Tab 切换候选；窗口阴影边缘可配置”。现有实现有两个边界来源：

- 默认：`DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS=9)` 返回 DWM 可见框；失败时退回 `GetWindowRect`。
- 设置“窗口选择包含系统调整边框”时：直接使用 `GetWindowRect`。

两者都不等于屏幕合成后的真实阴影范围。G02 需要先在自有窗口上实测差距，再决定实现或记录限制。

## 实测

环境：Windows 11 Pro 25H2 build 26200，单屏 2560×1440、100%、PerMonitorV2；自有独立进程原生窗口，纯色背景，GDI 采集，DwmFlush 后等待 350ms。证据：`artifacts/handoff/G02/20261108-145014-g02-suite/20261108-145024-window-frames-00015696/window-frames.json` 及同目录 `frame-*.png`。

| 窗口 | GetWindowRect | DWM 可见框 | 隐形调整边框（左/上/右/下） | 可见框外阴影最大范围（左/上/右/下） |
|---|---|---|---|---|
| 标准 `WS_OVERLAPPEDWINDOW` | 420×300 @ (120,100) | 406×293 @ (127,100) | 7 / 0 / 7 / 7 px | 36 / 12 / 36 / 69 px（最大通道差 6–21） |
| 无边框 `WS_POPUP` | 400×280 @ (760,100) | 与窗口矩形相同 | 0 / 0 / 0 / 0 | 未检测到（最大通道差 0） |
| 工具窗 `WS_EX_TOOLWINDOW` | 380×260 @ (120,620) | 366×253 @ (127,620) | 7 / 0 / 7 / 7 px | 8 / 1 / 8 / 16 px（最大通道差 1–10） |

对三个窗口分别调用 `Win32WindowLocator.FindCandidates`：

- 默认返回的候选边界与 DWM 可见框逐值相等；
- `includeInvisibleBorders: true` 返回的候选边界与 `GetWindowRect` 逐值相等。

## 结论

1. DWM 阴影是合成效果，位于 `DWMWA_EXTENDED_FRAME_BOUNDS` 之外，也位于 `GetWindowRect` 之外；标准窗实测差 12–69px，且随窗口样式、主题、DPI、系统阴影设置变化。无边框窗口在本机没有可见阴影，工具窗阴影很弱（1–16px）。
2. 本次查阅的 DwmGetWindowAttribute / GetWindowRect 文档没有给出真实阴影像素包围盒接口；这不构成“所有公开 API 都无法实现”的证明。用固定常数扩张可见框会在不同样式/DPI/系统设置下产生错误候选，不能作为产品默认。
3. 保留现有两个选项的语义：默认使用 DWM 可见框（不包含隐形调整边框和阴影）；启用“包含系统调整边框”时使用 `GetWindowRect`（包含隐形调整边框，但仍不包含阴影）。
4. CAP-004 的“窗口阴影边缘可配置”尚未完整实现。需求保留、不删除；当前交付是**已知实现缺口**。后续需验证可配置边界/启发式及降级方案；常规实现无需新增产品授权，只有降低或改变需求才需用户决定。完整 CAP-004 与 G11 发布门禁继续阻断，不能因阶段继续而豁免。
5. 该限制同时说明：窗口候选只做矩形命中，不等于逐像素遮挡或阴影证明；透明/非矩形窗口仍按矩形语义处理。

### 透明分层窗口实验（2026-11-08，送验基线历史，已由 ADR-0082 修复全局 alpha=0 顶层特例）

自有顶层 `WS_EX_LAYERED` 窗口设置 `LWA_ALPHA=0`（完全透明），覆盖在同位置可见的纯色兄弟窗口上方；证据 `artifacts/handoff/G02/20261108-152140-g02-transparent3/20261108-152142-transparent-candidate-cdee0866/transparent-candidate.json`。

- `WindowFromPoint` 在重叠点返回下方可见窗口（完全透明窗口被跳过）；
- `Win32WindowLocator.FindCandidates` 在同一点只返回完全透明的上层窗口，未返回下方可见窗口。

这证明当前候选过滤使用**矩形 Z 序前景分支**，不是逐像素 alpha/遮挡命中；与 G01 的“仅矩形命中 ≠ 逐像素遮挡证明”一致。本次只测试顶层分层窗口的一个点；子窗口 `WS_EX_LAYERED` 创建未成功，`SetWindowRgn` 非矩形、部分 alpha 和第三方应用未执行，不能外推到所有透明/非矩形形态。

## 公开依据

- [DwmGetWindowAttribute](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmgetwindowattribute) 与 [DWMWINDOWATTRIBUTE](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)：`DWMWA_EXTENDED_FRAME_BOUNDS` 是 DWM 计算的窗口矩形，不是阴影包围盒。
- [GetWindowRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect)：返回窗口矩形；DWM 应用中可能包含不可见调整边框。

## 验证口径与限制

- 仅本机 Windows 11、单屏 100%、自有原生夹具；不是 PixPin/Snipaste 或第三方应用，也不是多屏/混合 DPI/4K/HDR/Win10 实测。
- 阴影测量使用纯色自有背景与 GDI 采集，按通道差 ≥1/≥6 记录范围；系统关闭阴影或远程桌面时可能为 0，不能据此断言所有环境。
- 本 ADR 的初次送验未改变候选逻辑；验收人随后按 ADR-0082 修复全局 alpha=0 顶层窗口。未实现阴影边缘配置、逐像素 alpha 或非矩形命中。
