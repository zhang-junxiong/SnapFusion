# ADR-0013：独立录制进程、系统编码器与可恢复帧日志

- 日期：2026-11-07
- 状态：采纳；M6/Beta4 可运行切片已交付，完整环境验收缺口保留
- 关联：REC-001/002、T19/T20、NFR-004/005、ADR-0004/0012

## 决策

录制使用独立 `SnapFusion.Recording.Worker`，主程序只发送有界控制消息并显示状态及小型真实预览。WGC 采集、PNG 暂存、GIF/MP4 编码均在该进程内。主线程为单个 MTA actor，拥有所有采集和编码 COM 对象；读取命令的异步任务只写入容量 8 的命令队列。WGC 帧池为 2 帧，没有无限托管帧队列，来不及采样时保留实际活动时刻并计数，不把时间压短。

沿用高级任务入口互斥；只有录制或编码时占用，列表和录制已停止时释放。子进程使用 BelowNormal、768 MiB Job 限额、进程数 1、父进程关闭 Job 时终止。核心截图要求暂停屏障，最多等待 250 ms；超时终止该录制进程，确认帧可恢复。窗口恢复显示不自动恢复录制。OCR/长截图与录制不共享引擎进程。

WGC 使用公开 WinRT/D3D11 ABI 的最小手写声明；不增加 SharpDX、Windows SDK .NET projection 或 C#/WinRT 运行时包，不复制 SDK 头文件。支持条件为 Windows 10 build 19041+；本机仅验证 Windows 11。窗口录制使用 CreateForWindow，区域录制对单显示器 CreateForMonitor 的帧进行裁剪，原始显示器缓冲随即清零，选区外像素不暂存。跨屏区域暂明确拒绝。目标关闭、最小化、尺寸变化或显示器布局失效会停止并保留有效帧。

## 编码与时间

- PNG 使用系统 WIC，无 WPF 或第三方图像依赖。所有原图为至多 16,777,216 像素/64 MiB；PNG 头、CRC、解压与尺寸均有预算。
- GIF 使用系统 WIC NoCache 流式编码、自定义固定 RGB332 全局调色板，白底 alpha 合成，属于有损 256 色量化。以累计活动时长换算厘秒，避免逐帧取整漂移；最后不足 10 ms 的帧至少显示 10 ms。可取消，输出流严格限额。
- MP4 使用系统 Media Foundation 软件 H.264 encoder 与 MPEG-4 sink。直接提供 BT.601 limited-range NV12，并禁用隐式转换器；RGB32 自动转换的实测会把 6 个不规则输入帧扩为 11 个固定帧率输出，已保留失败证据。NV12 修复后，原有 13 项实际解码测试通过，未放宽原定颜色与帧数断言。
- 编码器的输入时间单位是 100 ns，MP4 文件仍会按实际 `mdhd` timescale 量化。真实捕获测试解析该刻度，并检查每帧时间误差不超过一个刻度、总长不超过两个；本机文件刻度为 0.1 ms。不能声称文件时间戳拥有 100 ns 精度。

## 本地恢复与清理

仅用户点击开始后创建 GUID 作业目录；逐帧先原子发布 PNG，再原子替换确认清单。帧连续编号、SHA256、PNG 结构与尺寸校验构成恢复边界，孤儿/临时帧不冒充已确认帧。暂停时间由单调活动时钟排除；中断时末帧时长按标称帧率估计并显示警告。

作业归属标记绑定规范根目录与 GUID，拒绝重解析点/目录逃逸；writer 和恢复 reader 使用独占 lease，防止边编码边删除。取消编码保留确认帧；主动删除仅删除所选自有作业。关闭窗口先停止录制、关闭编码并退出 worker，保留可恢复数据。另存为在目标目录创建新临时文件，完成后原子发布；不依赖改扩展名伪造格式。

预算：每次最长 10 分钟/18,000 帧；最多 50 个列出的恢复作业；现有已确认 PNG 总量占用 2 GiB 预算，新作业仅使用剩余额度；每个导出上限 512 MiB。清单、导出文件、崩溃孤儿帧为额外占用，因此**不等同整个目录精确不超过 2 GiB**。当前 UI 提示该区别。恢复清单校验在可取消后台任务中进行，编码仍回到拥有 COM 的 MTA actor。

## 实测问题与边界

自建 WPF 窗口最初 WGC PoC 通过，后续硬件绘制复测出现透明黑帧。去掉 Job、同进程/跨进程和注册 FrameArrived 均未解决；窗口未被 cloaked，display affinity 为 0。仅将自建测试窗口设置为软件绘制后，GDI 读到正确颜色、WGC 原始 BGRA 和后续 PNG/GIF 均正确。生产采集器和用户应用设置没有改动；硬件绘制应用兼容性仍需实测，不能由这一夹具外推。

录制不读取目标标题、私有内存或应用文档，不注入、不提权、不绕过受保护画面。预览只在本机管道和内存中传输，不写诊断日志。没有安装/调用 REA，没有分析商业软件。

后续真实生产控制窗屏幕采样同样出现白屏，因此主程序采用进程本地软件绘制，决策与代价见 [ADR-0014](0014-reliable-owned-ui-rendering.md)；这取代上文“生产界面未改”的早期调查状态，用户应用和原生 WGC 仍不变。

1080p 负载剖析后，等尺寸裁剪使用逐行独立复制，不执行双线性插值；WGC 两帧只处理最新帧；目标帧时序按活动时钟的固定槽位计算，错过槽位计数。未缩放与真正缩放都保留像素边界检查。

系统软件 H.264 在 32 逻辑核机器默认配置下启动私有内存接近 768 MiB Job 限制。现通过公开 `SetInputMediaType` 编码参数限制为 2 个编码线程，并恢复默认输入背压；同一 457 帧样片的峰值私有内存从 742,342,656 降至 245,874,688 bytes，导出成功。保持 Job 限额不提高。输入/输出显式标明 BT.601、16–235，与手动 NV12 转换一致。

损坏清单与上次删除中断的作业仍可在列表中明确删除，但禁止恢复编码，避免无法清理的隐形暂存。恢复数据仍只包含已确认连续帧，不信任额外 PNG。

## 依赖依据与证据

系统 WGC/WIC/Media Foundation DLL 不随包分发；没有新增第三方包。已先查 Microsoft SDK 开发许可和公开示例 MIT 许可，但未将 SDK projection 引入产品，不能把 Windows SDK NuGet 许可误称 MIT。系统 H.264 使用条件不等同自行分发编码器的许可结论，M8 发布审计继续保留。

- [Microsoft CreateForWindow](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow)
- [CreateFreeThreaded](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.direct3d11captureframepool.createfreethreaded)
- [WIC 元数据查询](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-native-image-format-metadata-queries)
- [H.264 编码器](https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder)、[NV12/YUV 格式](https://learn.microsoft.com/en-us/windows/win32/medfound/recommended-8-bit-yuv-formats-for-video-rendering)、[禁止隐式转换](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-readwrite-disable-converters)
- [编码线程数](https://learn.microsoft.com/en-us/windows/win32/medfound/codecapi-avencnumworkerthreads)、[编码参数](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsinkwriter-setinputmediatype)、[默认输入背压](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-sink-writer-disable-throttling)、[颜色矩阵](https://learn.microsoft.com/en-us/windows/win32/api/mfobjects/ne-mfobjects-mfvideotransfermatrix)、[标称范围](https://learn.microsoft.com/en-us/windows/win32/api/mfobjects/ne-mfobjects-mfnominalrange)
- [M6 阶段报告](../reports/M6-2026-11-07.md)，其中保留失败及修复后结果，不把定向测试等同完整发布验收。

## 后续决策

RC54由[ADR-0070](0070-adaptive-frame-palettes-for-gif.md)替代本文固定RGB332调色板选择，改用逐帧精确/自适应调色板；本文其他隔离、恢复和预算约束继续适用。
