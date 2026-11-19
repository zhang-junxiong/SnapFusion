# ADR-0075：录制让路与截图画面稳定等待重叠

- 状态：已实现；让路/编码专项15例及退出/延时相关22例通过，完整910 PASS+1 SKIP，RC59实包484项、正常入口14项及包内专项16例通过；同口径包内按钮受阻场景DwmFlush返回P95由433.2737降至184.0155ms。
- 关联：CAP-001/006、NFR-004、06文档的热启动覆盖层P95≤200ms研发目标；M8-CAP-LATENCY-001。

RC58在重载GIF期间直接选区到编辑耗时374.2/420.2ms。工作台先等待录制暂停（最多250ms），然后才等待80ms让已隐藏窗口从桌面画面消失。新的2560×1440实际录制/队列阻塞测量确认串行累计：固定RC58组件实际按钮路径的采集前P95为369.1ms，覆盖层ContentRendered为430.9ms，随后DwmFlush返回为433.3ms。

即时截图调用RecordingWindow.SuspendForCoreCaptureAsync时传入80ms暂停预算。录制控制窗先同步隐藏，再发起暂停；工作台随即启动80ms画面稳定等待，让两段等待重叠。仍然等到暂停成功或客户端发布WORKER_INTERRUPTED、以及稳定等待结束，才读屏；不会把尚未确认让路的后台编码直接留着继续抢占。普通暂停按钮及不指定预算的原调用仍使用250ms。超时结束的是自有worker，确认PNG通过原恢复机制保留；未提交导出依ADR-0074回收。更短核心期限可能更早中断不能及时协作的编码，不承诺保存未完成导出的编码进度。

延时截图继续先暂停录制；倒计时窗口关闭后重新等待80ms，避免倒计时残影。取消/退出仍在采集前检查令牌；新退出测试在通信队列被占用且暂停尚未结束时退出，保证不进入采集、不创建覆盖层、不恢复已关闭窗口，确认帧保留。

所有调整位于App调度层，录制编码器/确认日志/资源上限不变，没有新依赖或用户设置。80ms不是操作系统硬实时保证，调度抖动仍计入实际测量。

## 测量口径与官方依据

测试使用自有全屏窗口、真实WGC worker和GDI采集；实际按钮触发，1个冷样本加30个热样本，记录进入采集、采集结束、ContentRendered和DwmFlush返回。后者等待调用应用已排队的DirectX更新，但并不刷新整个会话，见[微软DwmFlush文档](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)。不把本机按钮自动化称为物理热键/所有设备验收。

最初纯色检查在(0,0)看到BGRA=15,176,246,255，未进入有效延迟采样。WGC的彩色边框用于提示正在采集；关闭它需要用户许可，见[微软IsBorderRequired文档](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.isborderrequired?view=winrt-26100)。本轮不改边框策略；测试保留全分辨率采集，只对去除8像素外缘后的全部内区检查像素，不宣称验证边框移除。另纠正测试逐像素构造断言字符串的开销和呈现事件订阅时序，再取有效基线。失败日志不删除，性能目标不放宽。

原直接方法调用基线与新实际按钮入口分开记录；同口径实包组件对照、构建和回归结果见[报告](../reports/M8-CorePriorityLatency-2026-11-07.md)。

## RC86 补充校验口径

RC86 保持上述 1 冷/30 热、ContentRendered 后 ApplicationIdle 与首次 DwmFlush 返回的 ≤200ms 门槛。隐藏窗口准备不触发 ContentRendered；只有绑定真实截图且 HWND 可见、物理尺寸匹配才接受事件。新增独立桌面扫描行读回核对 8 个分散像素，整行必须匹配实际提交的首帧或后续悬停帧，不能逐点混合两种状态。该核验包含读取与重试，另记 PixelVerificationCompletedMs 和完整 PresentationHistory；不把它当作原来的 DwmFlush 耗时，也不宣称物理扫描输出在 200ms 内完成。prepared-14 中阻塞场景核验端点超过 200ms，证据保留。
