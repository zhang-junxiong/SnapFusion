# M8：退出期间辅助交互与迟到结果（RC35）

2026-11-07，基于RC34 `73d6548`，开始工作树干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。测试仅用生成图片、自有WPF窗口、隔离存储和受控等待，不操作用户剪贴板、全局输入或外部进程。

## 需求→代码→测试

APP-002、PIN-001/002/005、HIS-001、EDT-003 → `Services/ExitInteractionBarrier.cs`、Workbench退出/工具交付/导入输出、`PinWindow`禁用交互 → `ExitInteractionTests.cs`六例、既有持久化回归、`Diagnostics/ExitInteractionProbe.cs`10项（恢复入口总74项）。见[ADR-0050](../ADR/0050-freeze-session-interactions-during-exit.md)。

临时暂停辅助窗口和贴图，取消当前导入/输出请求，拒绝退出中的迟到结果；失败或取消放弃后恢复原可用状态。历史窗口在最终清理开始时关闭并取消读取。无新依赖、许可或存储格式变化。

## 实际命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~LateResultsCannotMutate' --logger 'trx;LogFileName=exit-interaction-before.trx' --results-directory artifacts/M8/exit-interaction-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=exit-interaction-verified2.trx' --results-directory artifacts/M8/exit-interaction-verified2-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$interactionProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/exit-interaction-app' -WindowStyle Hidden -PassThru
$interactionProbe.WaitForExit(); $interactionProbe.Refresh(); $interactionProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 修复前4 FAIL、2秒，迟到导入/历史结果确实替换Editor或新增贴图；`exit-interaction-before.log`与TRX。
- 初步修复66 PASS、23秒，`exit-interaction-after.log`。扩展状态恢复用例第一次为66 PASS/2 FAIL、22秒，原因是测试在Owner尚未显示时设置Owner，属于夹具错误，保留`exit-interaction-final.log`及TRX。随后探针缺少Infrastructure引用导致CS0246编译失败、测试未执行，保留`exit-interaction-verified.log`。
- 两处修正后最终定向68 PASS、22秒，`exit-interaction-verified2.log`/TRX。六例涵盖真实历史按钮交付、取消导入、管理窗口/贴图禁用、原禁用隐藏状态、滚轮队列及取消放弃后恢复。
- 构建0警告/0错误、1.26秒，`exit-interaction-build.log`。实际App74项全部通过、exit0，`exit-interaction-app/report.json`；已检查自有贴图管理暂停状态截图，文件位于`interactions-success`与`interactions-failure`，不含用户图像。
- 完整回归exit0：Unit192 PASS、Integration522 PASS+1 SKIP，共714 PASS、0 FAIL；集成2分52秒。证据`exit-interaction-full.log`及`exit-interaction-full-trx/`。唯一跳过仍为隔离窗口站剪贴板，未使用日常剪贴板替代。实包验证结果如下。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.35
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.35-win-x64.zip -OutputDirectory artifacts/M8/rc35-package-validation -IncludeM8 -IncludeLanguages
```

打包与实包验证均exit0。20组405项功能检查通过，另有性能与6秒短测，共22组全部exit0；39份许可文件哈希匹配，3个运行时来自包内。恢复入口74项通过，包含实际管理窗口暂停、迟到导入拒绝和失败恢复。证据`rc35-publish.log`、`rc35-package-validation.log`及`rc35-package-validation/validation.json`。

30热样本覆盖层P95=143.8175ms、采集P95=101.9030ms，含80ms准备等待，不含全局热键、工作台隐藏或录制让路，不是端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.35-win-x64.zip`，155,335,608 bytes，SHA256 `A92D6F1284A6810346124DED4A36505D0A81235AF3F48686A4932B5F39A17DDB`。包内文档是构建时快照，最终结果以本报告和外置validation.json为准。523个相对文档链接有效，diff格式检查通过。打包生成的无依赖win-x64空锁节点已恢复，无依赖变化。

## 待用户环境验证

专用配置开启贴图恢复，打开历史、贴图管理和离线工具。让测试快照目录暂时写入失败或延迟，在历史打开/贴图或文件解码尚未结束时退出。等待期间工具和贴图应不能继续改变会话；失败后原来可用的窗口恢复，隐藏窗口保持隐藏。修复存储再退出，重开核对快照。取消明确放弃后也验证窗口恢复与正常关闭贴图。

此前已完成的外部保存/复制不会被取消请求撤销。真实物理输入、已打开的原生菜单、设备挂起、系统关机、Win10、混合DPI、干净机与当前候选长稳仍待验。[固定M7八小时证据](M8-EightHour-2026-11-07.md)不覆盖RC35。后续继续正常捕获和工具交付的生命周期审计，不能只以退出路径自动化数量宣称日用替代完成。
