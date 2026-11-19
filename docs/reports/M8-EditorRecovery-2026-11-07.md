# M8 编辑取消与未提交内容恢复

日期：2026-11-07；前序提交`c08b2aa`。上一目标轮次完成镜像修复/RC4，属于实质进展。本轮保持P0核心优先，M8仍未完成。

## 修改范围

修复取消后裁剪仍生效、无效属性无法按提示取消恢复、属性框中的Esc未执行编辑取消三条交互路径。新增待提交状态检查，使已输出文档之后的新裁剪/失败遮挡仍触发替换/退出确认，拒绝时保留当前内容。决策与确切边界见ADR-0021。

`EditorTransformsTests`新增取消按钮2例、从颜色/线宽/画布路由Esc 3例；`WorkbenchPersistenceTests`新增待提交裁剪/预算失败遮挡2例。使用自建像素和自有工作台，既有原子保存、失败保留、撤销和隐私遮挡回归一同运行，不读写用户剪贴板。确认使用内部回调，不能据此声称物理消息框点击已验收。

## 真正执行的命令

项目根设置`$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path`，`dotnet`实际为`.tools/dotnet/dotnet.exe`。

```powershell
dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~CancelButtonExitsCropMode|FullyQualifiedName~CancelButtonDiscardsInvalidStyle' --logger 'trx;LogFileName=CancelLayout.trx' --results-directory artifacts/M8/editor-cancel-layout
dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~CancelButtonExitsCropMode|FullyQualifiedName~CancelButtonDiscardsInvalidStyle' --logger 'trx;LogFileName=CancelRc4Baseline.trx' --results-directory artifacts/M8/editor-cancel-rc4-baseline
dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorTransformsTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ImageExportTests' --logger 'trx;LogFileName=EditorRecovery.trx' --results-directory artifacts/M8/editor-recovery-fixed
dotnet build SnapFusion.slnx -c Release -v quiet
./scripts/Test.ps1 -NoBuild
```

取消两例当前组件2 PASS；第二条故意在已编译测试目录暂用封存RC4包的`SnapFusion.Editor.dll`，复现**0 PASS/2 FAIL**：CropMode仍为true、取消后Export仍因无效属性抛出。试验只替换自有测试输出，finally恢复当前组件并核对哈希一致，不修改RC4封存包或源码。日志/TRX在对应目录。最初两轮夹具没有完成WPF布局、找不到按钮而失败，不能算产品复现；`editor-cancel-before`、`editor-cancel-after`保留，完成Measure/Arrange后得到上述有效结论。

定向最终**58 PASS/0 FAIL/0 SKIP**，6秒，`editor-recovery-fixed/EditorRecovery.trx`与同名日志。初版新增测试误用不存在的HotkeysEnabled属性而构建失败，已改用既有隔离设置帮助方法，原日志`editor-recovery.log`保留。首次全量证据在`artifacts/M8/editor-recovery-full`，最终复测见下文。

首次全量Unit165 PASS；Integration228 PASS/2 FAIL/1 SKIP，两项贴图GDI检查失败，分别观察到75→155和155→237，超过既有16额度。原始日志和两份TRX已保留于`editor-recovery-full`。检查发现新增真实窗口夹具使用默认硬件绘制且未关闭STA调度器，与产品入口的进程级SoftwareOnly不一致。改为仅新增测试窗口采用SoftwareOnly，并在编辑测试完成前明确关闭其调度器；没有改动产品贴图实现、强制GC行为或阈值。随后编辑/贴图联合定向35 PASS，16秒，见`editor-pin-lifetime/EditorPinLifetime.trx`。最终完整复测另存`editor-recovery-full-final`，不覆盖失败证据。

## 尚未覆盖

真实鼠标拖动/按键、系统消息框人工交互、外部剪贴板、Win10、多屏DPI、干净系统仍待验。原固定8小时测试持续运行，不含本次RC5代码；未把该过程标成RC5长稳。RC4保留上述编辑恢复缺陷，修复在RC5候选中，包验证单列。

最终构建0警告0错误；完整复测Unit165 PASS、Integration230 PASS/1 SKIP/0 FAIL，共**395 PASS+1 SKIP**，集成耗时1分52秒，证据`editor-recovery-full-final`。没有放宽GDI门禁或修改产品渲染策略。随后执行`Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc artifacts/M8/editor-recovery-apphost' -WindowStyle Hidden -Wait -PassThru`，实际应用exit0、19项全过，含5项新编辑恢复检查；报告`editor-recovery-apphost/m4-probe.json`。

## RC5 实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.5
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.5-win-x64.zip -OutputDirectory artifacts/M8/rc5-package-validation -IncludeM8 -IncludeLanguages
```

发布与验证exit0。ZIP **155,001,137 bytes**，SHA256 **`5F0B62DAB75ECB9AB915C6047F482BF2E5D1C2A24EA9E85834B27E2913C9DC80`**；日志`artifacts/M8/rc5-publish.log`、`rc5-package-validation.log`，结构化结果`rc5-package-validation/validation.json`。旧候选包均未覆盖。

在清除开发SDK环境变量、限定Windows PATH后运行实际解压包，九组功能探针**126 PASS**，M7/M6/M5/M4/M3/基础/单实例/语言/贴图分别17/11/21/19/10/11/5/17/15；基础另1项SEPARATE_PROBE不计通过。39份许可证文件与源哈希一致；观察到主进程、worker、recorder各自从该包加载coreclr.dll，共3个运行时。新增恢复检查和旧M4的实际OCR/二维码/工作进程失败后截图、贴图可用检查一并通过。

包内30个热样本的采集至覆盖层呈现P95 **153.1606 ms**，含80ms准备等待，不代表全局热键到剪贴板的完整耗时。6秒短负载passed、窗口释放，`eightHourEvidence=false`。已查看`m4/workbench-m4.png`，取消后的有效颜色/线宽/字体、原图预览、工具栏和底部状态均可见；这是自有WPF渲染，不替代真实鼠标/混合DPI验收。

06:30:50 +08:00，原长测负载5953.98秒、580周期、97次worker，20张贴图，仍running；PID38900、原启动时间、Responding均已核对。没有重启测试或将约99分钟记为8小时。包内文档是打包时快照，包后结论以仓库报告为准。
