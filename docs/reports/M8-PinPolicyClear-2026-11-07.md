# M8：清理失败后的贴图隐私策略

基于`a0b4ba6`，开始工作树干净。实际Windows 11单屏100%缩放；不使用REA、商业软件逆向或新第三方依赖。

## 需求→代码→测试

PIN-005、APP-002 → `src/SnapFusion.App/Services/PinSessionService.cs`的ConfigureAsync → `tests/SnapFusion.Tests.Integration/StartupPinRecoveryTests.cs`的FailedSnapshotClearCannotResurrectUnreadPinsAfterOptIn（敏感模式/关闭恢复两例）。决策见[ADR-0067](../ADR/0067-forget-deferred-pins-before-disk-clear.md)。

## 复现和修复

隔离目录保存两张自建图片，独占锁住一张后启动真实Workbench，只恢复另一张。解锁并保存，使未显示的旧图进入保留缓存；再次锁住其新快照，再进入敏感模式或关闭恢复，触发真实磁盘清理错误。旧实现重新开启恢复后会把隐藏旧图再次写入：pin-policy-clear-before.log与TRX记录2 FAIL/0 PASS，断言直接发现清单重新含deferred-private。

修复将清空缓存、待恢复引用、计数和保存签名移到磁盘清理之前，仍在旧任务结束和存储门保护之后。磁盘清理失败继续报告，保持当前会话更严格策略。解锁并明确重新开启恢复后，非强制周期保存只写当前可见图；新测试还检查待恢复计数归零。不清除或伪称已删除仍受占用的磁盘文件，不操作用户剪贴板、真实用户配置或全局输入。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~FailedSnapshotClearCannotResurrectUnreadPinsAfterOptIn --logger 'trx;LogFileName=pin-policy-clear-before.trx' --results-directory artifacts/M8/pin-policy-clear-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~FailedSnapshotClearCannotResurrectUnreadPinsAfterOptIn|FullyQualifiedName~StartupCapacityFailureRetainsOldPinUntilACompleteSnapshotFits|FullyQualifiedName~TemporarilyLockedSnapshotSurvivesExitAndSubsequentCheckpoints|FullyQualifiedName~FailedSensitiveSettingsSaveRetainsSessionRestrictionAndBlocksActualLaterOutputs' --logger 'trx;LogFileName=pin-policy-clear-after.trx' --results-directory artifacts/M8/pin-policy-clear-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc52-unit.trx' --results-directory artifacts/M8/rc52-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc52-integration.trx' --results-directory artifacts/M8/rc52-trx
```

专项7 PASS、4秒；构建0警告/0错误、2.82秒；单测192 PASS、6秒。首轮完整集成674 PASS、1 FAIL、1 SKIP，4分1秒；失败为CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased在录制进程退出后恢复日志时遇到.lease共享冲突。rc52-integration.log/TRX保留，不计完整回归通过；隔离剪贴板跳过仍不计通过。

随后不改代码，单独复查RecordingWorkerTests：15 PASS、24秒（rc52-recording-recheck.log/TRX）。这不能抹去完整回归中的失败，也不能确定锁的持有者；将录制退出后立即恢复的间歇性共享冲突保留为开放缺陷。没有为得到绿灯增加固定睡眠、吞掉异常或放宽锁保护。实包验证结果见下文。

```powershell
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter FullyQualifiedName~RecordingWorkerTests --logger 'trx;LogFileName=rc52-recording-recheck.trx' --results-directory artifacts/M8/rc52-trx
./scripts/Publish.ps1 -Version 0.8.0-rc.52
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.52-win-x64.zip -OutputDirectory artifacts/M8/rc52-package-validation -IncludeM8 -IncludeLanguages
```

## 边界

新故障通过真实源码Workbench和自有文件共享锁注入；这不等同真实ACL、磁盘满或断电。Win10、多屏/混合DPI、物理输入、隔离剪贴板及当前候选长稳仍待验。RC47原八小时长测保持独立，不作为RC52证据。M8不关闭。


## RC52固定包验证

```powershell
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc52-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-alpha-recovery-package-rc52 -PinOpacity -PinRecovery -SimulateCrash -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc52-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-output-package-rc52 -FileOutput -NoBuild
```

固定ZIP为`artifacts/packages/SnapFusion-0.8.0-rc.52-win-x64.zip`，155528605字节；SHA256 `CF1A12F372032CCC3A3004B9EE0453882EE78DD28D92314AD70E339C78EB7B76`。23个包内探针进程均exit0；21组功能共484项通过，另两组为性能/短时负载，不冒充八小时验证。39份许可证哈希匹配，App/worker/recorder三个运行时来自包内。实际截图按钮到覆盖层P95=159.4278ms，旧采集片段口径P95=101.0264ms；分开记录，不等同物理热键/剪贴板时延。

正常入口透明变换/快照/受控异常恢复102项全真，helper14752 exit0，UTC13:01:10.9335697；指定App28212 exit−1且expectedCrash=true，其余八个App均exit0。原生保存/覆盖/锁文件失败恢复/编辑撤销重做52项全真，helper42204 exit0，UTC13:01:34.0732455，七个App均exit0。两轮无超时/failure，自有配置归档、默认配置目录恢复不存在。共享启动检查不累计充当独立需求数。

本轮新增策略清理故障在源码Workbench集成测试中注入；实包102项为原有正常恢复回归，52项为输出文件锁，不冒充本轮快照清理故障注入。打包后的结果只补充到工作区，固定ZIP不改写。完整集成中的录制共享锁失败仍未关闭，不能把单独复查或实包通过写成完整回归通过。

下一步优先定位录制进程退出后立即恢复的间歇性共享冲突，保留当前保护锁及所有失败证据；同时继续原RC47独立长测。Win10、多屏/混合DPI及物理输入门禁不作已完成声明。

最终核验：本轮六份文档336个本地链接均存在，diff --check通过，RC52固定ZIP哈希再次一致。RC47长测PID40448启动时间和路径匹配，elapsedLoadSeconds=14525.9908913、outcome=running、failure=null，尚未完成八小时，也不作为RC52长测证据。
