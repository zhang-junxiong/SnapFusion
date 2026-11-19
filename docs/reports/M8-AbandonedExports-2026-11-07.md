# M8补验：强制终止后回收录制临时导出

日期：2026-11-07。环境沿用本机Windows 11 Pro 25H2、.NET SDK10.0.403；本轮没有模拟为Win10或多显示器验证。前一轮3597919是真实进展：RC57固定包及完整验证完成，并留下可重复的M8-REC-TEMP-001。本轮从干净工作树开始。

## 修复与可追踪映射

REC-002、NFR-004 → RecordingJournal.ListJobs/OpenRecoverableFrames/CleanupAbandonedExports → RecordingExportCleanupTests、RecordingAbandonedExportTests、LargeGifCapturePriorityTests。设计见[ADR-0074](../ADR/0074-recover-abandoned-recording-exports.md)，缺陷见[任务](../../tasks/M8-recording-temp-cleanup.md)。

在所有权、清单及排他租约确认后，仅回收规范小写GUID命名的未提交导出。每次回收有候选/删除次数预算；活动worker、完整输出、确认PNG与未知名称不受影响。无法删除时仍允许恢复，后续重试；不递归、不读取临时屏幕内容、不新增依赖或网络调用。清理位于隔离worker的列表/恢复路径，核心截图保护不变。

## 失败证据与专项检查

先仅新增测试，在RC57产品代码上运行AbandonedExportCleanupPreservesConfirmedFramesAndOtherFiles，两例均因临时文件仍存在失败，export-cleanup-before.log/TRX保留；没有把这次预期失败写成通过。修复后日志相关34例通过（其中新增10例），3秒。继续强化大帧测试要求零残留，新增真实GIF/MP4强杀重连两例，相关worker专项13 PASS、31秒。

- 实际GIF编码到中途暂停以稳定检查活动租约，强制终止PID41632；重连清理4817字节临时输出，原成功GIF及40张确认PNG哈希不变。
- 实际MP4同路径强制终止PID31560；重连清理943字节临时输出，原成功MP4及40张确认PNG哈希不变。MP4在完成前仍有内部缓冲，此小文件样本不是最大MP4磁盘量测。
- 4096×4096实际GIF正在编码且已完成第1帧时发起核心截图，374.2ms返回编辑；worker PID37436实际退出，刷新重连后3张确认帧完整，临时文件数/字节均为0。没有人为卡住队列；不是物理热键≤200ms验收。
- 真实目录联接测试保持目标和哨兵不变；FileShare.None占用失败后释放并重试。共享锁不冒充ACL/磁盘满。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
# 第一条在仅新增回归、尚未修改产品时执行，结果为2 FAIL。
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-restore --filter FullyQualifiedName~AbandonedExportCleanupPreservesConfirmedFramesAndOtherFiles --logger 'trx;LogFileName=export-cleanup-before.trx' --results-directory artifacts/M8/rc58-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-restore --filter FullyQualifiedName~RecordingJournalTests --logger 'trx;LogFileName=export-cleanup-journal.trx' --results-directory artifacts/M8/rc58-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~KilledEncoderReconnectRemovesOnlyUncommittedExport|FullyQualifiedName~CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding|FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel|FullyQualifiedName~RecoveryLeaseContentionExplainsRetryAndPreservesFrames' --logger 'trx;LogFileName=export-cleanup-worker.trx' --results-directory artifacts/M8/rc58-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc58-unit.trx' --results-directory artifacts/M8/rc58-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc58-integration.trx' --results-directory artifacts/M8/rc58-trx
```

构建0警告/0错误、2.56秒，单测202 PASS、7秒；完整集成704 PASS/1 FAIL/1 SKIP、5分37秒，全量合计906 PASS/1 FAIL/1 SKIP。RC58实包验证结果见下节。所有日志和TRX位于artifacts/M8，旧证据不覆盖。

## 本轮完整回归失败

窗口光标测试在开启光标阶段得到0个光标像素（要求16..4096），失败日志/TRX保留。该轮未设置帧归档，不能重建原失败帧；仅增加测试失败时只读光标诊断后，以独立证据目录复测窗口/区域两例，2 PASS、13秒。开启光标每帧402像素，关闭0；实际38张PNG与12份GIF/MP4导出已归档，原哈希保持。没有修改光标产品代码、降低断言或把复测通过当作修复；[M8-REC-CURSOR-003](../../tasks/M8-recording-cursor-stability.md)保持开放。

```powershell
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc58-cursor-recheck-evidence'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording --logger 'trx;LogFileName=rc58-cursor-recheck.trx' --results-directory artifacts/M8/rc58-trx
```

## 固定RC58实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.58
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.58-win-x64.zip -OutputDirectory artifacts/M8/rc58-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc58-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc58 -NoBuild
```

固定ZIP155587401字节，SHA256 `AFD3CFCA7ED9E5D31A5B42305F5036530A54AB7EBE1E2E80D0FFCD76CD8DF7F7`。23个子进程exit0，21组484项、39个许可证文件哈希及3个包内运行时通过。无重载时实际按钮到覆盖层P95=159.4921ms，旧采集切片P95=104.4519ms，二者口径不混用。普通入口14项通过，7个App进程exit0、辅助进程32152 exit0，23:39:07 +08:00完成；failure为空、无超时，自有配置归档且默认目录随后不存在。本轮未重跑透明度102项/文件输出52项。

独立测试目录使用源码测试/UI宿主，替换完整包内recorder和宿主根目录的SnapFusion.Recording.dll。198个组件文件逐一哈希相同，录制库SHA256 `6F424495B6F6D8560B6875361DBCB4E020F0973DAB702056A598F1C6D7B65D61`，保存于rc58-package-cleanup-tests/package-copy-verification.json。直接Journal调用和真实worker均使用包内录制库；这不是普通入口全套UI故障注入。准备及测试命令如下，重跑须使用新目录：

```powershell
$testSource=(Resolve-Path 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows').Path
$recorderSource=(Resolve-Path 'artifacts/M8/rc58-package-validation/package/recorder').Path
$harnessRoot=Join-Path (Get-Location) 'artifacts/M8/rc58-package-cleanup-tests'
if(Test-Path -LiteralPath $harnessRoot){throw 'A fresh evidence directory is required.'}
New-Item -ItemType Directory -Path $harnessRoot|Out-Null
Get-ChildItem -LiteralPath $testSource|Where-Object Name -ne 'recorder'|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $harnessRoot -Recurse}
Copy-Item -LiteralPath $recorderSource -Destination (Join-Path $harnessRoot 'recorder') -Recurse
Copy-Item -LiteralPath (Join-Path $recorderSource 'SnapFusion.Recording.dll') -Destination (Join-Path $harnessRoot 'SnapFusion.Recording.dll') -Force
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc58-package-cleanup-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~KilledEncoderReconnectRemovesOnlyUncommittedExport|FullyQualifiedName~CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding|FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel|FullyQualifiedName~RecoveryLeaseContentionExplainsRetryAndPreservesFrames' '--logger:trx;LogFileName=rc58-package-cleanup.trx' '--ResultsDirectory:artifacts/M8/rc58-trx'
```

包内专项13 PASS、30秒。实际GIF PID29788强杀后清理2927字节、MP4 PID22816清理943字节，原成功导出和40张确认帧哈希不变。最大尺寸GIF中截图420.2ms返回，worker PID2796实际退出，确认3帧完整，临时文件0/0字节。由此关闭M8-REC-TEMP-001的复现范围，**不以这些通过项抵消全量中的光标失败，也不把420.2ms认定为200ms达标**。

23:39:20复核RC47长测PID40448启动时间/路径匹配，负载23937.99秒、running、failure=null；尚未八小时，不覆盖RC58。固定ZIP不改写，包内报告为封包快照，最终证据以本工作区报告为准。

## 范围与剩余验证

本轮修复已复现的临时导出回收，未关闭整个REC-002或M8。两项历史间歇性问题（录制租约共享冲突、区域背景像素异常）及本轮新增光标零像素失败仍开放。核心截图在重载编码时本次374.2ms仍高于200ms目标，下一阶段按[M8-CAP-LATENCY-001](../../tasks/M8-core-priority-latency.md)继续分析250ms串行暂停等待与截图准备阶段，不能以最终成功替代延迟验收。Win10、混合DPI、多屏、物理输入、真实ACL/磁盘满/断电及十分钟持续录制仍待验。

用户可在自有允许录制的窗口完成一次GIF/MP4导出，再开始第二次编码并在任务管理器中仅终止SnapFusion.Recording.Worker；刷新录制列表后确认已完成导出仍可播放、确认帧可重试导出、作业直属目录未完成.encoding.tmp已回收。若文件被外部程序占用，先关闭该程序再刷新；不应为清理而关闭主截图进程。大批不规范候选或长期锁定文件有回收预算限制，不宣称任意目录单次清空。
