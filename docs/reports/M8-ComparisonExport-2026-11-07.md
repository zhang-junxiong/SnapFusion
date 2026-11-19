# M8：图片对比导出取消与退出清理（RC42）

基于`28a5a8a`，开始时Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、真实本地对比worker、自有WPF窗口、生成图、文件锁和隔离目录。没有用户剪贴板/屏幕内容，没有REA或商业软件分析，无新增依赖及许可证变化。

## 需求→代码→测试

| 需求 | 代码 | 证据 |
|---|---|---|
| CMP-002 | ComparisonWindow.SaveDifferenceAsync/SaveDifferenceToAsync、ExportDifferenceAsync、ImageTransfer.SaveAsync | ComparisonExportTests五例：保存框取消/关闭，取消按钮/关闭时延迟写入，锁定目标与重试；源句柄释放及原文件/预览保护 |
| APP-002、NFR-004 | ComparisonWindow.Run/CleanupAsync；Workbench.comparisonWindowCleanup和退出顺序 | ComparisonExportExitTests两例：当前及已关闭重开窗口，主HWND保持、录制窗口先清理、取消后无输出 |
| CMP-002 | M7Probe导出检查 | 四项实际App检查，总23项；既有全分辨率像素、A/B保护和重复运行检查继续保留 |

决定见[ADR-0057](../ADR/0057-cancel-and-drain-comparison-exports.md)。取消覆盖尚未提交的输出，不撤销已经完成的文件替换；编码/存储可能延长清理等待。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ComparisonTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=comparison-export-targeted.trx' --results-directory artifacts/M8/comparison-export-targeted-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ComparisonTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=comparison-export-verified.trx' --results-directory artifacts/M8/comparison-export-verified-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$comparisonProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m7-poc','artifacts/M8/comparison-export-app' -WindowStyle Hidden -PassThru
$comparisonProbe.WaitForExit(); $comparisonProbe.Refresh(); $comparisonProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

首次定向在编译阶段被xUnit1051拦截：ExportDifferenceAsync新增取消参数后，旧测试调用未传测试取消令牌。测试未运行，保留`artifacts/M8/comparison-export-targeted.log`，不作为通过证据；修正所有对应调用后定向93 PASS、0 FAIL、57秒（`comparison-export-verified.log`及TRX）。

随后加入四项App检查，构建0警告/0错误、2.38秒（`comparison-export-build.log`）。实际App23项全部true、exit0（`comparison-export-app/report.json`）。已查看`comparison-export-app/06-export-locked.png`：两图对比预览、保存入口、错误和重试说明可见；截图仅包含自有生成图。

完整回归exit0：Unit192 PASS、6秒；Integration574 PASS+1 SKIP、3分13秒；合计766 PASS、0 FAIL（`comparison-export-full.log`及`comparison-export-full-trx`）。唯一跳过为隔离窗口站剪贴板测试，未使用用户剪贴板替代。584个文档相对链接有效，`git -c core.safecrlf=false diff --check`通过。

## 实包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.42
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.42-win-x64.zip -OutputDirectory artifacts/M8/rc42-package-validation -IncludeM8 -IncludeLanguages
```

发布及解压验证exit0。ZIP为155,392,896字节，SHA256：`961CA31C1642389513E8CAA39B42FE7F7979CC0FFB0FEFE05C23174B64FBF52F`。20组功能探针共447项通过；加上性能与6秒稳定性冒烟，22组子进程均exit0。39份许可证文件哈希一致，三个进程加载包内运行时。证据：`artifacts/M8/rc42-publish.log`、`rc42-package-validation.log`、`rc42-package-validation/validation.json`。发布产生的OCR锁文件空RID节点已核对恢复，无依赖版本变化。

本机2560×1440自有图30热样本：采集P95=102.0217ms，覆盖层呈现P95=140.7297ms，包含80ms准备等待；冷样本覆盖层215.6896ms。不包含全局热键、工作台隐藏、录制让路及选区/复制，不能替代完整端到端性能验收。

包内文档为构建时快照，最终结果以本报告和外置validation.json为准。

## 待用户执行

1. 打开A/B图片并完成对比，取消保存框后确认预览和参数保留，再保存并回读原分辨率差异PNG。
2. 导出较大图像时点击“取消导出”；核对旧目标文件、A/B源文件完整，可再次保存。若已完成文件替换，取消不撤销它。
3. 保存时关闭对比窗口、重新打开后再次保存，再退出工作台；确认清理等待仍有响应，录制窗口先结束。使用专用测试目录验证被占用目标和解除占用重试。
4. 原生对话框、慢设备、磁盘满、Win10、多屏混合DPI及当前候选八小时长稳仍待验。固定M7八小时证据不覆盖RC42。

下一阶段转回核心贴图的独立保存路径，检查退出时后台写入是否完整等待，并继续日用一致性验证。整体[发布门禁](../RELEASE_GATES.md)开放，M8尚未完成。
