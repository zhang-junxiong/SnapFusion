# M8：存储初始化失败后恢复（RC32）

2026-11-07，基于RC31 `7be609b`，工作树开始干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。测试使用生成图片、自有WPF窗口、隔离配置和标记文件锁，不操作用户剪贴板、全局输入或用户存储。

## 需求→代码→测试

APP-001、APP-002、PIN-005（另验证HIS-001后续历史写入）→ `WorkbenchWindow.EnsurePersistenceAsync/InitializePersistenceAsync/ApplySettingsAsync/ExitAsync`、周期快照与缓冲恢复 → `StartupStorageFailureTests.cs`五例、既有持久化回归和`Diagnostics/StartupStorageRecoveryProbe.cs`18项（入口`--startup-recovery`总42项）。见[ADR-0047](../ADR/0047-retry-failed-storage-startup.md)。

失败初始化可以通过保存设置或重试退出重新执行；成功/运行中任务复用。初始化未成功时不运行周期快照，旧会话不会被部分窗口覆盖。设置文件可写时仍允许保存隐私策略，初始化错误单独提示；应用敏感模式不会先打开旧图。无新依赖、许可证或格式变化。

## 实际命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~StartupStorageFailureCanRecover' --logger 'trx;LogFileName=startup-storage-before.trx' --results-directory artifacts/M8/startup-storage-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=startup-storage-final.trx' --results-directory artifacts/M8/startup-storage-final-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$storageProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/startup-storage-app' -WindowStyle Hidden -PassThru
$storageProbe.WaitForExit(); $storageProbe.Refresh(); $storageProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 修复前四例全部FAIL，1秒：解除占用后退出仍未关闭，设置仍返回此前初始化错误。`startup-storage-before.log`及TRX，保留失败证据。
- 初步48 PASS、16秒；补充未初始化时周期写保护后49 PASS、17秒，`startup-storage-after.log`和`startup-storage-final.log`/TRX。新增五例包含实际定时器tick、设置文件回读、旧/新图数量、后续历史记录和清理。
- 构建0警告/0错误、1.25秒，`startup-storage-build.log`。实际App42项全部通过、exit0，`startup-storage-app/report.json`。
- 完整回归exit0：Unit192 PASS、Integration503 PASS+1 SKIP，共695 PASS、0 FAIL；集成2分53秒。证据`startup-storage-full.log`与`startup-storage-full-trx/`。唯一跳过仍为隔离窗口站剪贴板，不使用日常剪贴板替代。实包验证结果如下。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.32
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.32-win-x64.zip -OutputDirectory artifacts/M8/rc32-package-validation -IncludeM8 -IncludeLanguages
```

打包和实包验证均exit0。20组373项功能检查通过，另有性能与6秒短测，共22组全部exit0；39许可文件哈希匹配，3个运行时来自包内。启动恢复入口42项在解压包全部通过。证据`rc32-publish.log`、`rc32-package-validation.log`及`rc32-package-validation/validation.json`。

30热样本覆盖层P95=140.7184ms、采集P95=102.4580ms，含80ms准备等待，不含全局热键、工作台隐藏和录制让路，不是端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.32-win-x64.zip`，155,307,360 bytes，SHA256 `6D22E7A6F8E0365D657F58E58FC36E42684138F8A7843E802C48F64198250FD7`。包内文档为构建时快照，最终结果以本报告和外置validation.json为准。493个相对文档链接有效、diff格式检查通过。打包生成的无依赖win-x64空锁文件节点已恢复，无依赖变更。

## 剩余缺陷与用户验证

在专用测试配置开启贴图恢复，建立无隐私旧图；让测试目录的会话标记暂时不可写后启动，新建一张图。确认初始化失败提示和当前图保留；解除限制后保存设置，应恢复旧图且不重复。另测试解除限制后直接退出，再启动核对旧/新图。保持标记不可写但配置可写时开启敏感模式，确认设置落盘且不打开旧图。不要在唯一数据副本上模拟故障。

持续不可用存储仍会阻止正常退出；显式放弃保存的可取消流程尚待实现，不能把“恢复存储后可退出”宣称为完整故障退出验收。真实磁盘满/拔盘/断电、Win10、混合DPI、物理输入、干净机及当前候选长稳继续待验。固定M7的[八小时结果](M8-EightHour-2026-11-07.md)不覆盖RC32。
