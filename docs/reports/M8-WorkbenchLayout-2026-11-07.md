# M8：可用画布与工具区（RC25）

2026-11-07，基于RC24 `fbe36e0`，本轮开始工作树干净。Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。不是其他DPI或Win10的实际设备验收。

## 完成与映射

基线03 Editing、EDT-001/002/004、APP-001、NFR-010 → `WorkbenchWindow.cs`常用操作与默认收起的更多工具，保留原按钮处理器；原图保留选择和实际历史/敏感状态始终可见。长反馈可滚动，导入/输出取消在处理时常驻可见。`EditorView.cs`底部工具滚动区为画布留出空间，`ScrollChanged`在视口指标更新后重算适应，解除长图固定2%下限，手动缩放保持不变。

`WorkbenchLayoutTests.cs`新增12例，验证窗口尺寸、完整画幅、超长/极窄图、手动比例、展开工具/滚动到命令、长反馈及输出取消按钮；旧导入/敏感/对比探针先展开工具区再执行原断言。`WorkbenchLayoutProbe.cs`及App `--workbench-layout`执行真实窗口/生产样式17项检查，Validate-Package从RC25增加17项。[ADR-0040](../ADR/0040-usable-editor-viewport.md)记录权衡。

无新增依赖，无REA/反编译/逆向，无内容上传。ui-ux-pro-max两次定向搜索无匹配，未采用无关结果；本轮依据基线03、一般布局原则与真实复现，不声称技能库提供了具体设计结论。

## 布局前后实测

以下为同机真实自有WPF窗口、同一640×360生成图、默认收起辅助编辑；窗口尺寸和画布高度单位均为DIP。

| 窗口尺寸 | RC24画布高 | RC25画布高 | 结果 |
|---|---:|---:|---|
| 840×600 | 0 | 193.7817 | 原画布完全消失、标注操作被裁；修复后完整画幅可见 |
| 1120×820 | 175.3817 | 413.7817 | 常用编辑区增加 |
| 1280×720 | 75.3817 | 313.7817 | 小高度窗口不再仅剩窄条画布 |

布局修复后的第二次检查又复现旧适应算法读取过时视口：840×600和1280×720两项图像仍超界。改用ScrollChanged的视口变化后，两项通过。32×32768图在真实App可低于2%完整显示；源图与导出尺寸不变。展开更多工具和辅助编辑时，检查画布至少120 DIP、当前图仍完整适应；工具可程序化滚动至可见区域。

已目视检查`artifacts/M8/layout-before/840x600.png`、`layout-final/840x600.png`及`layout-final/expanded-tools.png`。截图仅渲染自有窗口，不读取桌面。展开状态滚动到后方命令会让前方命令离开视口，这是可滚动区的预期行为，不宣称所有命令同时显示。

## 真实命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--workbench-layout','artifacts/M8/layout-final' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); $probe.Refresh(); $probe.ExitCode
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~AsyncOutputTests|FullyQualifiedName~ReplacementFlowTests' --logger 'trx;LogFileName=layout.trx' --results-directory artifacts/M8/layout-targeted-retest
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~ComparisonProbeCanRunTwiceInSameDirectory|FullyQualifiedName~EditableConsentCannotSurviveRestrictedPolicyDuringOutput' --logger 'trx;LogFileName=layout-migration.trx' --results-directory artifacts/M8/layout-migration
./scripts/Test.ps1 -NoBuild
```

- 旧布局探针`layout-before/report.json` exit1：6 PASS/3 FAIL；适应修复前`layout-fit-before/report.json` exit1：10 PASS/2 FAIL，原始失败文件未覆盖。
- 定向首次49 PASS/5 FAIL：1项暴露边框1 DIP未计入预留；2项误将横向长图可用宽度对应比例也限定低于2%；2项旧导入测试未展开工具区。修正实现/断言/操作步骤后54 PASS，21秒，`layout-targeted-retest.log`与TRX保留。
- 最终真实App17/17 PASS、exit0；`layout-final/report.json`。最终构建exit0、0警告/0错误、2.00秒，`layout-final-rebuild.log`。
- 全套首次Unit192 PASS、Integration429 PASS/1 FAIL/1 SKIP（集成2分47秒）；唯一FAIL是M7对比探针未展开工具区，`layout-full.log`与`layout-full-trx/`保留。补齐实际展开步骤后，对比重复运行及敏感状态3项定向通过，11秒，`layout-migration.log`和TRX保留。未删除原断言。
- 最终完整复测exit0：Unit192 PASS、Integration430 PASS+1 SKIP，共622 PASS、0 FAIL、1 SKIP，集成2分43秒；`layout-full-retest.log`及`layout-full-retest-trx/`保留。唯一跳过仍为隔离窗口站剪贴板探针，未使用用户剪贴板替代。RC25实包17组257项通过，含本轮17项，39许可哈希与3个包内运行时通过；详见下节。

## 已知限制与下一步

更多工具增加一次展开，部分工具在小窗口需要滚动；未持久化展开状态。常用操作不依赖展开，原图保留选项未隐藏。敏感模式开启时摘要显示历史暂停，避免把配置开启误解为正在落盘。

仍待专用环境实际键盘Tab/Shift+Tab、鼠标滚动/拖动、触屏和屏幕阅读器验收；本轮程序化BringIntoView只证明相应命令能滚入可见区域。不同DPI、高对比主题、Win10、断屏及睡眠不是改变窗口DIP尺寸就可代替的验证。真实剪贴板、当前候选八小时与完整日用替代门禁继续保留；固定M7长测未重启，不能覆盖RC25修改。

人工步骤：在840×600和常用窗口大小下打开无隐私测试图，确认全图适应和常用命令；展开更多工具与辅助编辑，用Tab、Shift+Tab和鼠标滚动逐一到达后方命令；手动选200%后缩放窗口应保持比例，切回适应应显示全图。输出/导入时取消按钮应在主操作行出现。开启敏感模式后，工具区收起仍应显示历史暂停与敏感模式开。下一步继续M8交互与故障恢复审计。


## RC25实包与持续门禁

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.25
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.25-win-x64.zip -OutputDirectory artifacts/M8/rc25-package-validation -IncludeM8 -IncludeLanguages
```

两命令exit0。`artifacts/packages/SnapFusion-0.8.0-rc.25-win-x64.zip`为155,233,624 bytes，SHA256 **05271979489565D2AB5F383E0DC3CB86EF6EA158540526A59A5EA4907A251DFD**。日志为`rc25-publish.log`、`rc25-package-validation.log`，详细结果为`rc25-package-validation/validation.json`。包内文档是打包时快照，最终验证以本仓库报告为准；不覆盖既有包。

限制PATH并清空DOTNET_ROOT后，实包17组257项功能检查全部通过，39许可哈希一致，3个运行时来自解压包。新增布局17项通过，三个窗口尺寸画布高度与源码探针相同。覆盖层30热样本P95=153.1387ms，采集P95=110.4777ms（含80ms准备等待）；仅该采集/呈现片段，不是热键至剪贴板端到端。6.250382秒短负载通过，eightHourEvidence=false。

11:21:02固定M7 PID38900仍响应且running，负载23365.7273秒、2274轮、379次worker，尚未满八小时，且不包含RC25。未修改依赖或锁文件。最终相对文档链接424条无缺失、`git diff --check`无错误。

本轮未扩大840×600以外的最小窗口范围；后续还需核查高缩放下的实际可用工作区、物理键盘/焦点和取消语义。以上可运行改进不关闭其他设备、真实剪贴板、断电恢复与当前候选长稳门禁。
