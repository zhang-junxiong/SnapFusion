# ADR-0012：有界滚动截图、严格接缝与会话进程隔离

- 日期：2026-11-07
- 负责人：主工程代理、滚动采集/拼接实现代理
- 状态：采纳；M5 源码垂直切片、本机自动回归与 Beta3 便携包验证通过，M5 已交付；完整浏览器/硬件验收仍待
- 关联：SCR-001/002、T17/T18、NFR-004/005；[ADR-0004](0004-advanced-worker-isolation.md)、[ADR-0010](0010-offline-workers.md)
- 需求基线：`02_FUNCTIONAL_REQUIREMENTS.md`、`03_UX_INTERACTION.md`、`04_TECH_ARCHITECTURE.md`、`06_NONFUNCTIONAL_SECURITY.md`、`07_TEST_ACCEPTANCE.md`、`tasks/M5.md`

## 背景与选择

长截图必须由真实目标区域、滚动、重叠检查、拼接预览和输出组成。动态网页、固定导航栏、重复纹理及目标变化可能产生看似合理但缺行或重复的结果。单纯串接帧或凭最佳分数强行接受接缝不能满足要求；自动滚轮消息送达也不证明发生了滚动。

候选包括全局模拟输入、定向滚轮消息、UI Automation ScrollPattern 和手动滚动。首版选择定向消息与手动采集两条路径，不引入额外图像库；UI Automation 及其他输入适配器留待独立 PoC。首版限定纵向平移与经过实测的标准容器，不宣称适配所有网页、管理员窗口或受保护内容。不访问目标标题、文档树、私有内存，不注入目标进程，不提权、不使用 REA、不分析商业软件。

## 目标与原生输入边界

选区覆盖层关闭后，用区域中心的 `WindowFromPoint` 和 `GetAncestor(GA_ROOT)` 记录根 HWND、输入子 HWND、PID、物理像素选区、根窗口矩形、客户区矩形与 DPI。默认拒绝 SnapFusion 自身窗口；仅自建测试/诊断明确允许自身窗口。选区必须完整位于同一目标客户区与当前虚拟桌面范围内。

每次采集前后重新校验窗口存在/可见/非最小化、根和子窗口身份、PID、几何及 DPI。以含四角和中心的 5×5 点阵检查采样点仍属于同一根窗口；出现遮挡或变化即拒绝该帧，后校验失败时清除该帧像素。点阵不是逐像素遮挡证明，不能保证检测到采样点之间的小遮挡或两次检查之间的瞬时窗口变化。控制窗采集时隐藏，默认尽量放在区域外。几何读取和滚动发送在线程本地 PMv2 scope 内执行，作用域不跨 `await`，退出后恢复原线程上下文。

自动滚动仅在用户启动自动流程后，从后台向记录的输入 HWND 发送 `WM_MOUSEWHEEL`：默认 delta=-360，`SendMessageTimeoutW` 使用150ms等待上限、`SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT`，不广播。发送前用公开进程令牌完整性级别检查 UIPI；无权查询或目标权限更高则明确降级手动，不改变安全设置。屏幕坐标按两个有符号16位值编码，负坐标正确，超出[-32768,32767]时拒绝自动操作。没有鼠标移动、强制焦点、点击或 `SendInput` 回退。

返回成功仅代表消息调用完成。无位移由后续图像判断，提示“可能已到底或目标未响应”，不凭相同帧断言滚动到底。取消会阻止下一次发送；已经进入目标窗口过程的调用不能被描述为可撤销。150ms约束调用方等待，不是对目标应用内部工作的终止保证。目标不响应时不能无限重试或继续发送滚动消息。

本机真实兼容性验证区分两种情况：系统 `Msftedit.dll` 的标准 `RICHEDIT50W` 窗口收到定向滚轮后，`EM_GETFIRSTVISIBLELINE` 与实际 GDI 像素均改变，指针和焦点保持原状；非激活 WPF ScrollViewer 的消息调用完成但内容不动，现验证为明确无位移反馈后手动续拼成功，不将其计作自动滚动成功。官方 WPF v10.0.0 的 [HwndMouseInputProvider](https://github.com/dotnet/wpf/blob/v10.0.0/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/InterOp/HwndMouseInputProvider.cs) 对滚轮只报告轮转输入，不附加位置移动；[MouseDevice](https://github.com/dotnet/wpf/blob/v10.0.0/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/Input/MouseDevice.cs) 依活动输入源和鼠标命中元素路由。由这些源码和实测可知：消息中的坐标不能保证轮事件到达指定 ScrollViewer。保留手动回退，不通过强制激活、指针移动或测试窗口自定义处理轮消息来掩盖限制。

真实界面探针曾发现自家控制窗阴影/隐藏过渡污染选区。现仅对控制窗自身 HWND 使用 `DWMWA_TRANSITIONS_FORCEDISABLED`，并在可行时与选区保持32DIP间隔；无安全位置时仍隐藏后采集。修复后的实际窗口按钮→GDI→worker→完成输出逐像素检查已通过。该属性只关闭本窗口 DWM 过渡，不修改系统设置或其他窗口；它不是通用遮挡检测替代品。[官方属性说明](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)

官方依据：[WindowFromPoint](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-windowfrompoint)、[ClientToScreen 的设备坐标](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-clienttoscreen)、[WM_MOUSEWHEEL 的120单位和有符号坐标](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-mousewheel)、[SendMessageTimeoutW](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessagetimeoutw)、[消息发送的 UIPI 边界](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessagew)、[公开令牌信息查询](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-gettokeninformation)。替代方案限制见 [SendInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) 与 [UI Automation ScrollPattern](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-implementingscroll)。

## 严格拼接与状态

拼接器在子进程执行。先寻找纵向平移候选，再验证足够范围的真实重叠，区分缺纹理、重复候选、无重叠、反向滚动、水平移动、动态内容、固定头尾变化与资源上限。仅接受质量检查通过的帧；阈值必须以已知长图、重复纹理、动态改变等回归校准并保留错误案例，不能为让样例通过而跳过重叠验证。

固定头尾只在主体发生可信移动且边缘证据一致时处理，保留首次顶部与最终底部。检测不确定或栏高度变化时暂停，用户可以完成现有部分，或重新选择区域/显式指定固定顶部和底部行数后重启。自动检测之外的手工裁边仍须保留足够主体和重叠，不能把无有效内容的参数接受为成功。

纯色边缘不能自动推断成固定导航栏：可能只是正文空白边距，误裁会丢内容。实际探针分别验证纯色栏保守拒绝且保留首帧、显式行数连续三帧输出，以及带纹理固定栏的自动检测；未为纯色样例放宽算法。

一次仅有一项采集/追加/完成操作。普通不匹配结果不破坏子进程中的已接受图像；显示原因并暂停，允许恢复重叠位置后手动重试。暂停和停止不取消正在进行的追加；停止等待追加结束，再请求完整图像返回编辑器，由既有显式复制、保存、贴图流程输出。取消/关闭是明确丢弃操作，终止子进程并释放会话，不自动保存临时截图或写入历史。

核心截图暂停自动循环并隐藏控制窗，以采集代次拒绝过时回调；不等待拼接命令完成，也不会在核心截图结束后自行恢复自动滚动。完成后拒绝覆盖当前编辑时保留完整结果，重试不重复导出 worker；确认回调后再次检查关闭、取消与核心截图暂停，避免模态确认期间重入后交付过时结果。正常退出先关闭长截图窗口并等待其清理，再关闭工作台；Job 关闭兜底不代替正常退出等待。

## 协议、资源与失败恢复

在现有长度前缀 JSON + 紧密 BGRA32 管道上增加有状态 `ScrollBegin → ScrollAppend* → ScrollFinish` 会话；普通 OCR/QR 仍按每请求一个子进程处理。请求/响应逐项确认，禁止并行交换或积压待处理帧。状态 metadata 的尺寸、已接受帧数、头尾/追加行数及预览尺寸必须验证；非法消息、EOF、失败响应或解码错误属于会话致命错误，清理子进程并释放全局许可，不能留下不可用会话占用许可。

输入/输出均不超过16,777,216像素，单边不超过16,384，紧密像素负载不超过64MiB；一次会话最多100个已接受帧。分配/追加前检查上限，达到上限保留已有有效结果并停止扩展。输入暂存、重叠计算、图像增长时的旧/新缓冲及最终导出副本都需要纳入实际峰值测量，不能把最终图大小等同于峰值内存。

每条命令默认30秒超时。OCR、二维码和滚动拼接共享全 App 的单许可 gate，忙时立即返回，避免多个高级任务同时保留大图片或加载引擎。Windows Job 限定一个子进程、768MiB提交内存、关闭 Job 时终止，子进程使用 BelowNormal 优先级；失败不退回无约束运行。Job 是资源和生命周期限制，不是文件/网络权限沙箱。[官方 Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)

父进程采集阶段短暂持有有界帧，会话开始成功后释放首帧；追加完成后只常驻小预览与基本尺寸/状态，完整累计结果留在子进程，显式完成时才返回完整图像。不能在主进程保留所有原始帧，或把全尺寸结果当作小预览。预览上限320×640像素，Begin/Append响应在分配负载前限制为819,200 bytes，并校验宽高；Finish才允许完整64MiB负载。父进程同时验证已接受帧序、累计高度和头尾/追加行数。内存峰值仍待实际测试确认。

**普通接缝失败**：worker仍健康，已接受的完整部分可在用户停止时导出。**worker崩溃、协议失败、超时或硬取消**：完整累计结果只在子进程内，不能保证恢复；父进程最多保留已收到的小预览，原工作台图片继续保留。UI必须说明重新开始的需要，不能把缩略预览称为可恢复完整长图。取消时清空会话预览。截图像素不写磁盘临时文件、不放进命令行或日志；无自动网络请求。

## 已验证事实与剩余门禁

2026-11-07，真实 Windows 11 x64、单屏2560×1440、100%，SDK10.0.403。最终构建0警告/0错误；[Unit.trx](../../artifacts/M5/full-run/Unit.trx) **116 PASS**；[Integration.trx](../../artifacts/M5/full-run/Integration.trx) **163 PASS + 1 SKIP**（77秒）。SKIP为此前已记录的隔离剪贴板环境限制，不折算通过。[实际 App 探针](../../artifacts/M5/full-run/integration-probe/m5-probe.json) **21项全部通过**。真实命令、输出和资源观测见 [M5报告](../reports/M5-2026-11-07.md)。M5 已交付，唯一活动阶段转为 M6。

Beta3 实际解压 EXE 在不依赖 `DOTNET_ROOT` 的条件下依次运行 M5（21项）、M4（14项）、M3（10项）及基础 M0 探针，均 exit0；27份许可证据哈希一致。[包验证记录](../../artifacts/M5/package-validation.json)：111,712,872 bytes，SHA256 `74B7B84CFA530E58468EBDDDD5221E02EBD0F9B943884672C189EF1550AED7BB`。本机便携包验证不替代干净系统或其他平台验收。

- 拼接18项单元回归覆盖逐像素 golden、真实文字页、固定栏、重复纹理、动态区域、反向/横移、资源限制和取消。Driver11项验证自建真实窗口采集、原生 RichEdit 自动滚动、WPF 无位移降级、目标变化/遮挡/取消与坐标边界。
- 持久 worker9项验证三帧精确往返、正常拒绝后完整部分可导出、真实子进程取消/强杀/非法会话命令后的清理与 OCR/QR gate 复用、忙时立即拒绝、预览长度前缀在读取负载前拒绝。协议异常与响应校验错误已纳入致命清理，首帧与闭包中的完整图像不再常驻。
- 界面验证暂停/完成等待追加、取消不交付、核心截图隐藏与过时代次、拒绝覆盖保留结果、确认回调期间关闭/暂停重入、正常退出等待 Dispose barrier；另有真实 worker 按钮流程。App探针验证真正显示的自建页面逐像素输出、固定栏策略、worker强杀后核心 GDI 和贴图可用、取消/关闭后的 gate 复用。
- 保留失败证据：首轮WPF自动消息无运动、探针对纯色固定栏的错误预期、自家控制窗阴影污染，以及 `full-run-first` 中产品提示更新后测试仍匹配旧子串的1项失败。分别改为如实的兼容性/固定栏边界、修复自家窗口过渡/间隔、同步正确提示断言；不删除旧结果或放宽逐像素接缝。

自建 WPF/原生控件不能代替实际浏览器矩阵。Windows 10、混合DPI、多屏负坐标、HDR/RDP、休眠/拔屏、长时压力及真实目标应用仍待按报告步骤验收。当前资源观测不等于所有机器/大图峰值门禁；完整 T17/T18 不因本机自动回归通过而标为全部通过。目标自动滚动不可用时保留手动路径；不能稳定匹配的页面明确暂停，不牵连核心截图与贴图。
