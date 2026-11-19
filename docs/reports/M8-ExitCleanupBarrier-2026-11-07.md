# M8：退出清理期间重复关闭（RC34）

2026-11-07，基于RC33 `76a173a`，开始工作树干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。用隔离配置、生成图、自有窗口和受控历史回调等待，不操作用户剪贴板、全局输入或外部进程。

## 需求→代码→测试

APP-002、HIS-001、PIN-005 → `WorkbenchWindow.OnClosing/FinishExitAsync`及阶段提示 → `ExitCleanupBarrierTests.cs`四例、原持久化回归、`Diagnostics/ExitCleanupProbe.cs`10项（恢复入口总64项）。见[ADR-0049](../ADR/0049-block-close-until-exit-cleanup-finishes.md)。

异步清理完成前持续拦截关闭，避免第二次关闭绕过历史写入/资源释放。正常与明确放弃路径共用屏障，保留各自的会话标记语义。等待过程中Dispatcher可以调度；解除受控等待后已排队历史落盘并释放两个HWND。无新依赖、许可或格式变更。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~RepeatedCloseCannotBypass' --logger 'trx;LogFileName=exit-cleanup-before.trx' --results-directory artifacts/M8/exit-cleanup-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=exit-cleanup-after.trx' --results-directory artifacts/M8/exit-cleanup-after-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release
$cleanupProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/exit-cleanup-app' -WindowStyle Hidden -PassThru
$cleanupProbe.WaitForExit(); $cleanupProbe.Refresh(); $cleanupProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 修复前4 FAIL、1秒，均在重复关闭后的窗口保留断言失败。`exit-cleanup-before.log`和TRX保留。
- 修复后定向62 PASS、19秒，`exit-cleanup-after.log`与TRX。新增四例包含正常/放弃、有/无排队写入、Dispatcher调度、重复关闭、HWND与历史回读。
- 构建0警告/0错误、3.08秒，`exit-cleanup-build.log`。实际App64项全部通过、exit0，`exit-cleanup-app/report.json`；已检查自身渲染的`cleanup-normal/waiting-for-cleanup.png`，等待提示可见。该图不含用户屏幕内容。
- 完整回归exit0：Unit192 PASS、Integration516 PASS+1 SKIP，共708 PASS、0 FAIL；集成2分59秒。证据`exit-cleanup-full.log`及`exit-cleanup-full-trx/`。唯一跳过仍为隔离窗口站剪贴板，未使用日常剪贴板替代。实包验证结果如下。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.34
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.34-win-x64.zip -OutputDirectory artifacts/M8/rc34-package-validation -IncludeM8 -IncludeLanguages
```

打包与实包验证均exit0。20组395项功能检查通过，另有性能与6秒短测，共22组全部exit0；39份许可文件哈希匹配、3个运行时来自包内。恢复入口64项通过，含正常/放弃退出的等待、重复关闭、HWND与历史回读。证据`rc34-publish.log`、`rc34-package-validation.log`及`rc34-package-validation/validation.json`。

30热样本覆盖层P95=143.8445ms、采集P95=102.9994ms，含80ms准备等待，不含全局热键、工作台隐藏或录制让路，不是端到端延迟。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.34-win-x64.zip`，155,326,223 bytes，SHA256 `5E88E2B13A595BFD7E3CBDB44F68BBCAA03EA968F10208B19A18531AD3283FBE`。包内文档为构建时快照，最终验证以本报告和外置validation.json为准。514个相对文档链接有效、diff格式检查通过；打包产生的无依赖win-x64空锁节点已恢复，无依赖变更。

## 剩余验证

在专用测试数据中输出历史并退出；若写入较慢，等待时重复点击关闭，应保持程序等待并显示清理阶段，完成后退出、重开核对已输出历史。明确放弃贴图保存时也核对此前接受的历史仍能完成，旧快照保留。不要在唯一数据副本上注入故障。

本次受控等待不是实际慢盘性能测试，不证明操作系统强制关机或底层不可取消I/O安全。辅助窗口的退出期间交互、设备挂起/拔出、真实输入、Win10、混合DPI、干净机及当前候选长稳仍待验。[固定M7八小时证据](M8-EightHour-2026-11-07.md)不覆盖RC34。下一步继续退出期间辅助窗口交互与慢存储响应审计。
