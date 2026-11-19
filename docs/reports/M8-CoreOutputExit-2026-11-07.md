# M8：核心贴图与编辑器输出退出清理（RC43）

基于`b6019da`，开始时Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、生成图、自有WPF窗口和隔离目录。没有读取用户屏幕或使用用户剪贴板，没有REA/商业软件分析，无新增依赖及许可证变化。

## 需求→代码→测试

| 需求 | 实现 | 证据 |
|---|---|---|
| EDT-003、PIN-002 | Workbench.SavePinnedImageAsync/CopyPinnedImageAsync/RunPinOutputAsync、SaveImageAsync | CoreOutputExitTests中保存框取消/重入退出、PNG/JPEG占用与重试；旧文件、贴图、编辑器和历史保持 |
| APP-002、EDT-003 | TrackOutputAsync/pendingOutputs、RunCurrentOutputAsync、FreezeExitInteractions/FinishExitAsync | 四类保存/复制在退出中取消和排空；并行输出逐个排空；主HWND保持和录制先结束；退出快照失败后新保存可用 |
| EDT-003、PIN-002 | OutputPerformanceProbe | 新四项：取消保存、目标占用、解锁重试、核心并行输出退出等待；总13项；既有4K快照/文件回读/Dispatcher活动检查 |

新增10例测试，关键决定见[ADR-0058](../ADR/0058-track-and-drain-core-outputs.md)。保存走真实ImageTransfer.SaveAsync；复制验证为受控回调，不代表真实剪贴板或外部应用粘贴。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~AsyncOutputTests' --logger 'trx;LogFileName=core-output-targeted.trx' --results-directory artifacts/M8/core-output-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$coreProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--output-perf','artifacts/M8/core-output-app' -WindowStyle Hidden -PassThru
$coreProbe.WaitForExit(); $coreProbe.Refresh(); $coreProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

定向144 PASS、0 FAIL、54秒（`artifacts/M8/core-output-targeted.log`及TRX）。构建0警告/0错误、2.27秒（`core-output-build.log`）。实际App13项全部true、exit0（`core-output-app/report.json`）。已查看`core-output-app/pin-save-locked.png`，主界面中图片、写入权限/只读/占用提示及贴图保留重试反馈可见；截图仅包含生成图。

4K两层合成单次样本：保存1075.2734ms，准备双格式复制1093.935ms，期间Dispatcher心跳分别40/42次；最大间隔100.3646/79.2497ms。包含诊断截图开销，不是P95、真实剪贴板或物理输入延迟验收。

完整回归exit0：Unit192 PASS、6秒；Integration584 PASS+1 SKIP、3分24秒；合计776 PASS、0 FAIL（`core-output-full.log`及`core-output-full-trx`）。唯一跳过为隔离窗口站剪贴板测试，没有使用用户剪贴板替代。文档相对链接592个有效，`git -c core.safecrlf=false diff --check`通过。

## 实包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.43
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.43-win-x64.zip -OutputDirectory artifacts/M8/rc43-package-validation -IncludeM8 -IncludeLanguages
```

发布及解压验证exit0。ZIP为155,402,563字节，SHA256：`1D4F001E49F0FBCED664D39DD9C6AB3B61AB328946E041594DC53D1D0F2E5515`。20组功能探针共451项通过；加上性能与6秒稳定性冒烟，22组子进程均exit0。39份许可证文件哈希一致，三个进程均加载包内运行时。证据：`artifacts/M8/rc43-publish.log`、`rc43-package-validation.log`和`rc43-package-validation/validation.json`。发布产生的OCR锁文件空RID节点已核对恢复，无依赖版本变化。

本机2560×1440自有图30热样本：采集P95=102.7602ms，覆盖层呈现P95=140.6751ms，包含80ms准备等待；冷样本覆盖层209.388ms。不包含全局热键、工作台隐藏、录制让路及选区/复制，不能替代完整端到端验收。

包内文档为构建时快照，最终结果以本报告和外置validation.json为准。

## 待用户执行

1. 从贴图右键保存PNG/JPEG，取消保存框后继续使用贴图；对被占用的测试目标保存，确认旧文件完整，解除占用后可重试。
2. 大图保存或复制尚未结束时退出，确认程序等待清理且界面仍响应；检查未完成保存取消、目标不被截断、测试目录无残留临时文件。已完成替换/复制不撤销。
3. 在受控测试目录制造贴图快照保存失败，确认退出取消后贴图仍在，解除失败条件后可重新保存。勿以真实重要资料做故障注入。
4. 实际跨应用PNG/位图粘贴、原生对话框、慢设备/磁盘满、Win10/混合DPI及当前候选长稳仍需验收；固定M7八小时证据不覆盖RC43。

下一阶段补验文件对话框内部消息循环下的退出重入，并继续核对剩余资源退出和日用核心交互。整体[发布门禁](../RELEASE_GATES.md)开放，M8尚未完成。
