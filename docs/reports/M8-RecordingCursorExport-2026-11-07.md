# M8：最终GIF/MP4中的光标和录制租约诊断

基于`62534b9`，开始工作树干净。上一轮已取得真实帧证据，本轮补齐最终编码与保存。Windows 11、单屏100%缩放；不使用REA、逆向、全局输入或新增依赖。产品代码与RC53固定包保持不变。

## 需求→代码→测试

REC-001/002 → RecordingWindow编码/SaveExport、RecordingEngine、BgraGifWriter、Mp4RecordingWriter → RecordingCursorTests调用新增RecordingCursorExportTests辅助验证。窗口/区域各三次关闭→开启→关闭录制，每次导出GIF与MP4，共12个实际文件。

APP-002、NFR-004、REC-002 → 测试失败观测 → RecordingLeaseDiagnostics、CoreCapturePauseTimeout的原始异常日志、TestDirectory失败清理日志；决策见[ADR-0069](../ADR/0069-read-only-recording-lease-diagnostics.md)。诊断不进入产品。

## 导出验证方法与首轮结果

从真实RecordingWindow点击导出按钮，等待实际worker完成；调用产品SaveExport把文件保存至暂存目录之外，确认复制前后SHA256一致。GIF由WPF实际解码，MP4由独立测试Media Foundation SourceReader解码，不读取编码器内部结果作为验证。每个文件核对320×200、全部帧数、GIF累计时长（误差≤10ms）、MP4逐帧时间戳/容器时长（误差由轨道时间刻度限定）。每次导出后原PNG与manifest哈希不变，无编码临时文件残留。

每个解码帧对照其原始PNG：排除8像素捕获外边缘，RGB平均误差阈值为GIF≤16、MP4≤8；显著对比像素必须位于原指针附近，关闭时不得出现；原图高对比光标像素至少90%仍须在对应位置形成明显对比。此比例不代表所有颜色无损保留。断言阈值在首次执行前设定，未因失败放宽。

首轮两例2 PASS、13秒。12个文件均实际解码：GIF最大平均RGB误差10.0053、MP4最大1.3333；开启时GIF高对比源像素保留比例1.0000、MP4最低0.9961。关闭时无明显指针对比残留。证据目录recording-cursor-exports-first包含PNG原帧和实际GIF/MP4。

![开启光标的真实GIF](../../artifacts/M8/recording-cursor-exports-first/region-phase-1.gif)

[开启光标的真实MP4](../../artifacts/M8/recording-cursor-exports-first/region-phase-1.mp4)。已查看GIF样图；MP4验证为实际解码，不冒充人工播放器播放或真实物理输入。

## 回归失败和诊断

构建0警告/0错误、1.48秒；单测192 PASS、4秒。首次相关回归17 PASS/2 FAIL、40秒（recording-cursor-exports-related.log/TRX）；本轮两个光标测试仍通过。

- RecoveryLeaseContention的GIF测试在观察到Failed状态后立即刷新，碰到状态轮询仍在执行、按钮禁用；同类测试时序问题。现在等待既有PendingOperation结束后点击，不更改产品控件策略。
- CoreCapturePauseTimeout测试目录清理再次报.lease共享冲突。检查时没有存活的录制worker，失败自有临时目录剩余.lease；这是事后状态，不能确定失败瞬间的持有者，原始异常也可能被清理异常覆盖。保留该失败，不宣布已修复。

新增只读Restart Manager诊断与原始异常记录，未增加重试或睡眠。自有锁查询、GIF/MP4占用重试与核心让路四例定向4 PASS、4秒（recording-lease-diagnostics.log/TRX）。最终相关回归20 PASS、40秒（recording-cursor-exports-final.log/TRX），无跳过或失败；不能覆盖首轮17 PASS/2 FAIL。最终全解决方案构建0警告/0错误、1.42秒（recording-cursor-exports-final-build.log）。此前一次区域背景像素异常仍开放，与租约冲突分开记录。

## 实际命令

首次导出专项在独立PowerShell中运行：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/recording-cursor-exports-first'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording --logger 'trx;LogFileName=recording-cursor-exports-first.trx' --results-directory artifacts/M8/recording-cursor-trx
```

未设置证据环境变量的独立上下文：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=recording-cursor-exports-unit.trx' --results-directory artifacts/M8/recording-cursor-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter FullyQualifiedName~RecordingWorkerTests --logger 'trx;LogFileName=recording-cursor-exports-related.trx' --results-directory artifacts/M8/recording-cursor-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~LeaseDiagnosticsIdentifiesOwnedLockWithoutReleasingIt|FullyQualifiedName~RecoveryLeaseContentionExplainsRetryAndPreservesFrames|FullyQualifiedName~CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased' --logger 'trx;LogFileName=recording-lease-diagnostics.trx' --results-directory artifacts/M8/recording-cursor-trx
```

最终逐帧留档的独立上下文：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/recording-cursor-exports-final'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter FullyQualifiedName~RecordingWorkerTests --logger 'trx;LogFileName=recording-cursor-exports-final.trx' --results-directory artifacts/M8/recording-cursor-trx
```

## 限制和下一步

仅覆盖静止系统指针、自有纯色窗口及当前会话；未覆盖指针移动/变形、HDR、混合DPI或Win10。本轮调用产品保存方法，未重跑原生文件选择框；RC53正常入口/实包结果保留原范围。两个间歇性问题及当前候选长稳仍未完成，M8保持开放。


最终留档目录`artifacts/M8/recording-cursor-exports-final`含6个GIF、6个MP4及全部被检查原帧。窗口三次录制5/8/8帧、区域5/8/7帧，每个输出全部解码；开启时仍为402个原始指针像素，GIF/MP4高对比保留比例分别1.0000/最低0.9961。关闭时无明显指针对比。平均RGB误差最大值与首轮相同；保存副本和原输出哈希一致、原始PNG/manifest哈希未变。

本轮只增加测试和只读诊断，无需重新发布相同产品代码；没有将20例相关通过写成完整集成通过。租约冲突在新诊断加入后的本轮没有再次出现，因此还未获取该间歇性事件的持有者，继续开放。

最终核验：六份文档350个本地链接均存在，diff --check通过，RC53 ZIP SHA256仍为`2290A531B5B8DE49D6DE0BADA987E2EDA9BBD97E39ABE04292AFD710AE238ED5`。原RC47长测PID40448启动时间与路径一致，elapsedLoadSeconds=16420.1281463、outcome=running、failure=null；未完成八小时，不作为RC53长稳证据。

下一步优先评估GIF固定RGB332调色板对低色数界面造成的不必要偏色：本轮纯色样图已测得平均RGB误差约10。改进应保留有界内存/文件预算和worker隔离；同时保留两个间歇性问题的诊断，不以新工作掩盖旧失败。
