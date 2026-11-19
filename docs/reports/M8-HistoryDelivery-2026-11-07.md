# M8：历史交付错误指引与重试（RC39）

基于`9ae3b1c`，修改前Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、自有WPF窗口、生成图和隔离目录；无用户屏幕/剪贴板操作、全局输入注入、REA调用或商业软件分析。无新第三方依赖或许可证变化。

## 需求→代码→测试

| 需求 | 代码 | 证据 |
|---|---|---|
| HIS-001、PIN-001 | `HistoryWindow.Deliver`区分成功读取后的贴图接收方故障 | `HistoryPinCapacityFailureGivesTheCorrectRecoveryAndPreservesRecord`：真实容量1，原贴图/预览/PNG保留，释放容量后重试成功 |
| HIS-001、EDT-003 | 打开编辑、原图与标注恢复使用相同交付边界，取消与异常保留选择 | `HistoryEditorDeliveryFailureOrCancellationKeepsSelectionAndCanRetry`三例（取消为接收方抛出OperationCanceledException）；不泄露异常中的私有文本 |
| APP-001 | `SafeDiagnosticsLog`追加固定`HistoryDeliveryFailed`事件 | 检查交付异常不记录成HistoryReadFailed，不记录异常内容；M3安全回归 |
| HIS-001、PIN-001 | `M4Probe.VerifyHistoryDeliveryAsync` | 新增容量反馈、历史保留、释放重试、诊断分类四项；M4入口共60项 |

决定见[ADR-0054](../ADR/0054-separate-history-read-and-delivery-failures.md)。原历史不删除或重写。读取损坏仍提示检查本地历史；容量/接收方故障不再建议重建健康索引。导出写入错误分类未包含在本次三个交付入口中。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HistoryPinCapacityFailure|FullyQualifiedName~HistoryEditorDeliveryFailure' --logger 'trx;LogFileName=history-delivery-before.trx' --results-directory artifacts/M8/history-delivery-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~EditableHistoryIntegrationTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~M3SecurityTests' --logger 'trx;LogFileName=history-delivery-targeted.trx' --results-directory artifacts/M8/history-delivery-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$historyProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/history-delivery-app' -WindowStyle Hidden -PassThru
$historyProbe.WaitForExit(); $historyProbe.Refresh(); $historyProbe.ExitCode
./scripts/Test.ps1 -NoBuild
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ActualAppProcessKeepsCaptureAndPinsAliveAcrossWorkerFailureCancellationAndTimeout' --logger 'trx;LogFileName=history-delivery-repeat.trx' --results-directory artifacts/M8/history-delivery-repeat-trx
```

修改前4 FAIL、2秒（`artifacts/M8/history-delivery-before.log`及TRX）；修改后定向121 PASS、48秒（`history-delivery-targeted.log`及TRX）。随后新增应用检查首次构建失败CS4007：Span比较表达式跨await，未启动应用；保留`history-delivery-build.log`。把异步读取与比较分开后，第二次构建0警告/0错误、2.20秒（`history-delivery-build2.log`）。实际App60项全部true、exit0（`history-delivery-app/m4-probe.json`）。已查看`history-pin-capacity.png`：生成图与选择仍在，容量恢复提示可见，操作按钮未丢失。

首轮完整回归Unit192 PASS、Integration552 PASS/1 FAIL/1 SKIP（3分8秒）。失败为应用检查夹具复用目录：连续第二次启动产生第二条历史，等待唯一条目的条件超时；`history-delivery-full.log`、TRX及`history-delivery-full-app-failed.json`已保留。改为每次检查独立子目录后，连续启动回归1 PASS、12秒（内部两次实际App均60项通过，`history-delivery-repeat.log`及TRX）。最终构建0警告/0错误、1.25秒（`history-delivery-build3.log`）。最终完整回归exit0：Unit192 PASS、5秒，Integration553 PASS+1 SKIP、3分2秒，合计745 PASS、0 FAIL。唯一跳过仍为隔离窗口站剪贴板创建，未使用用户剪贴板替代。证据`history-delivery-full2.log`及`history-delivery-full2-trx/`。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.39
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.39-win-x64.zip -OutputDirectory artifacts/M8/rc39-package-validation -IncludeM8 -IncludeLanguages
```

打包与实包验证均exit0：20组435项功能检查通过，另有性能和6秒短测，共22组全部exit0；M4入口60项与恢复入口92项通过。39份许可文件哈希匹配，三个运行时来自包内。证据`rc39-publish.log`、`rc39-package-validation.log`及`rc39-package-validation/validation.json`。

30热样本覆盖层P95=140.7224ms、采集P95=102.9326ms，含80ms准备等待，不含全局热键、工作台隐藏、录制让路和实际选区/复制，不是完整端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.39-win-x64.zip`，155,368,394 bytes，SHA256 `41F8B4921C47B992DC89394461964A6664631FECF831A23C7A3C35AE1C7C1154`。559个相对文档链接有效，diff格式检查通过；打包产生的无依赖win-x64空锁节点已恢复，无依赖变化。

包内文档为构建时快照，最终结果以本报告和外置validation.json为准。

## 待用户执行

1. 专用配置中将贴图数量或面积达到限制，从历史再点击“贴图”。应提示关闭部分贴图，不能误导重建索引；原历史图片、标签和选择应保留。关闭部分贴图后重试。
2. 有未输出标注时从历史打开或恢复原图，在原生替换确认中取消；检查当前编辑器与历史记录仍在，再次明确确认后才替换。
3. 使用专用损坏图片测试读取失败，确认与交付限制的反馈有区别，其他健康记录仍能打开。原生文件导出、磁盘空间/占用、真实键鼠、混合DPI与Win10仍需复核。

固定M7八小时证据不覆盖RC39；当前候选长稳及[发布门禁](../RELEASE_GATES.md)保持开放。下一阶段继续历史导出错误分类、取消与已有文件保护，以及日常截图/贴图操作。
