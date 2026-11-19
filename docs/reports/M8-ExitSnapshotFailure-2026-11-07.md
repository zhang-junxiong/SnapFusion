# M8：退出快照失败保留会话（RC31）

2026-11-07，基于RC30 `5095c3e`，开始时工作树干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。使用自有WPF窗口、生成图、隔离配置/快照和受控清单文件锁，不操作用户剪贴板、全局输入或用户存储。

## 需求→代码→测试

PIN-005、APP-002 → `WorkbenchWindow.ExitAsync/OnClosing`、周期快照与隐私策略 → `ExitSnapshotFailureTests.cs`五例、既有持久化回归，以及`Diagnostics/StartupPinRecoveryProbe.cs`扩展失败路径。见[ADR-0046](../ADR/0046-cancel-exit-on-snapshot-failure.md)。

最终快照失败时取消退出，窗口、编辑图和贴图仍可用，用户可继续另存并重试。启动时未打开的旧图会恢复；容量不足的项留在内存并参与后续周期/退出快照。成功恢复后再关闭的旧图不会复活；敏感模式清空未打开帧。无新依赖、许可证或存储格式变化。

## 实际命令与结果

以下命令均从项目根运行，完整输出保存在`artifacts/M8/exit-snapshot-*.log`和同名TRX目录，失败结果保留。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~SnapshotFailureCancelsExitAndRetainsPinsForRetry' --logger 'trx;LogFileName=exit-snapshot-before.trx' --results-directory artifacts/M8/exit-snapshot-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=exit-snapshot-final.trx' --results-directory artifacts/M8/exit-snapshot-final-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$exitProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/exit-snapshot-app' -WindowStyle Hidden -PassThru
$exitProbe.WaitForExit(); $exitProbe.Refresh(); $exitProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 修复前2 FAIL，1秒，两条路径都在“退出失败后窗口应保留”断言失败；`exit-snapshot-before.log`及TRX。
- 初步修复后41 PASS、11秒，`exit-snapshot-after.log`；扩展后44 PASS、14秒，`exit-snapshot-final.log`及TRX。五个新增用例覆盖文件共享锁、重复失败、主动删除、容量超限、周期恢复和隐私切换。
- 最终构建0警告/0错误，2.27秒，`exit-snapshot-build.log`。实际App24项全部通过、exit0，`exit-snapshot-app/report.json`；两张`cancelled-exit.png`由程序渲染自身工作台，已检查正常路径提示可读、图片和保存入口保留。
- 完整回归exit0：Unit192 PASS、Integration498 PASS+1 SKIP，共690 PASS、0 FAIL；集成2分57秒。证据`exit-snapshot-full.log`及`exit-snapshot-full-trx/`。唯一跳过仍为隔离窗口站剪贴板，未改用日常剪贴板。实包验证结果如下。


## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.31
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.31-win-x64.zip -OutputDirectory artifacts/M8/rc31-package-validation -IncludeM8 -IncludeLanguages
```

打包与验证均exit0。20组355项功能检查通过，另有性能与6秒短测，共22组全部exit0；39份许可文件哈希匹配、3个运行时来自包内。启动恢复/退出24项在实际解压包中全部通过。证据`rc31-publish.log`、`rc31-package-validation.log`和`rc31-package-validation/validation.json`。

30热样本覆盖层P95=140.7206ms、采集P95=102.9634ms，包含80ms准备等待，不含全局热键、工作台隐藏或录制让路，不等同端到端延迟。最终ZIP `artifacts/packages/SnapFusion-0.8.0-rc.31-win-x64.zip`，155,300,009 bytes，SHA256 `67DF1A52FA5FA98699F961F5971C55F6523134223C798956891F7977FAB63C76`。包内文档是构建时快照；最终验证以本报告和外置validation.json为准。483个相对文档链接有效，diff格式检查通过。打包产生的无依赖win-x64空锁文件节点已恢复，不引入依赖变更。

## 尚需用户环境验证

在专用测试配置中开启贴图恢复，建立几张无隐私图片；用测试盘权限或空间限制制造写入失败，执行托盘退出。确认程序保留图片、给出取消退出提示，保存图片仍可操作；解除限制再退出并重启，核对数量、像素与显隐状态。启动恢复期间立即退出也执行一次。不要在唯一真实数据副本上制造故障。

还需真实磁盘满/设备断开/断电、Win10、混合DPI、物理输入、干净机和当前候选长稳；本次文件锁不代替这些门禁。固定M7的[八小时结果](M8-EightHour-2026-11-07.md)不覆盖RC31。历史排空及其他最终清理失败仍沿用既有日志/会话标记策略，下一步继续审计恢复与退出边界。
