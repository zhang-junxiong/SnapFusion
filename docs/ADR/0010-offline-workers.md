# ADR-0010：离线OCR与二维码的独立进程边界

- 日期：2026-11-07
- 状态：M4统一构建与故障回归通过；Beta2包待验，完整FR/硬件验收仍保留
- 关联：OCR-001/002、AUX-001、NFR-004/005、T15/T16、ADR-0004
- 基线：M3 `82c6ae4`；本决策不把独立PoC当产品验收

## 选择

OCR采用`Sdcb.SimdPaddleOCR 2.0.0`、`ModelProvider 1.0.0`、`Models.ChineseV6Tiny 1.0.0`与`Models.TextLineOrientation 1.0.0`。内置PP-OCRv6 tiny检测/识别、文字行方向模型及字典，仅使用CPU，按公开资源API读取并验证固定SHA256；不下载模型、不解压用户图片到磁盘。语言当前只有`zh-Hans+en`中英混合，其他语言明确返回不可用，不能提供空选择或伪识别结果。

Windows.Media.Ocr的官方部署支持边界包含package identity；无身份便携PoC能运行不证明受支持，故不把其作为当前便携包后端。Tesseract前期审计不代表引入。本选择的.NET10依赖图为4个托管包，未选ONNX Runtime、OpenCV、原生Paddle推理或GPU后端；第三方与模型许可证据见[DEPENDENCIES.md](../DEPENDENCIES.md)、`third_party/licenses/ocr/`。

二维码采用`ZXing.Net 0.16.11`通用托管API，限定QR格式；识别结果只作为文本显示/复制，不打开链接。生成使用固定512像素目标、UTF-8和4模块边界，输入1–2000个UTF-8字节；空输入与超限拒绝。BGRA解码使用上游按alpha合成的亮度路径，不能把隐藏透明RGB当可见内容。

## App与worker契约

App仅引用`SnapFusion.Worker.Protocol`并启动`worker/SnapFusion.Worker.exe`。对Worker项目的构建引用设置`ReferenceOutputAssembly=false`；App不直接调用OCR引擎。每请求一个子进程，处理完成退出，避免模型长期驻留/泄漏累积影响截图与贴图；代价是每次模型初始化延迟，须实测。

stdin/stdout采用8字节小端长度前缀（JSON头长度、BGRA负载长度），随后JSON和原始像素。图像最多16,777,216像素、单边最多16,384，像素负载最多67,108,864 bytes；请求头读取限64KiB，响应头限4MiB，JSON深度16。读取先验证长度及尺寸一致性，再分配图像缓冲区；截断、负长度、未知操作、无图操作夹带图片均拒绝。GenerateQr不携带输入像素。

OCR provider另允许带stride的输入缓冲区最多128MiB，但worker线上统一使用紧密BGRA32，因此实际通道仍为64MiB上限。透明像素先合成白底，私有中间像素在成功/失败/取消后清零。输出最多128行、65,536字符，坐标裁到输入图像边界；上游CTC数值是原始投影值而非校准概率，`Confidence=null`，UI不得显示伪百分比。

输入图片、OCR文本和二维码正文只经内存/标准管道传递，不进入命令行、文件名、临时文件或日志；stdout独占二进制协议，Console文本输出禁用，stderr直接丢弃。worker捕获错误只返回固定错误码；App继续使用脱敏日志。这里约束应用主动持久化，不宣称控制操作系统分页或外部转储工具。

## 资源与退出

`WorkerClient`通过全App静态gate限制同时一个请求，`WaitAsync(0)`在忙时立即拒绝；不排队持有额外图像。默认30秒执行超时，构造参数上限2分钟仅供明确配置/测试。父进程取消、生命周期Dispose或超时触发整棵子进程终止。Windows Job设置KILL_ON_JOB_CLOSE、最多1个进程、单进程768MiB提交内存限制；进程优先级BelowNormal。关联Job或降低优先级失败则终止本请求，不回退到不受限处理。标准错误管道持续排空，正常响应后仍等待子进程退出，finally再次清理。

Job是资源/生命周期隔离，不是安全沙箱或文件/网络权限限制；不能据此声称已防住恶意代码访问本机。公开依据：[Windows Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)。截图/贴图进程不载入推理引擎，不需要等待worker完成才能继续操作；实际App探针已证明强杀worker后自有窗口截图与贴图继续可用，长期并发压力仍待验。

初版只读审查发现Semaphore等待队列会保留N份输入像素且各请求超时在获得gate后才开始。主代理已改为全App静态gate加零等待忙拒绝，覆盖多个工具窗口/多个client的入口；不能只把单个子进程768MiB当作主进程内存边界。双client忙拒绝及取消/超时的真实回归已PASS。

## 验证门禁

- 精确包/模型许可、哈希、实际还原图与最终发布声明逐项核对；独立PoC不能替代产品包。
- 合成中英图真实识别、空白、坏像素、缺失/损坏模型、缺语言；不可把置信null当识别失败或任意设为100%。
- 自建二维码中文/URL/`javascript:`文本回读；绝不执行文本，透明图与空白返回真实结果。
- 协议负长度/超额/截断/未知操作、worker崩溃、永久阻塞/超时、用户取消、父进程退出、输入队列积压；前后检查进程/句柄以及核心截图/贴图继续响应。
- 断网运行、临时目录/日志/命令行检查、包内无系统SDK依赖；真实运行记录时间、样本、内存与机器，不推测性能达标。

实际证据：全量构建0警告/0错误、Unit98 PASS、Integration126 PASS+1 SKIP（剪贴板环境），其中OCR12、Worker7、离线工具UI6项通过；实际App探针14项PASS。Beta2包仍待验，以上未覆盖的压力/断网/硬件门禁继续保留，详见[M4报告](../reports/M4-2026-11-07.md)。前置PoC错误假设原始得分是概率而exit1的档案也保留，不改写首次结果。
