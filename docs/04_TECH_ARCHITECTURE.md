# 技术架构与实现策略
## 1. 方案
Windows 10/11 x64，.NET 10 WPF。Win32 P/Invoke 处理全局热键、窗口枚举、DPI、剪贴板/窗口样式。截图 MVP 可用 GDI BitBlt 作为基线，受保护窗口/硬件加速等场景按需引入 Windows Graphics Capture；录屏优先 Windows Graphics Capture + Media Foundation，必要时引入经许可证评估的 FFmpeg。不得将 API 名称当作兼容性保证，必须做 PoC。

## 2. 解决方案分层
SnapFusion.App (WPF shell/tray/settings)
SnapFusion.Core (domain, interfaces, commands, state machines)
SnapFusion.Capture.Windows (display geometry, window detect, capture providers)
SnapFusion.Editor (annotations, render, undo/redo)
SnapFusion.Pin.Windows (pin windows, hit testing, topmost)
SnapFusion.Ocr (provider interface, Windows OCR or offline engine)
SnapFusion.ScrollCapture (scroll control, alignment, stitching)
SnapFusion.Recorder (capture/encode/export)
SnapFusion.History (SQLite metadata + image storage)
SnapFusion.Compare (registration/diff)
SnapFusion.Infrastructure (config, logging, DI, migrations)
SnapFusion.Tests.Unit / Integration / UI / Benchmarks。

## 3. 接口与边界
ICaptureProvider.CaptureAsync(CaptureRequest, CancellationToken) -> CaptureResult；
IWindowLocator.FindCandidates(Point physicalPixel)；
IAnnotationDocument.Apply(Command) / Undo / Redo；
IPinManager.Create(PinSource) / Close / SetMode；
IOcrProvider.RecognizeAsync(Image, Languages, ct)；
IRecorder.Start/Pause/Stop；
IHistoryRepository.Save/Search/Delete；
IImageDiff.Compare(A,B,Options)。
接口实现必须可替换；高级模块异常不可影响主进程基本截图；使用异步任务与取消令牌。

## 4. 关键设计约束
- 进程启动尽早设置 PerMonitorV2 DPI；统一使用物理像素坐标，UI 边界转换集中在 DisplayGeometryService。
- 多屏虚拟桌面可能含负坐标；不要混用 WPF DIP 和 Win32 像素。
- WPF 贴图与截图覆盖层要分别验证 WS_EX_NOACTIVATE / layered / hit testing 的交互；不要盲目设置透明样式。
- 原始截图与标注数据分开存储；最终导出时渲染合成，支持无损撤销。
- 缓存图片需要容量上限与及时释放；历史原图写入采用临时文件+原子重命名，索引失败可重建。
- OCR/视频编码/拼接在后台线程；UI 只做状态同步；日志不记录图片或识别内容。

## 5. ADR 模板
背景、选项、证据、决策、权衡、回滚方案、日期、负责人。未验证事项写“待 PoC”，不可伪装为已确定。
