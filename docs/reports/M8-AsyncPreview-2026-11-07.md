# M8：大区域异步编辑预览 / RC18

2026-11-07，基于RC17 `495f583`。M8继续，完整目标不变。

## 需求 → 代码 → 测试

| 需求 | 实现 | 验证 |
|---|---|---|
| EDT-001/004、NFR-001 | EditorSurface.DrawPreview；AnnotationPreviewRenderer；AnnotationRenderer.PrepareDrawing | AsyncPreviewTests三种取样工具+裁剪/旋转/背景与同步输出逐像素相同；实际4K进程UI心跳 |
| EDT-002/005、T07/T08 | AnnotationDocument.CopyForRendering、版本与代次；取消过时请求、不透明处理中状态 | 快照/草稿点隔离、仅最新请求执行、等待时像素不暴露旧图、撤销恢复 |
| NFR-002 | 每视图一运行一待处理、全局计算槽、闲置STA退出 | 卸载取消/重载、失败后新请求恢复；极限内存与长稳不以这些测试代替 |
| 可复现应用/发行 | PreviewPerformanceProbe、App入口、Validate-Package.ps1 | RC18增加--preview-perf，实际4K两层遮挡与修改后的心跳及六项检查 |

见[ADR-0033](../ADR/0033-asynchronous-editor-preview.md)。没有新增第三方依赖；原始00–12不改动，没有REA、逆向、屏幕/剪贴板上传。仅自造图、自己的窗口和合成截图。

## 命令与结果

Win11 Pro25H2 build26200.9457，2560×1440@100%，SDK10.0.403/runtime10.0.14。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~AsyncPreviewTests --logger 'trx;LogFileName=AsyncPreview.trx' --results-directory artifacts/M8/async-preview-first
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~AsyncPreviewTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=AsyncPreview.trx' --results-directory artifacts/M8/async-preview-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~AsyncPreviewTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=AsyncPreview.trx' --results-directory artifacts/M8/async-preview-final
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--preview-perf','artifacts/M8/async-preview-apphost' -WindowStyle Hidden -PassThru
$p.WaitForExit()
./scripts/Test.ps1 -NoBuild
```

- 首次构建0警告/0错误，2.34秒，async-preview-build.log。
- 首次新测试 **6 PASS/2 FAIL**，2秒。失败是RenderTargetBitmap直接取画布(0,0)落在布局偏移外，得到透明像素；改用VisualBrush把画布映射到独立目标，保持原不透明像素断言。原日志和TRX保留在async-preview-first，不计通过。
- 修正取样后联合 **76 PASS**，5秒；增加待处理时撤销、错误状态恢复、实际4K进程后联合 **79 PASS**，8秒。原有RC16/17固定哈希、遮挡顺序、透明RGB、输出预算/冻结/PNG回读均保留。
- 新11例覆盖Mosaic/Blur/Magnify、画幅变换、跨STA缓存重用、快照隔离、运行与待处理请求被替换、失败恢复、真实Window中的正常完成/卸载重载/撤销、故障提示及实际App。
- 实际源码App **exit0、6项true、passed=true**；原始JSON和四张PNG在artifacts/M8/async-preview-apphost。已查看cold-pending和cold-ready：画布处理中不透明、文字可见、工具栏保留，完成后显示真实合成内容。
- 3840×2160自有图两层全图遮挡，首次ready=625.8809ms、等待期间22次UI心跳、最大间隔70.8437ms；修改后ready=556.4997ms、21次心跳、最大间隔33.6223ms。请求16ms心跳间隔，计时包含调度和自有窗口PNG渲染；证明等待期间UI有进展，不能当作物理输入延迟、P95或完整截图链路验收。
- 最终构建 **0警告/0错误**，1.20秒，async-preview-final-build.log。完整 **523 PASS+1 SKIP**：Unit165 PASS（4秒）、Integration358 PASS/0 FAIL/1 SKIP（2分31秒）；日志及两份TRX独立保存在async-preview-full。唯一跳过仍是隔离剪贴板窗口站不可用，不计通过。RC18实际包已验证，见下。

## 待验与下一步

用自有4K图叠加马赛克/模糊/放大，等待时拖动、修改、撤销、重做，确认旧内容不会回闪；快速换图、关闭并重新打开，再测试文字、输入法、不同缩放和多屏DPI。故障时应保持可撤销/可换图，不能把失败视为完成。未执行的真实输入/设备场景仍待用户在对应测试环境验证。

当前后台化仅覆盖大区域预览；同步导出及最终呈现仍可能阻塞。后台缓存可能增加总内存，尚未完成极限压力、当前RC18八小时或所有FR验收。下一步接入异步输出，同时保持快照版本、取消、旧结果不更新当前历史的约束。

## 实际RC18解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.18
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.18-win-x64.zip -OutputDirectory artifacts/M8/rc18-package-validation -IncludeM8 -IncludeLanguages
```

ZIP `artifacts/packages/SnapFusion-0.8.0-rc.18-win-x64.zip`，**155,132,683 bytes**，SHA256 **53497A7EB5FD0AE3AF23505F58E7AA5EB57CD03E4AA6EA22F7BF2606DD8B7A32**。ZIP内文档为构建时快照，仓库本报告补齐构建后结果；不改写已验证ZIP。

十一组 **182项通过**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理/后台预览＝19/11/21/44/10/11/5/17/19/19/6，全部进程exit0。39许可证文件哈希一致、3个coreclr来自包内；验证中清空DOTNET_ROOT/X64并限制PATH。原始validation.json、各探针报告及rc18-package-validation.log保留。

实包4K预览首次550.2701ms，等待期间20次UI心跳、最大间隔47.7399ms；修改后484.8854ms、18次心跳、最大间隔34.5187ms。只证明指定自有图的合成等待期间UI继续调度，不等同于真实输入延迟或所有操作无阻塞。另有30热样本覆盖层P95 **162.4976ms**（含80ms准备，不含全局热键/真实剪贴板）；6秒负载通过，eightHourEvidence=false。

09:26:58核对固定长测PID38900仍存活、启动时间04:50:35、Responding=true。09:26:57报告负载16520.5528秒、1608轮、268次worker、20贴图、outcome=running、eightHourEvidence=false，最大轮次间隔10.9109秒。该进程仍是固定M7 `20d9594`，不包含RC18，不作为本候选长稳证据。继续运行，未重启。M8及完整FR/设备/人工门禁保持未完成。
