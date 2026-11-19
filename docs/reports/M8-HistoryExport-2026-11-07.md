# M8：历史导出的取消、文件保护和退出等待（RC40）

基于`f49a934`，开始时Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、生成图、自有WPF窗口、隔离目录和文件锁；未操作用户屏幕或剪贴板，未调用REA或分析商业软件。无新依赖及许可证变化。

## 需求→代码→测试

| 需求 | 代码 | 证据 |
|---|---|---|
| HIS-001、EDT-003 | `HistoryWindow.ExportImageAsync/ExportSelectedAsync`；ImageTransfer.SaveAsync现有原子保存 | `HistoryExportTests`五例：选择取消/关闭、延迟写入取消、PNG/JPEG锁定目标及重试；旧文件、原历史、临时文件与错误分类 |
| APP-002、HIS-001 | `HistoryWindow`受保护操作跟踪和CleanupTask；`WorkbenchWindow.historyWindowCleanup`累积与等待 | `HistoryExportExitTests`两例：当前窗口及已关闭再打开窗口的导出清理；主HWND保持、Dispatcher可用，取消后无新文件；最终顺序补验等待期间录制窗口先完成清理 |
| HIS-001、EDT-003 | `M4Probe.VerifyHistoryDeliveryAsync`扩展导出检查 | 实际App取消、锁定旧文件、成功重试、关闭取消并等待四项；M4总64项 |

决定见[ADR-0055](../ADR/0055-cancel-and-drain-history-exports.md)。取消不是撤销已完成文件替换；底层编码/存储不保证立即中断。此处不改变已有历史数据。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~EditableHistoryIntegrationTests' --logger 'trx;LogFileName=history-export-targeted.trx' --results-directory artifacts/M8/history-export-targeted-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~EditableHistoryIntegrationTests' --logger 'trx;LogFileName=history-export-verified.trx' --results-directory artifacts/M8/history-export-verified-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$exportProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/history-export-app2' -WindowStyle Hidden -PassThru
$exportProbe.WaitForExit(); $exportProbe.Refresh(); $exportProbe.ExitCode
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --filter 'FullyQualifiedName~EditableBytesCountTowardFavoritesAndEvictionCapacity' --logger 'trx;LogFileName=history-export-capacity.trx' --results-directory artifacts/M8/history-export-capacity-trx
./scripts/Test.ps1 -NoBuild
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=history-export-exit-order.trx' --results-directory artifacts/M8/history-export-exit-order-trx
```

首轮定向117 PASS/2 FAIL、47秒（`artifacts/M8/history-export-targeted.log`及TRX）。两个失败均为锁定目标在当前Windows返回UnauthorizedAccessException，旧文件保留断言已通过，但原提示只提权限。补齐写入提示为权限/只读/文件占用，保留第一次失败证据。

最终定向119 PASS、45秒（`history-export-verified.log`及TRX）。首次构建0警告/0错误、1.23秒（`history-export-build.log`），实际App64项通过，但首次截图尚未渲染反馈更新，不作为错误反馈视觉证据。

首轮完整回归在Unit阶段191 PASS/1 FAIL、6秒停止，Integration未运行。已有容量单测对新旧清单仅留1字节余量却使用实时戳，时间精度变化可改变序列化长度；改为固定相同时间，不放宽容量断言、不修改生产容量规则。定向1 PASS、263ms（`history-export-capacity.log`及TRX）。首轮`history-export-full.log`与TRX保留，其中`not-run-cached-integration.trx`是前次缓存副本，不属于本轮执行证据。

在应用检查截图前等待渲染后，最终构建0警告/0错误、2.38秒（`history-export-build2.log`）；实际App再次64项全部true、exit0（`history-export-app2/m4-probe.json`）。已查看`history-export-app2/history-export-locked.png`，权限/只读/占用反馈完整可见，原历史预览和导出入口保留。修正后的完整回归exit0：Unit192 PASS、6秒，Integration560 PASS+1 SKIP、3分7秒，合计752 PASS、0 FAIL（`history-export-full2.log`及TRX）。唯一跳过为隔离窗口站剪贴板，未使用用户剪贴板替代。此后将历史清理等待移到既有工具关闭流程之后，避免延迟录制清理；最终调整后全部工作台持久化回归73 PASS、26秒（`history-export-exit-order.log`及TRX），新增断言确认导出等待期间录制窗口已清理。最终构建0警告/0错误、1.16秒（`history-export-build3.log`）。完整回归覆盖调整前版本，最后的关闭顺序变化由这73项定向验证及后续实包检查覆盖。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.40
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.40-win-x64.zip -OutputDirectory artifacts/M8/rc40-package-validation -IncludeM8 -IncludeLanguages
```

发布完成，ZIP为155,377,688字节，SHA256：`01AC6AE68E9847D9B63F1C54E8A805FFAB64E82F285C1B31BFA61850D739409A`。解压后的20组功能探针共439项通过，加上性能与6秒稳定性冒烟，共22组子进程exit0；39份许可证文件哈希一致，三个进程均加载包内运行时。证据：`artifacts/M8/rc40-publish.log`、`rc40-package-validation.log`和`rc40-package-validation/validation.json`。

本机2560×1440自有图30次热采样：采集P95=102.8718ms，覆盖层呈现P95=143.8011ms，包含80ms准备等待。冷启动覆盖层221.9062ms；不包含全局热键、工作台隐藏、录制让路和实际选区/复制，不代表完整端到端验收。包内文档为构建时快照，最终结果以本报告和外置validation.json为准。

文档相对链接568个有效，`git -c core.safecrlf=false diff --check`通过。发布仅生成OCR锁文件空RID节点，已核对并恢复，无依赖版本变化。

## 待用户执行

1. 从历史导出PNG/JPEG，在原生保存框取消；原历史和已有目标文件应保留。选择可写目标导出并核对图像。
2. 专用测试目录中锁定一个已有目标文件后导出，确认提示权限/只读/占用，旧文件保持；解锁后可重试，不需重建历史索引。
3. 大图导出等待期间关闭历史窗口，再退出主程序；检查退出等待可响应，尚未完成的保存取消，原文件不被截断。手动关闭后重开历史的情况也应验证。
4. 对原生文件框、慢设备、磁盘满、系统关机、Win10和混合DPI执行环境验收。程序已提交的文件替换不属于可撤销范围。

固定M7八小时证据不覆盖RC40；当前候选长稳及[发布门禁](../RELEASE_GATES.md)仍开放。下一阶段继续其他图像输出入口的取消一致性与核心日用交互验证。
