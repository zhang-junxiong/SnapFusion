# M8：活动录制让路与中断恢复（RC47）

基于`8ac7eda`，开始时Git工作树干净。本机Windows 11、项目内.NET 10 SDK；自有测试窗口的真实WGC录制、自有录制子进程、隔离暂存目录。没有用户剪贴板或用户录屏，没有REA、逆向或新增依赖。

## 需求→代码→测试

| 需求 | 代码 | 证据 |
|---|---|---|
| NFR-004、CAP-006 | RecordingWorkerClient.PauseForCoreCaptureAsync/Interrupt、Workbench.CaptureAsync | RecordingCapturePriorityTests：正常暂停、通信队列阻塞、worker已终止时仍完成真实GDI截图 |
| REC-001、REC-002、APP-002 | 单向中断状态、RecordingWindow.EnsureClientAsync/CommandAsync | 失败状态不再显示Recording，取消排队请求，确认帧可恢复，一次刷新并重新录制 |
| CAP-006、REC-001、SCR-001 | Workbench三入口排除已有永久禁用过渡策略的录制/长截图控制窗 | CapturePathProbeTests、RecordingWorkerTests及ScrollCaptureWindowTests；ADR-0061纠正 |
| NFR-004、REC-002 | M6Probe新增七项真实worker故障检查 | 截图暂停时限、失败状态、队列取消、帧恢复、互斥入口释放、GDI可用、新worker列出作业；总18项 |

决定见[ADR-0062](../ADR/0062-recording-interruption-before-core-capture.md)。不新增录制引擎到主进程的依赖。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~CoreCapturePauseTimeout|FullyQualifiedName~WorkbenchCaptureCompletesWhileActiveRecording' --logger 'trx;LogFileName=recording-priority-red.trx' --results-directory artifacts/M8/recording-priority-red-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~CoreCapturePauseTimeout|FullyQualifiedName~WorkbenchCaptureCompletesWhileActiveRecording' --logger 'trx;LogFileName=recording-priority-green.trx' --results-directory artifacts/M8/recording-priority-green-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~RecordingWorkerTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~CapturePathProbeTests|FullyQualifiedName~ScrollCaptureWindowTests' --logger 'trx;LogFileName=recording-priority-targeted.trx' --results-directory artifacts/M8/recording-priority-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m6-poc','artifacts/M8/recording-priority-app' -WindowStyle Hidden -PassThru
$p.WaitForExit(); $p.Refresh(); $p.ExitCode
./scripts/Test.ps1 -NoBuild
./scripts/Publish.ps1 -Version 0.8.0-rc.47
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.47-win-x64.zip -OutputDirectory artifacts/M8/rc47-package-validation -IncludeM8 -IncludeLanguages
```

修改生产代码前3例为2 FAIL/1 PASS、4秒：两例预期Failed但实际Recording（`recording-priority-red.log`及TRX）。首轮修复3 PASS、4秒（`recording-priority-green.log`及TRX）。随后扩展为四例，并加入排队取消、worker已退出、一次刷新和重新录制验证。

扩展时两次构建失败均保留：`recording-priority-expanded.log`为探针错误引用主应用未依赖的录制Journal；改用新worker的List协议，未添加程序集依赖。`recording-priority-expanded-fixed.log`为xUnit1051，补齐测试取消令牌；两次都未运行测试，不能计为通过。

联合回归124 PASS、0 FAIL、1分21秒（`recording-priority-targeted.log`及TRX）。最终构建0警告/0错误、3.14秒（`recording-priority-build.log`）。实际App18项全部true、exit0，受控通信队列阻塞时让路267.9206ms（`recording-priority-app/report.json`），不将其当作正常截图延迟或250ms绝对上界。已查看`recording-priority-app/recording-controls-screen.png`：真实预览、编码完成、另存为及本机恢复列表正常可见。首轮完整回归exit1：Unit192 PASS、6秒；Integration603 PASS/1 FAIL/1 SKIP、3分37秒。新故障测试在清理`.lease`时遇占用（`recording-priority-full.log`及TRX），可能遮蔽更早断言，不能把它计为通过或声称已确定原始断言原因。补齐测试finally中的进程清理后四例4 PASS、7秒（`recording-priority-cleanup.log`及TRX）。继续修正生产DisposeAsync等待真实进程退出，首次刷新测试不再预先由测试代码等待worker退出；生产清理修正后联合复验124 PASS、1分18秒（`recording-priority-final-targeted.log`及TRX）。增加“中断请求应在两秒内实际结束进程”的断言，再构建0警告/0错误、1.91秒（`recording-priority-final-build.log`）；最终App18项全true、exit0，故障让路286.7638ms（`recording-priority-final-app/report.json`）。最终完整回归exit0：Unit192 PASS、6秒；Integration604 PASS+1 SKIP、3分37秒，合计796 PASS、0 FAIL（`recording-priority-final-full.log`及TRX）。唯一跳过是隔离窗口站剪贴板，未使用用户剪贴板替代。发布及实包验证exit0：`rc47-package-validation/validation.json`记录23个子进程全部exit0，21组功能检查483项全通过，另含性能和6秒稳定性冒烟；39份许可文件哈希一致，三个运行时均来自包内。ZIP155,445,709 bytes，SHA256 `336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。实包录制故障让路280.0263ms；常规截图按钮流程热P95=147.0427ms、冷174.7871ms，旧采集片段热P95=140.6351ms。故障让路单次耗时与正常截图P95不得混用。628个文档相对链接有效，`git -c core.safecrlf=false diff --check`通过。日志位于`artifacts/M8/recording-priority-*`和`rc47-*`。包内文档为构建时快照，最终以本报告及外置validation.json为准。

## 待用户执行

1. 录制非敏感自建窗口，触发普通截图并取消/确认；核对截图内容、录制控制窗恢复、录制保持暂停，不自动继续。
2. 专用测试环境中终止SnapFusion自己的录制子进程，再截图；核对没有长时间等待或“仍在录制”的误导状态。点击刷新列表，恢复已提交帧并重新开始一段录制。
3. 交替使用核心截图、录制和长截图，检查控制窗避让、最小化时没有窗口淡出残影；不同系统动画设置和混合DPI仍需手验。
4. Windows10、真实第三方目标、极端存储/驱动故障、物理热键/剪贴板和当前候选长稳仍待验。固定M7八小时证据不覆盖RC47。

M8发布门禁继续开放，不能把自有窗口的短时故障验证作为完整日用替代验收。

本候选已按`f3e87ca`固定版本并启动新的28800秒负载，输出目录`artifacts/M8/rc47-soak-eight-hour`，启动与进程完成记录位于旁边的`rc47-soak-eight-hour-launch.json`和`rc47-soak-eight-hour-process.json`。未完成负载前不得将当前候选长稳标为通过；M7旧报告只证明旧基线。

启动与后续结果见[RC47长测记录](M8-RC47Soak-2026-11-07.md)，运行状态不作为通过。
