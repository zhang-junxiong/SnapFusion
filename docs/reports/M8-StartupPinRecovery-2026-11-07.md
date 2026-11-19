# M8：启动恢复与退出竞争（RC30）

2026-11-07，基于RC29 `f29984d`，工作树开始干净。本机Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。测试使用生成图片、隔离配置/快照与自有窗口，不操作用户剪贴板、全局输入或真实会话数据。

## 需求→代码→测试

PIN-005、APP-002 → `WorkbenchWindow.InitializePersistenceAsync/ExitAsync`、`Services/PinSessionService.CheckpointAsync` → `StartupPinRecoveryTests.cs`六例、既有`WorkbenchPersistenceTests/PersistenceIntegrationTests`、App `Diagnostics/StartupPinRecoveryProbe.cs`12项。见[ADR-0045](../ADR/0045-startup-pin-recovery-exit.md)。

退出时缓冲未恢复的旧帧，合并当前新贴图后原子提交，不显示旧贴图窗口。正常恢复后删除保持删除；同尺寸变换仍触发非强制快照。超限保持上一已提交代，默认恢复关闭与敏感模式策略未改变。

## 命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ExitWhileStartupRestore|FullyQualifiedName~PinsClosedAfterCompleted' --logger 'trx;LogFileName=startup-pins-before.trx' --results-directory artifacts/M8/startup-pins-before
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=startup-pins-final.trx' --results-directory artifacts/M8/startup-pins-final
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$recoveryProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/startup-pins-app' -WindowStyle Hidden -PassThru
$recoveryProbe.WaitForExit(); $recoveryProbe.Refresh(); $recoveryProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 修复前3例：1 PASS/2 FAIL，1秒；无新图预期1实际0，有新图预期2实际1。`startup-pins-before.log`及TRX。正常删除用例原本通过。
- 初步修复联合15 PASS、5秒，`startup-pins-after.log`；保留完整变换签名并增加镜像/旋转回归后38 PASS、9秒，`startup-pins-targeted.log`。
- 最终新增合并预算保护后39 PASS、10秒，`startup-pins-final.log`/TRX。六个新增用例涵盖原像素/ID、分组、锁定、透明度、显隐、贴图数量、正常删除、镜像/180°旋转与旧清单保留。
- 构建0警告/0错误、1.96秒，`startup-pins-build.log`。实际App12项全部通过、exit0，`startup-pins-app/report.json`；正常路径真实恢复窗口，退出竞争路径从未显示旧窗口，所有路径清理自有窗口和会话标记。
- 最终完整回归exit0：Unit192 PASS、Integration493 PASS+1 SKIP，共685 PASS、0 FAIL，集成2分55秒；`startup-pins-full.log`与`startup-pins-full-trx/`。唯一跳过仍是隔离窗口站剪贴板，不改动日常剪贴板补测。实包结果如下。

- 实包验证exit0：20组343功能检查通过，另有性能与6秒短测；39份许可文件哈希匹配、3个运行时来自包内。`rc30-package-validation/validation.json`及`rc30-package-validation.log`；启动恢复12项全部PASS。覆盖层30热样本P95=143.7915ms，采集P95=103.2417ms，含80ms等待，非全局热键端到端。

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.30
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.30-win-x64.zip -OutputDirectory artifacts/M8/rc30-package-validation -IncludeM8 -IncludeLanguages
```

最终ZIP `artifacts/packages/SnapFusion-0.8.0-rc.30-win-x64.zip`，155,291,823 bytes，SHA256 `577681FFE7B48A6EF188A8D967F928212C93DD285006212B238F352F437A08D3`。包内文档是构建时快照，最终结果以本报告及外置validation.json为准。473个相对文档链接有效、diff格式检查通过。无新依赖或许可证变化。

## 剩余验证

在专用配置中开启贴图恢复，保存一组无隐私图片并正常退出；再次启动后立即退出、启动时新建贴图后退出，再启动核对原图与新图。正常关闭一张旧贴图后退出，再启动应保持已删除。用受控测试盘验证存储失败提示和原快照保留；真实断电、Win10、混合DPI及当前候选长稳仍待验。旧版本八小时结果见[固定M7长测](M8-EightHour-2026-11-07.md)，不能替代本候选验证。下一步继续退出持久化失败反馈与恢复路径审计。
