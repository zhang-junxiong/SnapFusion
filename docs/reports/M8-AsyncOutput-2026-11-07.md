# M8：异步合成输出 / RC19

2026-11-07，基于RC18 `19e1b18`。M8仍在进行，目标保持完整。

## 需求 → 代码 → 测试

| 需求 | 实现 | 验证 |
|---|---|---|
| EDT-003/005、T09/T10 | EditorView.ExportAsync、AnnotationRenderThread、WorkbenchWindow.OutputCurrentAsync | AsyncOutputTests三工具像素一致；保存/复制/贴图等待时修改或换会话不确认/不写当前历史；旧WorkbenchPersistenceTests改为等待实际完成 |
| PIN-001、T11 | PinCurrentAsync固定输出像素与原点 | 队列等待后实际贴图像素符合原快照；实际App取消后可重新贴图 |
| EDT-003、NFR-001 | ImageTransfer异步PNG编码/SaveAsync、UI线程双格式提交、取消检查点 | ImageCopyCancellationTests、ImageExportTests；新异步文件回读/已有文件保留；4K程序心跳 |
| 生命周期/故障恢复 | 取消输出按钮、关闭取消、禁止重复合成、迟到成功语义 | 取消/关闭无写入、成功后的取消不撤销确认、恢复输出；M3/M4/M7等待真正任务结束 |

见[ADR-0034](../ADR/0034-asynchronous-output-snapshots.md)。无新增依赖，00–12基线不改动，没有REA/逆向分析。测试只使用自造图和自有窗口，不读写用户剪贴板。

## 命令与结果

Win11 Pro25H2 build26200.9457，2560×1440@100%，SDK10.0.403/runtime10.0.14。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ImageCopyCancellationTests|FullyQualifiedName~ImageExportTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~AsyncPreviewTests' --logger 'trx;LogFileName=AsyncOutput.trx' --results-directory artifacts/M8/async-output-existing
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ImageCopyCancellationTests|FullyQualifiedName~ImageExportTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~AsyncPreviewTests' --logger 'trx;LogFileName=AsyncOutput.trx' --results-directory artifacts/M8/async-output-existing-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~AsyncOutputTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ImageCopyCancellationTests|FullyQualifiedName~ImageExportTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~AsyncPreviewTests' --logger 'trx;LogFileName=AsyncOutput.trx' --results-directory artifacts/M8/async-output-final-targeted
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/async-output-m4' -WindowStyle Hidden -PassThru
$p.WaitForExit()
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--output-perf','artifacts/M8/async-output-final-apphost' -WindowStyle Hidden -PassThru
$p.WaitForExit()
./scripts/Test.ps1 -NoBuild
```

- 初次构建因两处旧测试未传入新增CancellationToken而被xUnit1051阻止，日志async-output-build.log；已让相关测试遵守测试取消，没有关闭分析器。一次针对错误旧文本的补丁匹配失败，未改变文件，随后按实际行修正。
- 首次原有定向回归 **41 PASS/6 FAIL**（16秒）。失败来自贴图按钮旧测试仍假设同步完成；保留所有断言，改为等待实际PendingCommand后 **47 PASS/0 FAIL**（17秒）。日志/TRX分别在async-output-existing和existing-fixed。
- 新10例后联合 **57 PASS**（20秒）；再补充保存/复制/贴图三种操作的换会话情况，新13例后联合 **60 PASS**（21秒），async-output-targeted和final-targeted保留。实际M4进程exit0，44项通过，async-output-m4/m4-probe.json。
- 实际程序新探针第一次构建暴露DataObject.GetData可空类型四条错误，async-output-app-build.log；改为明确类型检查后构建/运行通过。首次程序9项true，保存1123.9332ms/复制准备1103.4020ms，各44次UI心跳。
- 首次诊断截图遗漏宿主窗口底色，透明背景在查看器显示为黑色；补绘窗口底色后重新运行到新目录，不覆盖证据。已查看最终save-pending.png：进度文字、禁用的输出按钮、可用的取消按钮、截图/编辑入口均清晰，布局保持。
- 最终构建 **0警告/0错误**，1.57秒，async-output-final-build.log。最终实际源码App **exit0、9项true、passed=true**，async-output-final-apphost；完整回归 **536 PASS+1 SKIP**：Unit165 PASS（4秒）、Integration371 PASS/0 FAIL/1 SKIP（2分35秒）；日志及两份独立TRX在async-output-full。唯一跳过仍为隔离剪贴板窗口站不可用，不计通过；RC19实际包已验证，见下。

最终4K自有图双层遮挡：保存完成1071.8308ms，42次等待中UI心跳、最大间隔54.5944ms；复制准备1097.8980ms，43次心跳、最大间隔49.1029ms。保存文件的PNG SHA256与同步参考相同；复制拦截器检查PNG字节、Bitmap尺寸、持久格式和UI线程。取消后未进入输出回调，随后实际创建自有128×96贴图。

16ms心跳请求间隔，计时包含合成、编码、文件刷新或双格式准备，以及同步诊断截图成本；参考生成在计时外。没有真实系统剪贴板提交、原生保存对话框或物理输入，不把上述单次样本当作P95或T09验收。

## 后续与待人工验证

用自有大图实际点击保存/复制/贴图，等待中编辑、换图、取消和关闭；确认输出仍是点击时版本，当前新编辑仍需保存，旧结果不更新新历史。在专用可覆盖测试剪贴板中验证PNG/Bitmap粘贴到常用应用，测试占用重试、取消和已成功提交后的反馈。保存另测PNG/JPEG、原生覆盖确认、低空间/锁定文件；取消不应覆盖原目标，已完成写入不会被撤销。

同步文件导入、原生操作自身的短时不可中断段、总内存与当前候选长稳仍待推进；Windows10、多屏DPI、真实输入与完整FR门禁不关闭。

## RC19实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.19
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.19-win-x64.zip -OutputDirectory artifacts/M8/rc19-package-validation -IncludeM8 -IncludeLanguages
```

ZIP `artifacts/packages/SnapFusion-0.8.0-rc.19-win-x64.zip`，**155,150,669 bytes**，SHA256 **76EE8C42EAA913C8EBC9323BD57ABFB15A9A56D8FA813A86A05EB930F688D95A**。ZIP内文档为构建时快照，本仓库报告补齐构建后验证；不改写已经检验的ZIP。

十二组 **191项通过**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理/后台预览/异步输出＝19/11/21/44/10/11/5/17/19/19/6/9，全部exit0。39许可证文件哈希一致，三个coreclr均来自包内，验证时清空DOTNET_ROOT/X64并限制PATH。validation.json、各报告和rc19-package-validation.log保留。

实包4K保存1084.4822ms，期间41次UI心跳、最大间隔71.9188ms；复制准备1101.1936ms，44次心跳、最大间隔49.2931ms。九项输出检查均true；仍是拦截剪贴板提交的指定输入诊断，不替代真实T09。30热样本覆盖层P95 **156.2872ms**（含80ms准备，不含全局热键、工作台隐藏和实际剪贴板）；6秒负载通过，eightHourEvidence=false。

09:48:53核对固定长测PID38900仍存活，报告09:48:52的负载17836.2268秒、1736轮、290次worker、20贴图，outcome=running、eightHourEvidence=false，最大轮次间隔10.9109秒。该进程使用固定M7 `20d9594`运行目录，不包含RC19，不能作为本候选长稳证据。保持运行，M8和全部设备/人工/完整FR门禁不关闭。
