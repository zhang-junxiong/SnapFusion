# M8：离线、比较、长截图、录制和附件窗口（RC29）

2026-11-07，基于RC28 `9e1d0d6`，开始工作树干净。本机Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。仅自有窗口和生成图片；无物理输入、用户剪贴板、系统显示配置变更或内容上传。

## 实现与追踪

OCR-001/002、AUX-001 → `AdvancedToolsWindow.cs`；CMP-001/002 → `ComparisonWindow.cs`；SCR-001/002 → `ScrollCaptureWindow.cs`；REC-001/002 → `RecordingWindow.cs`；QA-001 → `BugAttachmentWindow.cs`；共用`Services/WindowWorkArea.cs`，关联基线03和NFR-010。对应`ToolWindowLayoutTests.cs`17个新增用例、已有各工具业务测试与`Diagnostics/ToolWindowProbe.cs`35项实际App检查。设计与边界见[ADR-0044](../ADR/0044-tool-window-work-areas.md)。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ToolWindowKeeps' --logger 'trx;LogFileName=tools-before.trx' --results-directory artifacts/M8/tools-before
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~OfflineLongResults' --logger 'trx;LogFileName=tools-text-before.trx' --results-directory artifacts/M8/tools-text-before
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ToolWindow|FullyQualifiedName~OfflineLongResults|FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~ComparisonTests|FullyQualifiedName~ScrollCaptureWindowTests|FullyQualifiedName~BugAttachmentTests' --logger 'trx;LogFileName=tools-targeted.trx' --results-directory artifacts/M8/tools-targeted
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$toolProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--tool-layout','artifacts/M8/tools-app' -WindowStyle Hidden -PassThru
$toolProbe.WaitForExit(); $toolProbe.Refresh(); $toolProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 产品修改前10例：7 PASS/3 FAIL，7秒；长截图预览18 DIP、比较预览2 DIP、OCR结果越出内容区。`tools-before.log`/TRX。首轮修复10 PASS，8秒，`tools-after.log`/TRX。
- 追加200行文本回归先FAIL：结果框高约3050 DIP，`tools-text-before.log`/TRX。限制文本框高度后，新增16例和既有工具业务联合56 PASS，45秒，`tools-targeted.log`/TRX。
- 中间构建0警告/0错误、2.15秒，`tools-build.log`；初版实际App35项通过，`tools-app/report.json`。查看离线/比较/长截图683×360及离线960×516渲染图后，发现检查漏掉二维码整图可见性：小窗口只看到一部分二维码。随后限制预览高度，增加第17个测试并强化App检查；不把初版35项通过当作该问题已验收。
- 首轮完整回归出现RC28已有设置窗口模拟DPI测试失败（360→480）。具体通知来源未证明，不能声称发现新的产品根因。纯参数换算改在未显示的Window执行，真实消息/关闭与子Image事件回归保留；实际显示后的尺寸、内容与命令仍由布局测试及App探针覆盖。首轮Unit192 PASS、Integration485 PASS/1 FAIL/1 SKIP，集成3分3秒；原日志`tools-full.log`和`tools-full-trx/`保留，最终复测结果见下。

- 加入QR整图检查和隔离纯换算测试后联合70例：69 PASS/1 FAIL，39秒，`tools-final-targeted.log`/TRX。失败为未显示录制窗口关闭重入，清理中的再次Close发生在原Closing事件内；已在清理前异步让出Dispatcher，原失败保留。

- 最终定向70 PASS、38秒，`tools-final-retest.log`/TRX；最终构建0警告/0错误、1.18秒，`tools-final-build.log`。强化后的实际App35项exit0，`tools-app-final/report.json`，已查看`offline-683x360-qr.png`确认完整二维码可见。

- 最终全套exit0：Unit192 PASS、Integration487 PASS+1 SKIP，共679 PASS、0 FAIL，集成2分52秒；`tools-full-retest.log`和`tools-full-retest-trx/`。唯一SKIP仍是隔离窗口站剪贴板，未用日常剪贴板替代。实包结果如下。

- RC29实包验证exit0：19组331功能检查通过，另有30热样本性能与6秒短测；39份许可文件哈希匹配，3个运行时均来自包内。`rc29-package-validation/validation.json`及`rc29-package-validation.log`。工具35项全PASS，实包离线/比较渲染图复核完整二维码与预览。覆盖层P95=140.7653ms，采集P95=100.5292ms（均含80ms准备等待，非全局热键端到端）。

```powershell
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ToolWindow|FullyQualifiedName~OfflineLongResults|FullyQualifiedName~CompactGeneratedQr|FullyQualifiedName~SecondaryWindow|FullyQualifiedName~ChildImageInitial|FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~ComparisonTests|FullyQualifiedName~ScrollCaptureWindowTests|FullyQualifiedName~BugAttachmentTests' --logger 'trx;LogFileName=tools-final-retest.trx' --results-directory artifacts/M8/tools-final-retest
./scripts/Publish.ps1 -Version 0.8.0-rc.29
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.29-win-x64.zip -OutputDirectory artifacts/M8/rc29-package-validation -IncludeM8 -IncludeLanguages
```

最终ZIP `artifacts/packages/SnapFusion-0.8.0-rc.29-win-x64.zip`，155,280,066 bytes，SHA256 `5BE47941E153A55EE2D203932B2E0AE5544D0E0FC2B865A6311ED409AF42972F`。包内文档为构建时快照；最终验证以本报告和外置validation.json为准。459个相对文档链接有效，diff格式检查通过。无新增依赖或许可变化。

## 观察与剩余验证

最终实包与源码App主区高一致：960×516时离线Tab329.28、比较191、长截图215 DIP；683×360时175.66、105、115 DIP。录制/附件为整页滚动。程序化DIP尺寸不等同于真实200%设备测试。

在专用Windows10/11、多屏100/125/150/200%环境，依次用Tab、Shift+Tab和滚轮访问各工具的设置、结果、暂停/取消、保存与恢复；QR整图应能滚入视口，保存文件保持原像素。验证长OCR结果可编辑/完整复制，比较滑块和拖动配准位置正确；录制区域避让、暂停和核心截图让路，长截图失败保留进度；附件先检查清单再保存。断屏后确认窗口仍可操作。真实剪贴板、外部应用、辅助技术、干净系统和本候选八小时均未由本轮自动检查替代。固定M7长测另行记录。
