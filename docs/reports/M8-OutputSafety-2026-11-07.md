# M8：待提交属性与输出版本保护 / RC7

2026-11-07，基于RC6 `e39ffb3`。前一目标轮次属于真实进展：RC6已提交、打包并实包验证。本轮按P0日常编辑/输出流程查错，不缩减总目标；M8保持进行中。

## 复现与修复

RC6中，已输出标注后，在仍选中对象的颜色/线宽/字号/字体框输入新值但尚未失焦，`HasPendingEdits`只检查画布预览，会漏掉新的属性输入；新截图或退出可能不询问。新增八种有效/无效属性、格式等价及工作台已输出场景共11例，旧实现**10 FAIL/1 PASS**，失败点为待提交状态/确认缺失。

修复将所选对象属性输入纳入只读待提交判断。不同颜色/数值/字体及无效输入触发保护；等价格式与未选中对象的工具默认值不多提示。取消仍恢复已提交属性，不修改已有图像和撤销栈。

另复现保存完成使用“当前”会话与版本的问题：保存原生对话框会运行消息循环，其他窗口的操作可改变编辑器。旧保存路径会把尚未保存的新标注标为已输出，或把旧图写入新会话历史。现在复制和保存都捕获输出时的编辑器/版本/会话/来源，并在成功完成后核对；编辑改变、新增待提交内容或退出时，不确认当前版本、不写入过期历史，提示重新输出。保存取消/失败继续保留未保存状态。正常成功路径仍写真实PNG及本地历史。

## 映射

| 需求 | 代码 | 检查 |
|---|---|---|
| EDT-002 / APP-002 | `EditorView.HasPendingObjectStyle`、`HasPendingEdits`、现有`ConfirmReplace` | `EditorTransformsTests`新增9例、`WorkbenchPersistenceTests.PropertyInputAfterExportRequiresDiscardConfirmation`两例 |
| EDT-003 / EDT-005 | `WorkbenchWindow.SaveCurrent`、`CopyCurrentAsync` | 保存版本/会话错配两例、成功/取消/失败三例、复制版本/会话/待提交与保存待提交四例 |
| 实际应用 | `Diagnostics/M4Probe.VerifyOutputVersion` | 正常保存确认、属性保护/取消、保存期间新增标注及新会话五项 |

ADR：[0023](../ADR/0023-output-version-and-pending-properties.md)。无第三方依赖变化、无网络、无商业软件逆向；测试只使用自有图片、窗口和独立临时目录。

## 命令与原始结果

根目录执行，`DOTNET_ROOT`设置为`.tools/dotnet`，SDK10.0.403。环境Win11 25H2 build26200.9457、单屏100%；不是Win10/混合DPI/物理按键手工验收。

```powershell
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~UncommittedSelectedObjectProperties|FullyQualifiedName~EquivalentPropertyFormatting|FullyQualifiedName~PropertyInputAfterExport' --logger 'trx;LogFileName=PendingProperties.trx' --results-directory artifacts/M8/pending-properties-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~UncommittedSelectedObjectProperties|FullyQualifiedName~EquivalentPropertyFormatting|FullyQualifiedName~PropertyInputAfterExport|FullyQualifiedName~SaveCompletionCannot|FullyQualifiedName~SaveOnlyAcknowledges' --logger 'trx;LogFileName=OutputSafety.trx' --results-directory artifacts/M8/output-safety-save-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorTransformsTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ImageExportTests' --logger 'trx;LogFileName=OutputSafety.trx' --results-directory artifacts/M8/output-safety-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
```

第一条10 FAIL/1 PASS，3秒。第二条已修复属性判断，但尚未修复保存版本，**12 FAIL/4 PASS**：两项保存状态失败有效复现，另10项已通过状态/确认断言后，因测试拿输入对象与Document规范化后的不可变Points集合做记录相等比较而失败。修正夹具为比较Document中真实提交对象；没有放松产品判断。两轮失败TRX/日志保留在上述目录及同名`.log`。

第三条最终**57 PASS/0 FAIL/0 SKIP**，13秒，含既有编辑/导出/持久化回归。全量构建日志`artifacts/M8/output-safety-full-build.log`，0警告0错误。实际PNG保存、SQLite历史存在/缺失均经测试读取；复制边界由受控异步操作完成，不触碰用户剪贴板，不能作为T09通过证据。

## 待人工验证

在专用会话创建标注并输出，再在属性框输入有效与无效新值，直接按截图热键或退出：应提示，取消后保留输入；按Esc后应恢复旧属性。打开保存框期间通过应用内其他允许的任务更新图片，保存完成后新编辑仍须输出、历史不混入旧图。验证原生保存框取消/覆盖/失败及常用应用PNG/位图粘贴。物理输入、系统对话框、Win10/混合DPI和外部剪贴板仍待验。

## 精度边界与应用复测

第一轮全量Unit165 PASS、Integration266 PASS/1 SKIP，共431 PASS+1 SKIP，集成1分56秒，证据`output-safety-full`。收尾发现所选属性原先用`0.##`回填，3.125线宽/24.625字号会变成3.13/24.63，使新待提交判断误报，且后续ApplyStyle会使用舍入后的文本。新增`SelectingAndCancellingFractionalPropertiesPreservesExactCommittedValues`，修复前0 PASS/1 FAIL（`fractional-properties-before`）。

选择与取消回填改用InvariantCulture的G格式，保留实际数值。定向最终58 PASS/0 FAIL/0 SKIP、13秒，日志/TRX在`output-safety-final-targeted`。该例同时检查选择不产生待提交状态、导出不替换已提交对象、取消后精确回填及再次导出；新增总计21例。最终全量复测另存`output-safety-final-full`，不覆盖第一轮。

实际应用命令：

```powershell
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/output-safety-apphost' -WindowStyle Hidden -Wait -PassThru
```

exit0，24项全PASS，包含5项新输出版本检查以及既有OCR/二维码/工作进程失败后截图与贴图可用检查。报告`artifacts/M8/output-safety-apphost/m4-probe.json`。使用自有图片和真实本地PNG写入，内部回调安排保存期间状态改变，不宣称点击了系统保存框。

最终构建0警告0错误；完整复测Unit165 PASS、Integration267 PASS/0 FAIL/1 SKIP，共 **432 PASS+1 SKIP**，集成2分5秒。最终日志/TRX在`artifacts/M8/output-safety-final-full`，构建日志`output-safety-final-build.log`；唯一跳过仍是隔离剪贴板窗口站不可用，不计通过。

## RC7实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.7
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.7-win-x64.zip -OutputDirectory artifacts/M8/rc7-package-validation -IncludeM8 -IncludeLanguages
```

均exit0。ZIP **155,039,499 bytes**，SHA256 **`77389D31DBA0F84C9C07B96BB6E87B52D539CAD0FFD4C3227318354C6F520149`**。日志`artifacts/M8/rc7-publish.log`、`rc7-package-validation.log`，结构化结果`rc7-package-validation/validation.json`。旧候选与失败记录保留，没有覆盖。

清除开发SDK环境变量、限定Windows PATH后，实际解压包十组功能探针 **150 PASS**：M7/M6/M5/M4/M3/基础/单实例/语言/贴图交互/管理依次17/11/21/24/10/11/5/17/15/19，基础另1项SEPARATE_PROBE不计通过。39份许可证哈希一致，主进程、worker、recorder实际加载三套包内coreclr。发布验证脚本对RC7要求至少24项M4检查，不接受旧19项代替本次保护验证。

30热样本采集至覆盖层呈现P95 **153.1216ms**（包含80ms准备等待），不是全局热键至剪贴板完整耗时；6秒短负载passed且窗口释放，`eightHourEvidence=false`。本次无新增依赖。

07:06:59 +08:00原固定长测负载8123.35秒、791周期、132次worker，20张贴图，仍running。PID38900、启动时间04:50:35、Responding=true已核对；保持原进程，不重新开始计时。该旧固定版本的约两小时十五分钟不算8小时通过，也不等同RC7长稳。

包内文档是打包时快照，包后结果以仓库本报告为准。M8/日用替代完整验收仍未完成，后续继续核心场景与设备矩阵；不请求降低门禁。

已查看实际解压包的m4/workbench-m4.png：新输出版本变化提示、编辑属性、取消按钮及原图均可见，没有控件遮挡；这是自有WPF渲染，不替代物理输入验收。
