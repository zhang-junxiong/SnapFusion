# M8 / RC48–RC49：正常编辑后保存与文件占用恢复

基于`0b419a2`，开始时工作树干净。产品只修改通用文件访问拒绝提示，使其涵盖权限、只读属性和文件占用；原子替换、失败清理和保留图片的逻辑不变。业务修复先进入RC48，随后RC49加入诊断源遮挡校验；无新增第三方依赖。见[ADR-0064](../ADR/0064-file-access-error-and-normal-editor-save.md)。

## 需求→代码→测试

- EDT-003、APP-002、T10/T14 → WorkbenchWindow保存/GuardAsync、UiErrors、ImageTransfer原子输出 → 独立StartupProbe.FileOutput的真实文件框与文件共享故障。
- EDT-002/003、T07/T10 → EditorView裁剪尺寸对话框、旋转、撤销/重做与正常工作台保存 → StartupProbe.EditedOutput独立像素预期。

环境是Windows 11单屏2560×1440@100%。沿用ADR-0063的新建自有默认配置，不触碰已有用户配置。输入为256×160生成图，专用输出路径；历史、自动恢复、热键、启动项关闭，敏感模式开启。App以空参数启动，没有产品诊断入口或内部测试回调替代正常UI。使用UI Automation和自有控件原生消息，不宣称物理输入验收。

## 实际故障及修正

`normal-file-locked-rc47`在真实保存框及覆盖确认之后失败：探针期待“文件读写失败”提示，最终LOCKED_SAVE_FEEDBACK超时。21项已通过，清理留存成功、默认目录不存在。随后核对目标仍为29字节哨兵，临时文件为零；自有配置的脱敏日志实际为ExportFailed、UnauthorizedAccessException、HResult=-2147024891。RC47对此只提示权限不足，不能准确引导用户排查占用。

新文案为“无法访问文件，请检查权限、只读属性和文件是否被占用，也可选择其他位置。”不公开路径或异常堆栈。修复后的源构建`normal-file-locked-source-fixed`36项通过，七个App进程均exit0；helper PID10408 exit0、无超时。文件占用失败时编辑器/贴图保留，旧文件逐字节不变，临时文件清理；释放本轮FileStream后，从真实保存框重试，输出PNG逐像素等于生成源图。

文件故障通过以FileShare.ReadWrite打开本轮目标但不共享删除来注入，不修改ACL、系统权限或用户文件。这使原生文件框可以验证路径，随后原子替换被真实Windows文件共享规则拒绝；不等同磁盘满/ACL拒绝验证。

## 正常编辑输出

从真实“裁剪尺寸…”对话框设置左20、上15、宽120、高80，点击应用并旋转90度，导出80×120PNG。撤销旋转导出120×80；再撤销裁剪导出原256×160；重做两次再次导出80×120。预期像素直接从生成源数组按坐标提取，不复用产品图像变换代码。

`normal-edited-output-source`46项通过，七个App进程均exit0；helper PID36748 exit0、无超时。四次实际保存均逐像素符合预期，原贴图仍为256×160，编辑不会改动已有贴图。旋转与重做后的像素SHA256均为`C18B95B2A72DD3A8C9196BB3DDC754133FF956ED0AAA1DEFBFF5AE1040B8283F`；撤销旋转的裁剪图为`A8C48F3D8B8D3A8EFAA3CBE54A64285A9A105D76423FBD79DB6866118FF1D5F5`。上述两次源验证在升RC48版本号前执行，不能称为已验证RC48实包。

最终探针还对重做后的编辑图执行第二次真实文件占用失败/重试，以覆盖“保存失败不丢当前编辑”；最终候选验证记录在下方后续证据中。

## 已执行命令

```powershell
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc47-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-locked-rc47 -FileOutput
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test-NormalStartup.ps1 -Executable src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-locked-source-fixed -FileOutput -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -OutputDirectory artifacts/M8/normal-edited-output-source -FileOutput
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc48-unit.trx' --results-directory artifacts/M8/rc48-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc48-integration.trx' --results-directory artifacts/M8/rc48-trx -- RunConfiguration.MaxCpuCount=1 RunConfiguration.TreatNoTestsAsError=true
.tools/dotnet/dotnet.exe build tests/SnapFusion.StartupProbe/SnapFusion.StartupProbe.csproj -c Release --no-restore
```

修复构建0警告/错误、4.51秒（`normal-locked-fix-build.log`）；升版本后的完整构建0警告/错误、2.62秒（`rc48-build.log`）。最终探针构建0警告/错误、1.14秒（`rc48-startup-probe-build.log`）。RC48单测192 PASS、6秒（`rc48-unit.log`及TRX）。全量集成656 PASS、1 SKIP、3分44秒，exit0（`rc48-integration.log`及TRX）；合计848 PASS+1 SKIP。隔离窗口站剪贴板测试仍跳过，不计通过。

## 保留门禁

矩形等标注、输入法、物理交互、多屏/混合DPI、磁盘满、ACL权限拒绝、断电和真实剪贴板仍按各自证据范围验收。两次撤销/重做不替代T07十次及所有工具完整验收。固定RC47八小时进程不停止、不重新启动，也不修改其包；RC48只改提示但仍单独记录版本边界。M8与完整FR均未宣布完成。

## RC48最终源码验证

```powershell
./scripts/Test-NormalStartup.ps1 -Executable src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -OutputDirectory artifacts/M8/normal-edited-locked-source-rc48 -FileOutput -NoBuild
```

最终源构建正常入口52项通过：新增编辑后的文件占用失败、旧目标保留、临时文件清理、释放后重试输出80×120且所有像素与预期一致。`normal-edited-locked-source-rc48/report.json` failure=null、archived=true、默认目录不存在；helper PID16892 exit0、无超时，2026-11-07T10:47:39Z完成。七个App进程均正常退出。随后候选包验证结果见文末；此前源码证据不冒称实包结果。

## RC48包验证失败与RC49探针校正

`./scripts/Publish.ps1 -Version 0.8.0-rc.48`已生成155,487,770字节ZIP，SHA256为`EF65CD8AB7361A4B7D0109309565654557CC900376CC8BA3235F1741E8362B40`。包验证命令`./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.48-win-x64.zip -OutputDirectory artifacts/M8/rc48-package-validation -IncludeM8 -IncludeLanguages`在M7的28项通过后，M6的core-capture-survives-recording-interruption颜色断言失败；核心让路287.57ms及此前16项通过。RC48包未通过整体验证，不作为已验证交付包。

未覆盖原包或失败证据。固定包独立`--m6-poc`复现于`rc48-m6-repeat`，进程PID32152 exit1。新增只读观测后的源码运行`rc48-m6-observed-source`读取到211,120,101颜色；`rc48-m6-source-layer`、`rc48-m6-native-observation`、`rc48-m6-native-layer`、`rc48-m6-immediate`继续失败，但证实采样点属于长测PID40448。源窗口WPF Topmost为true时，实际原生extendedStyle仍为262144、没有置顶位；原生SetWindowPos返回成功也未改变此状态。未证明这一置顶请求未生效的底层原因，不声称已修复系统层级行为。

参考微软[SetWindowPos](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)公开文档排查；随后停止依赖激活或置顶请求作为可见性证明。仅在M6探针最终采样前，把自有生成源移至主工作区右下侧，读取真实原生矩形，新增WindowFromPoint所属PID检查，再用GDI核对中心像素。没有移动、隐藏或停止长测窗口，也没有修改截图提供者。

`rc48-m6-source-position`19项通过，PID41544 exit0、无超时；移动前命中40448，移动后命中41544，像素精确为30,190,70,255，核心让路284.2605ms。此修正作为RC49发布，保留额外的源位置/进程/像素观测，失败时仍明确失败而不跳过颜色检查。RC49完整构建0警告/错误、3.30秒，见`rc49-build.log`；后续RC49包验证独立记录。

这些源码定位运行均先执行`.tools/dotnet/dotnet.exe build src/SnapFusion.App/SnapFusion.App.csproj -c Release --no-restore`，再启动源码App并传入`--m6-poc`及上述对应目录。首个观测构建日志为`rc48-m6-observation-build.log`，其余为对应定位名前缀`*-build.log`，进程真实退出码为`*-process.json`。未安装或调用REA，未逆向商业软件。打包还生成过一个空win-x64锁文件节，确认仅此新增后恢复原文件，依赖版本没有变化。

## RC49最终候选验证

```powershell
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc49-unit.trx' --results-directory artifacts/M8/rc49-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~RecordingWorkerTests' --logger 'trx;LogFileName=rc49-recording.trx' --results-directory artifacts/M8/rc49-trx
./scripts/Publish.ps1 -Version 0.8.0-rc.49
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.49-win-x64.zip -OutputDirectory artifacts/M8/rc49-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-edited-locked-package-rc49 -FileOutput -NoBuild
```

RC49完整构建0警告/错误、3.30秒；单测192 PASS、6秒；录制定向15 PASS、25秒，均exit0。最终诊断改动没有再次重跑全量集成：前述848 PASS+1 SKIP属于RC48业务修复后的全量结果，不把不同版本测试数相加为新全量。

RC49 ZIP为155,490,700字节，SHA256 `F8F4A7240BA7D0E529FD7BA6359025C669132104068C3CE7E353EEA577C4ECEB`。`rc49-package-validation/validation.json`记录23个探针进程exit0；21组功能检查共484项通过，另两项为性能与短稳报告。39份许可证哈希与源码一致，三个coreclr均来自解压包。实际M6为19项通过、采样点属于本轮PID38640，核心让路277.5702ms。没有以短稳代替八小时。

实际截图按钮流程30热样本P95=156.2626ms，冷样本171.626ms，37帧核对，低于200ms；旧采集片段口径P95=143.699ms，单列而不混用。此处不是全局物理热键、剪贴板或混合DPI性能验收。

独立正常入口`normal-edited-locked-package-rc49/report.json`52项全true、failure=null、archived=true、defaultProfileAbsentAfter=true；七个App进程均exit0。helper PID34052 exit0、无超时，2026-11-07T11:04:57Z完成。编辑后占用失败再重试仍得到预期80×120像素，所有生成文件、原始报告、退出码和TRX均保留。候选ZIP内文档为打包前源码验收快照；本节最终包验收记录位于工作区报告，未改写已验证ZIP。

NFR-004、CAP-006 → RecordingWorkerClient故障让路/GdiCaptureProvider → M6Probe新增自有源采样归属检查。系统置顶请求与实际原生标志不一致的根因尚未证明；下一步审计贴图置顶/取消置顶的原生样式与实际命中，不能仅以WPF属性验收。RC47原八小时进程继续运行，M8仍开放。
