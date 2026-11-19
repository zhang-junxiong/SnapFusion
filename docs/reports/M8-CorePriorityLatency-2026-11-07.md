# M8补验：重载录制时的核心截图等待

日期：2026-11-07开始，11-08继续验证。环境：本机Windows 11 Pro 25H2、2560×1440@100%、RTX5060Ti、.NET SDK10.0.403；RC47长测仍同时运行。前一轮f59ae78修复临时导出残留并留下全量光标失败，本轮从干净工作树继续；不重定义完整目标，不关闭M8。

## 改动与映射

CAP-001/006、NFR-004及06文档性能目标 → WorkbenchWindow.CaptureAsync、RecordingWindow.SuspendForCoreCaptureAsync、RecordingWorkerClient.PauseForCoreCaptureAsync → RecordingCoreLatencyTests、RecordingCapturePriorityTests、RecordingEncodingPriorityTests、LargeGifCapturePriorityTests、CaptureExit/CaptureExtras相关用例。见[ADR-0075](../ADR/0075-overlap-recorder-pause-with-capture-settling.md)、[任务](../../tasks/M8-core-priority-latency.md)。

即时截图暂停预算80ms，与原80ms画面稳定等待并行；两者结束后才采集。普通暂停默认250ms不变；倒计时结束后仍新等80ms。原中断标记、确认帧恢复和临时回收保留。没有新增依赖、网络调用、产品内容日志或UI设置。

## 测量开发中的失败与有效基线

1. priority-latency-before：两例未获得覆盖层，纯色检查异常被工作台正确转成错误反馈，尚无有效计时。
2. priority-latency-baseline：补充探针错误位置、修正呈现事件订阅与逐像素构造字符串开销后，定位两例均在(0,0)得到BGRA=15,176,246,255。WGC系统提示边框不等于工作台残影；保留全尺寸采集，仅外缘8像素不参与纯色检查，内区逐像素校验。
3. priority-latency-baseline-interior：RC58源码、直接CaptureAsync入口，每种场景1冷+30热。正常录制采集前P95=86.3682ms、ContentRendered=152.5212ms；受阻队列363.9493/425.8002ms。结果1 PASS/1 FAIL，58秒，失败原因是超过原定性能门槛。此阶段未调用DwmFlush，不混作合成完成数据。
4. priority-latency-overlap：RC59修改后相同直接入口，15例通过、1分21秒。正常录制采集前/ContentRendered/DwmFlush返回P95=83.7339/157.5420/161.0712ms；受阻队列114.1411/180.4506/183.6787ms。后一列是新增观测，不能与旧ContentRendered口径混用。
5. priority-latency-exit：补充暂停等待中退出，以及原退出/倒计时回归，共22 PASS、13秒。第一轮过滤器中CaptureExitTests不是实际测试类名，未选择这些用例；本轮使用真实方法名补验，未把前15项冒充包含退出检查。

真实4096×4096 GIF已编码第1帧且仍编码时直接截图，121.4ms到编辑；worker PID40052实际退出，3张确认帧可恢复，临时文件0/0字节。该单次直接选区数据不当作覆盖层P95。

## 固定RC58实际按钮对照

在独立rc58-button-latency-baseline-tests目录，用最新测试宿主加载固定RC58的SnapFusion.dll、录制库和完整recorder，未修改原包。198个recorder文件和额外两个宿主根文件逐一哈希核验，共200条记录。App库SHA256 `46F8BF175121B47CD3AA913BDB64332C92A756AE281BEB351ECDB0157ACBF92A`，录制库 `6F424495B6F6D8560B6875361DBCB4E020F0973DAB702056A598F1C6D7B65D61`。

实际界面按钮、2560×1440自有窗口、每场景1冷+30热，测量含内容像素检查和UI自动化开销：

| 固定RC58场景 | 采集前P95 ms | ContentRendered P95 ms | DwmFlush返回P95 ms |
|---|---:|---:|---:|
| 正常录制 |104.0629|166.6410|169.4346|
| 受阻通信队列 |369.0625|430.9214|433.2737|

结果1 PASS/1 FAIL、1分06秒。旧版超出160ms准备门槛和200ms呈现目标是本次验证的反例，日志/TRX/JSON保留；不是RC59回归失败，也不冒充正常App入口全套故障注入。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_PRIORITY_LATENCY_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/priority-latency-baseline-interior'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation --logger 'trx;LogFileName=priority-latency-baseline-interior.trx' --results-directory artifacts/M8/rc59-trx
# 修改调度后使用新目录priority-latency-overlap，实际专项命令：
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation|FullyQualifiedName~CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding|FullyQualifiedName~CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased|FullyQualifiedName~WorkbenchCaptureCompletesWhileActiveRecordingPausesOrItsQueueTimesOut|FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel|FullyQualifiedName~CaptureExitTests' --logger 'trx;LogFileName=priority-latency-overlap.trx' --results-directory artifacts/M8/rc59-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ExitDuringRecorderSuspensionNeverCapturesOrRestoresWindows|FullyQualifiedName~ExitCancelsPendingCaptureAndRejectsLateFrames|FullyQualifiedName~ExitClosesAnExistingCaptureOverlayBeforeSnapshotCompletes|FullyQualifiedName~CaptureExtrasTests' --logger 'trx;LogFileName=priority-latency-exit.trx' --results-directory artifacts/M8/rc59-trx
# 使用独立目录内的固定RC58组件做实际按钮反例：
$env:SNAPFUSION_PRIORITY_LATENCY_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc58-button-latency-baseline-evidence'
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc58-button-latency-baseline-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation' '--logger:trx;LogFileName=rc58-button-latency-baseline.trx' '--ResultsDirectory:artifacts/M8/rc59-trx'
```

随后在独立环境中构建、全量检查，未设置证据变量以避免覆盖先前文件：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc59-unit.trx' --results-directory artifacts/M8/rc59-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc59-integration.trx' --results-directory artifacts/M8/rc59-trx
```

构建0警告/0错误、3.58秒；单测202 PASS、7秒，集成708 PASS+1 SKIP、6分29秒，共910 PASS+1 SKIP。全量内实际按钮正常录制的准备/ContentRendered/DwmFlush返回P95为83.7/149.4/151.8ms，受阻队列116.8/180.3/184.0ms；最大GIF直接截图122.1ms，worker PID41236实际退出，确认3帧完整且临时残留0。RC59实包结果如下。

## 固定RC59实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.59
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.59-win-x64.zip -OutputDirectory artifacts/M8/rc59-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc59-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc59 -NoBuild
```

固定ZIP155596693字节，SHA256 `54DCFF4D1746E4A22B0885CC6BA1A4230B25C2E19E434CE0B6ED70D73F50FC74`。23个子进程均exit0，21组484项检查、39个许可文件哈希和3个包内运行时通过。普通无录制按钮到覆盖层P95=159.4194ms，旧采集切片P95=102.7664ms，口径不混用。正常入口14项通过、7个App进程exit0，辅助进程42672 exit0，于2026-11-08 00:06:55 +08:00完成；failure为空、无超时，自有配置归档且默认配置目录随后不存在。本轮未重复透明度102项/文件输出52项。

独立测试宿主装入固定RC59的App/UI实现及录制组件；198个recorder文件加两个宿主根文件逐一核对，共200条记录。App库SHA256 `C5BFB86341E1D7718E9555DBC4A30E6CA015FF2A71DFF0F7B58B794ABAEAFED9`，录制库 `A52204757BF5ED0115D3A985834C5E83F196C7A4DC7BA7D6630C2AAF98B07DA9`，见rc59-package-latency-tests/package-copy-verification.json。不是普通启动入口完整故障注入。准备方法与固定RC58对照相同，只替换版本/目录；以下为RC59执行命令，重跑须新建证据目录：

```powershell
$testSource=(Resolve-Path 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows').Path
$package=(Resolve-Path 'artifacts/M8/rc59-package-validation/package').Path
$harnessRoot=Join-Path (Get-Location) 'artifacts/M8/rc59-package-latency-tests'
if(Test-Path -LiteralPath $harnessRoot){throw 'Use a fresh directory.'}
New-Item -ItemType Directory -Path $harnessRoot|Out-Null
Get-ChildItem -LiteralPath $testSource|Where-Object Name -ne 'recorder'|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $harnessRoot -Recurse}
Copy-Item -LiteralPath (Join-Path $package 'recorder') -Destination (Join-Path $harnessRoot 'recorder') -Recurse
foreach($name in @('SnapFusion.dll','recorder/SnapFusion.Recording.dll')){
 $target=Join-Path $harnessRoot ([IO.Path]::GetFileName($name))
 Copy-Item -LiteralPath (Join-Path $package $name) -Destination $target -Force
}
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_PRIORITY_LATENCY_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc59-package-latency-evidence'
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc59-package-latency-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~RecordingQueueDoesNotAddItsDeadlineToOverlayPreparation|FullyQualifiedName~ExitDuringRecorderSuspensionNeverCapturesOrRestoresWindows|FullyQualifiedName~CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding|FullyQualifiedName~CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased|FullyQualifiedName~WorkbenchCaptureCompletesWhileActiveRecordingPausesOrItsQueueTimesOut|FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel' '--logger:trx;LogFileName=rc59-package-latency.trx' '--ResultsDirectory:artifacts/M8/rc59-trx'
```

包内专项16 PASS、1分22秒。实际按钮、同一分辨率、每场景1冷+30热：

| 固定RC59场景 | 采集前P95 ms | ContentRendered P95 ms | DwmFlush返回P95 ms |
|---|---:|---:|---:|
| 正常录制 |83.8800|149.6977|152.9709|
| 受阻通信队列 |113.7943|180.9596|184.0155|

同口径固定RC58/59受阻场景DwmFlush返回P95为433.2737→184.0155ms，内区像素、隐藏/恢复和确认帧保持检查均通过。结果满足本机这两个测试场景的200ms研发目标，不外推到全部实际应用/硬件。真实最大GIF编码中直接截图121.5ms，worker PID33280实际退出，确认3帧可恢复、临时残留0；该样本仍不作为30次最大GIF/覆盖层P95。

2026-11-08 00:07:16复核RC47长测PID40448的启动时间/路径一致，负载25607.74秒、running、failure=null；尚未八小时，也不覆盖RC59。固定ZIP不改写，包内报告是封包快照，最终结果以本工作区报告为准。

## 仍待验证

保留RC58窗口光标零像素失败、既有区域背景像素异常和租约共享冲突；后续通过不自动关闭。上述30样本只针对本机自有窗口/受控队列，不是30次真实最大尺寸编码、物理热键、跨设备或多显示器P95。Win10、混合DPI、4K、HDR、RDP及完整日用体验仍待验。

用户可在允许采集的窗口录制/导出期间按实际截图热键，检查覆盖层出现是否及时、是否残留工作台/控制窗、取消后旧编辑是否保留；暂停成功时应可手动继续，不能及时暂停而中断时应能一次刷新恢复确认帧。延时截图应在倒计时消失后取图；退出中不应突然重新弹出窗口。M8仍开放。
