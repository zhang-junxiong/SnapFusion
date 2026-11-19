# M8：嵌套消息循环中的输出清理（RC44）

基于`76e06a6`，开始时Git工作树干净。当前Windows 11、项目内.NET 10 SDK；生成图、自有WPF窗口、真实本地QR/对比worker及隔离目录。无用户剪贴板/屏幕内容、REA/商业软件分析及新增依赖。

## 需求→代码→测试

| 需求 | 实现 | 证据 |
|---|---|---|
| APP-002、AUX-001 | RegisteredUiOperation.Start、AdvancedToolsWindow.StartOperationAsync | QrPickerNestedDispatcher…及OwnedPickerNestedDispatcher…二维码分支；M4新一项 |
| APP-002、CMP-002 | RegisteredUiOperation.Start、ComparisonWindow.Run | DifferencePickerNestedDispatcher…及OwnedPickerNestedDispatcher…对比分支；M7新一项 |
| APP-002、HIS-001 | RegisteredUiOperation.Start、HistoryWindow.GuardAsync | HistorySynchronousCommandNestedDispatcher…直接验证同步命令注册 |
| APP-002、EDT-003、PIN-002 | RC43既有TrackOutputAsync，无生产修改 | OwnedPickerNestedDispatcher…贴图分支，主窗口等待控制验证 |

六例均在`NestedOutputCleanupTests.cs`。决定及对旧假设的纠正见[ADR-0059](../ADR/0059-register-operations-before-nested-message-loops.md)。已在ADR-0055/0056/0057追加更正，不抹去原测试记录。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~NestedDispatcher' --logger 'trx;LogFileName=nested-cleanup-red.trx' --results-directory artifacts/M8/nested-cleanup-red-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~NestedDispatcher' --logger 'trx;LogFileName=nested-cleanup-green.trx' --results-directory artifacts/M8/nested-cleanup-green-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~ComparisonTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=nested-cleanup-targeted.trx' --results-directory artifacts/M8/nested-cleanup-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$m4Nested=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/nested-cleanup-m4' -WindowStyle Hidden -PassThru
$m4Nested.WaitForExit(); $m4Nested.Refresh(); $m4Nested.ExitCode
$m7Nested=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m7-poc','artifacts/M8/nested-cleanup-m7' -WindowStyle Hidden -PassThru
$m7Nested.WaitForExit(); $m7Nested.Refresh(); $m7Nested.ExitCode
./scripts/Test.ps1 -NoBuild
```

未修改生产代码时3 FAIL、0 PASS、2秒（`artifacts/M8/nested-cleanup-red.log`及TRX），三例都观察到选择/命令回调返回前CleanupTask已经完成，保留反例证据。修复后3 PASS、2秒（`nested-cleanup-green.log`及TRX）。随后补三例主窗口验证，定向172 PASS、0 FAIL、1分32秒（`nested-cleanup-targeted.log`及TRX）。

构建0警告/0错误、2.34秒（`nested-cleanup-build.log`）。M4实际App69项、M7实际App24项全部true且exit0（`nested-cleanup-m4/m4-probe.json`、`nested-cleanup-m7/report.json`）。完整回归exit0：Unit192 PASS、5秒；Integration590 PASS+1 SKIP、3分22秒；合计782 PASS、0 FAIL（`nested-cleanup-full.log`及`nested-cleanup-full-trx`）。唯一跳过为隔离窗口站剪贴板测试，未使用用户剪贴板替代。603个文档相对链接有效，`git -c core.safecrlf=false diff --check`通过。

## 实包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.44
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.44-win-x64.zip -OutputDirectory artifacts/M8/rc44-package-validation -IncludeM8 -IncludeLanguages
```

发布及解压验证exit0。ZIP为155,411,046字节，SHA256：`426FADBF167A79382B737F67757D169C2CA5F31F7C3A88B6E108AF448B15DFE3`。20组功能探针共453项通过；加上性能与6秒稳定性冒烟，22组子进程均exit0。39份许可证文件哈希一致，三个进程均加载包内运行时。证据：`artifacts/M8/rc44-publish.log`、`rc44-package-validation.log`、`rc44-package-validation/validation.json`。发布产生的OCR锁文件空RID节点已核对恢复，无依赖版本变化。

本机2560×1440自有图30热样本：采集P95=102.5829ms，覆盖层呈现P95=143.8367ms，包含80ms准备等待；冷样本覆盖层209.395ms。不包含全局热键、工作台隐藏、录制让路及选区/复制，不代表完整端到端验收。

包内文档为构建时快照，最终证据以本报告和外置validation.json为准。

## 待用户执行

1. 用生成或非敏感测试图，在二维码/对比/历史保存框仍打开时触发关闭或退出，确认没有提前完成退出或继续发布文件。取消/返回后再次操作应正常。
2. 验证主窗口退出期间的对话框焦点、取消按钮及窗口关闭顺序；覆盖托盘退出、系统关机提示等实际交互。
3. 本轮DispatcherFrame测试不是原生保存框手工验收。Win10、多屏混合DPI、真实键鼠/剪贴板、慢设备和当前候选长稳仍待验；固定M7八小时证据不覆盖RC44。

下一阶段验证问题附件保存框的同类任务登记风险，并继续核对其他模态操作和退出交互，整体[发布门禁](../RELEASE_GATES.md)开放，M8尚未完成。
