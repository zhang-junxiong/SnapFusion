# M8：问题附件保存与退出清理（RC45）

基于`b994126`，开始时Git工作树干净。当前Windows 11、项目内.NET 10 SDK；生成图、自有WPF窗口、隔离目录及文件锁。没有用户屏幕/剪贴板内容，未启动真实屏幕录制，未调用REA或分析商业软件，无新增依赖及许可证变化。

## 需求→代码→测试

| 需求 | 实现 | 证据 |
|---|---|---|
| APP-002、QA-001 | BugAttachmentWindow.SaveToAsync/SaveArchiveAsync、RegisteredUiOperation | AttachmentOutputTests：嵌套消息、重入拒绝、保存框取消/失败、目标占用与重试、取消/关闭写入；旧ZIP、备注、选项和清理任务 |
| APP-002、NFR-004 | Workbench.FinishExitAsync先请求附件关闭，录制/长截图结束后等待附件 | 同文件中AttachmentExportCleanupCannotDelayRecordingCloseDuringExit、AttachmentNestedPickerKeepsMainWindowUntilPickerReturns |
| QA-001 | M7Probe附件输出检查，BugAttachmentExport既有原子ZIP路径 | 新增四项实际App检查，总28项；默认ZIP三文件、无环境JSON；占用目标和嵌套关闭 |

新增九例。决定见[ADR-0060](../ADR/0060-attachment-save-registration-and-exit-order.md)。文件选择通过受控回调验证，ZIP写入调用真实BugAttachmentExport；原生系统文件框仍待人工测试。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~AttachmentPicker|FullyQualifiedName~AttachmentExportCleanupCannotDelay' --logger 'trx;LogFileName=attachment-output-red.trx' --results-directory artifacts/M8/attachment-output-red-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~AttachmentPicker|FullyQualifiedName~AttachmentExportCleanupCannotDelay' --logger 'trx;LogFileName=attachment-output-green.trx' --results-directory artifacts/M8/attachment-output-green-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~BugAttachmentTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=attachment-output-targeted.trx' --results-directory artifacts/M8/attachment-output-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$attachmentProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m7-poc','artifacts/M8/attachment-output-app' -WindowStyle Hidden -PassThru
$attachmentProbe.WaitForExit(); $attachmentProbe.Refresh(); $attachmentProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

提取可注入选择/写入入口、保留旧任务登记时机后，首次3 FAIL、0 PASS、1秒（`artifacts/M8/attachment-output-red.log`及TRX）。三个缺陷均有反例。首次修复复验2 PASS/1 FAIL、1秒（`attachment-output-green.log`及TRX，文件名不代表通过），余下失败为过早断言录制关闭；改成在附件写入仍阻塞时限时等待录制实际关闭后再验证，未移除或放宽附件不得阻塞录制的条件。

补齐九例后，定向104 PASS、0 FAIL、39秒（`attachment-output-targeted.log`及TRX）。构建0警告/0错误、2.42秒（`attachment-output-build.log`）。实际App28项全部true、exit0（`attachment-output-app/report.json`）。已查看`attachment-output-app/07-attachment-locked.png`：截图、备注、未勾选环境信息、三文件清单、占用/只读/空间提示和重试入口可见。

完整回归exit0：Unit192 PASS、6秒；Integration599 PASS+1 SKIP、3分24秒；合计791 PASS、0 FAIL（`attachment-output-full.log`及`attachment-output-full-trx`）。唯一跳过为隔离窗口站剪贴板，未使用用户剪贴板替代。611个文档相对链接有效，`git -c core.safecrlf=false diff --check`通过。

## 实包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.45
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.45-win-x64.zip -OutputDirectory artifacts/M8/rc45-package-validation -IncludeM8 -IncludeLanguages
```

发布与实包验证命令均完成。`rc45-package-validation/validation.json`记录22个子进程全部exit0，其中20组功能检查457项全部通过，另有性能和6秒稳定性冒烟；39份许可文件哈希一致，三个运行时均来自包内。ZIP155,417,759 bytes，SHA256 `601AFC2A7056A339F4C20E49BDB2DD029F835E885E87C63C4D856456BCB4FAFD`。热采集P95=100.2265ms，热覆盖层P95=143.8670ms，冷覆盖层215.6808ms；范围仍不含全局热键、工作台隐藏和录制让路，不能作为完整端到端验收。日志为`rc45-publish.log`、`rc45-package-validation.log`。包内文档为构建时快照，最终证据以本报告和外置validation.json为准。

## 待用户执行

1. 用非敏感测试图和备注打开问题附件，不勾环境信息导出ZIP并检查三个文件；勾选后确认仅加入说明中的三项环境字段。
2. 取消保存框，再次导出；对被占用目标导出后核对旧文件，解锁后重试，确认备注和选项保留。
3. 保存等待时取消/关闭附件，或在原生保存框仍打开时退出主程序，确认没有提前结束清理或发布新附件。已经完成的替换不能撤销。
4. 专用测试环境中检查录制与附件同时进行时的退出顺序，确认录制先结束；本轮自动化仅打开录制窗口，未开始录屏。
5. 原生对话框、Win10/混合DPI、慢设备、磁盘满及当前候选长稳仍待验；固定M7八小时证据不覆盖RC45。

下一阶段验证截图触发至选区呈现的完整应用流程，补齐现有性能片段未覆盖的工作台隐藏和触发路径，整体[发布门禁](../RELEASE_GATES.md)开放，M8尚未完成。
