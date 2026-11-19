# M8：退出失败后的明确放弃（RC33）

2026-11-07，基于RC32 `268a59f`，开始工作树干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。仅操作自有窗口、生成图和隔离测试文件，不使用用户剪贴板或全局输入。

## 需求→代码→测试

APP-002、PIN-005、NFR-010 → `WorkbenchWindow.DiscardFailedExitAsync/FinishExitAsync`、失败操作条、`DiscardSessionDialog` → `DiscardFailedExitTests.cs`九例、原持久化回归、`Diagnostics/DiscardExitProbe.cs`12项（恢复入口总54项）。见[ADR-0048](../ADR/0048-explicit-discard-after-failed-exit.md)。

默认仍保留活动会话；明确点击放弃后出现默认取消的确认框。取消恢复原快照策略；确认停止本次快照提交并正常清理窗口/工具，保留旧快照和未完整保存标记。工作台与360×240合成工作区确认框的截图已检查，说明及操作按钮可通过滚动访问。

## 实际命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=discard-exit-after.trx' --results-directory artifacts/M8/discard-exit-after-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release
$discardProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/discard-exit-app' -WindowStyle Hidden -PassThru
$discardProbe.WaitForExit(); $discardProbe.Refresh(); $discardProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 初次定向命令使用同一筛选、结果名`discard-exit-targeted`，因新增测试一处CS8602编译失败，未执行测试；已修复，保留`discard-exit-targeted.log`，不把它记为测试用例失败或通过。
- 修正后定向58 PASS、18秒，`discard-exit-after.log`及TRX。新增九例验证取消/确认、旧清单与标记、主动编辑后的明确放弃、恢复保存策略，以及默认按钮/Esc/关闭行为。
- 构建0警告/0错误、3.22秒，`discard-exit-build.log`。实际App54项全部通过、exit0，`discard-exit-app/report.json`；`discard-snapshot`与`discard-startup`各有失败工作台、默认确认框和滚动到底的紧凑确认框PNG。实际点击事件走产品按钮和真实模态窗口，无测试委托替代确认框。
- 完整回归exit0：Unit192 PASS、Integration512 PASS+1 SKIP，共704 PASS、0 FAIL；集成2分49秒。证据`discard-exit-full.log`与`discard-exit-full-trx/`。唯一跳过仍为隔离窗口站剪贴板，不使用日常剪贴板替代。实包验证结果如下。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.33
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.33-win-x64.zip -OutputDirectory artifacts/M8/rc33-package-validation -IncludeM8 -IncludeLanguages
```

打包和验证均exit0。20组385项功能检查通过，另有性能与6秒短测，共22组全部exit0；39份许可文件哈希匹配、3个运行时来自包内。恢复入口54项通过，包含实际失败操作条、模态取消/确认、紧凑布局及旧快照保留。证据`rc33-publish.log`、`rc33-package-validation.log`及`rc33-package-validation/validation.json`。

30热样本覆盖层P95=143.8596ms、采集P95=101.3225ms，含80ms准备等待，不含全局热键、工作台隐藏和录制让路，不能当作端到端延迟。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.33-win-x64.zip`，155,318,046 bytes，SHA256 `97DAB9C00C37A4535EC962B25F59911A27E4C7CC99EFA4759DDA11BAFF075725`。包内文档为构建时快照，最终验证以本报告和外置validation.json为准。504个相对文档链接有效，diff格式检查通过。打包工具产生的无依赖win-x64空锁节点已恢复，无依赖变更。

## 手工与环境门禁

专用配置开启贴图恢复，准备无隐私旧图后制造标记或清单写入失败。正常退出应保留图片且显示操作条。点击放弃后分别按Esc、关闭确认框、点击继续使用，应仍可保存图片；修复存储后重试退出应保存新旧图。再次制造失败，确认放弃后程序应退出，解除故障重启仅恢复此前成功保存的状态，并提示上次未完整保存。不要对唯一数据副本执行故障注入。

确认放弃确实丢弃未另存内容，不宣称保存成功；既有历史队列仍执行清理。慢/挂起存储的取消延迟、系统关机、真实磁盘满/拔盘、物理输入、Win10、混合DPI、干净机及当前候选长稳仍待验证。固定M7[八小时证据](M8-EightHour-2026-11-07.md)不覆盖RC33。下一步继续退出资源清理与慢存储响应审计。
