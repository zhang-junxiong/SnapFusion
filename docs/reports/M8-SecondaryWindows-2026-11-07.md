# M8：独立窗口工作区与反馈可达性（RC28）

2026-11-07，基于RC27 `fc4fca5`，开始工作树干净。Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。仅自有窗口、生成图片、隔离历史和布局目录；无系统显示配置修改、无用户剪贴板、无物理输入注入。

## 完成与映射

基线03布局/可访问性、APP-001、HIS-001/002、EDT-005、PIN-006、NFR-010 → `Services/WindowWorkArea.cs`及工作台原入口，`HistoryWindow.cs`、`PinManagementWindow.cs`、`SettingsWindow.cs` → `SecondaryWindowLayoutTests.cs`新增14例及原工作区/历史/管理/设置测试。App `--secondary-layout`与`Diagnostics/SecondaryWindowProbe.cs`新增20项，RC28实包脚本增加对应检查。见[ADR-0043](../ADR/0043-secondary-window-work-areas.md)。

历史和贴图管理保留列表区域，上下操作区可滚动；设置长反馈不再挤走重试按钮。共享服务保留各窗口自身最小尺寸，真实工作区较小时降低限制，恢复后重算；关闭清理hook和迟到任务。设置隐私说明明确了已有的可编辑原图选项，不改历史保存策略、默认值或确认行为。

## 命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~SecondaryWindowKeepsContent|FullyQualifiedName~SettingsLongFailure' --logger 'trx;LogFileName=secondary-baseline.trx' --results-directory artifacts/M8/secondary-baseline
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~Settings|FullyQualifiedName~WorkArea' --logger 'trx;LogFileName=secondary-targeted.trx' --results-directory artifacts/M8/secondary-targeted
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--secondary-layout','artifacts/M8/secondary-app' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); $probe.Refresh(); $probe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 首次测试编译触发xUnit2012，改用Assert.Contains后执行，`secondary-before.log`保留。产品修改前3 PASS/4 FAIL，`secondary-baseline.log`/TRX：历史和贴图管理683×360主区0，设置长错误下保存按钮Y=531.68超出281高的内容区；另一个历史预览宽度失败是测试误量图片而非预览容器，已修正测量，不能算产品缺陷。
- 初步修复与工作台原回归17 PASS，9秒，`secondary-after.log`。新增尺寸恢复/消息/关闭验证后的联合47 PASS，26秒，`secondary-targeted.log`及TRX。
- 实际App新20项全部通过、exit0，`secondary-app/report.json`；已查看history-683x360、pins-683x360、settings-long-error三个自有窗口渲染图。不是桌面采集。设置仅调用返回错误的诊断回调，未实际写用户设置。
- 中间构建0警告/0错误、2.00秒，`secondary-final-build.log`。首轮全套贴图管理在异步等待后宽度从模拟683恢复800：Unit192 PASS、Integration468 PASS/1 FAIL/1 SKIP，集成3分钟，`secondary-full.log`/`secondary-full-trx/`保留。当时误判为测试与真实桌面通知冲突，改为同步断言后七项定向PASS（`secondary-notifications.log`），全套661 PASS+1 SKIP（`secondary-full-retest.log`，3分7秒）；这不足以证明产品修复。
- 首次RC28实包exit1：原17组276项通过，新增独立窗口探针19 PASS/1 FAIL，仍为贴图管理683×360恢复800×530。证据`rc28-package-validation.log`与`rc28-package-validation/secondary-layout/report.json`。进一步查询官方WPF源码，确定Image首次Measure冒泡DpiChanged，窗口处理遗漏来源筛选；不是系统缩放改变。
- 新增`ChildImageInitialDpiEventDoesNotResizeWindow`使用真实Image首次布局，修复前1 FAIL（683→800），`child-dpi-before.log`/TRX。服务仅处理来源为Window的事件，恢复参数化测试的异步等待；联合48 PASS、27秒，`secondary-dpi-fixed.log`/TRX。无探针模拟隔离或通知禁用。后续构建成功但因上一测试进程退出时占用xUnit文件产生2条重试警告，`secondary-dpi-build.log`如实保留；最终独立构建与全套/实包结果见下。

- 修复后全套exit0：Unit192 PASS、Integration470 PASS+1 SKIP，共662 PASS，集成3分1秒；`secondary-dpi-full.log`及`secondary-dpi-full-trx/`。唯一SKIP仍为隔离窗口站剪贴板，不操作用户剪贴板补测。
- 最终独立构建0警告/0错误、1.29秒，`secondary-dpi-clean-build.log`。实包复验exit0：18组296功能检查、39份许可文件哈希及3个包内运行时通过；另有性能与6秒短测两组。独立窗口20项全部通过，已查看实包贴图管理683×360渲染图，主区106.92 DIP，原失败未再发生。`rc28-dpi-package-validation/validation.json`和同名日志保存完整结果。覆盖层30热样本P95=153.155ms（含80ms等待；不是全局热键端到端）。

```powershell
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ChildImageInitialDpiEvent' --logger 'trx;LogFileName=child-dpi-before.trx' --results-directory artifacts/M8/child-dpi-before
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~Settings|FullyQualifiedName~WorkArea' --logger 'trx;LogFileName=secondary-dpi-fixed.trx' --results-directory artifacts/M8/secondary-dpi-fixed
./scripts/Publish.ps1 -Version 0.8.0-rc.28
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.28-win-x64.zip -OutputDirectory artifacts/M8/rc28-dpi-package-validation -IncludeM8 -IncludeLanguages
```

最终ZIP `artifacts/packages/SnapFusion-0.8.0-rc.28-win-x64.zip`，155,267,905 bytes，SHA256 `A39C3DC713A03948F0686B6EC1070BB3B9BEFD27BD0DC127225A51BE7AF759D6`。未通过的首次同版本产物已移至`artifacts/M8/rc28-dpi-bubbling-failure/`，旧SHA256为`E6AEBDD760FB6EC0081967DD399417063A93B6E04E385328ABE9529F8E2FF128`，不得混用。包内文档是构建时快照，最终验证结果以本报告及外置validation.json为准。

## 实际窗口尺寸

下表为当前100%设备上的程序化DIP窗口，主区分别是历史列表、设置TabControl、贴图DataGrid；不是实际200%设备验收。

| 窗口 | 960×516主区高DIP | 683×360主区高DIP |
|---|---:|---:|
| 历史 | 163.08 | 106.92 |
| 设置 | 303.28 | 147.28 |
| 贴图管理 | 167.56 | 106.92 |

历史预览与生成缩略图实际加载，贴图管理有真实独立贴图行。命令通过滚动可达，表格宽列允许横向滚动。设置反馈完整保留在可滚动区域；不缩小字号，不删除低频或破坏性操作，原确认仍存在。

## 待验与下一步

在专用环境100/125/150/200%分别打开工作台、历史、设置和贴图管理；确认窗口在当前屏工作区内。跨屏移动、最小化/恢复、任务栏变化和断屏后检查窗口及原数据。用Tab/Shift+Tab和物理滚轮访问顶部筛选、底部标签/操作，保存标签并重新打开历史图；管理窗口对无隐私贴图验证分组/锁定和布局确认。设置可触发可恢复的保存错误，检查输入、完整反馈和重试可达。

Win10、真实剪贴板、混合DPI、辅助技术、外部应用交互和当前候选八小时仍待验；固定M7长测不包含RC28。OCR/比较/附件/录制等独立窗口尚需进一步审计，不把本轮三个窗口适配外推为整个应用已通过。无新增依赖或许可证变化，M8继续进行。
