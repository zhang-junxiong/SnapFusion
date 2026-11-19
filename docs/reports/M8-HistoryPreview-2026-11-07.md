# M8：历史选择与预览就绪 / RC12

2026-11-07，基于RC11 `99ee68d`。上一轮已提交并实包验证，属于有效进展。本轮改进历史日用操作，M8完整目标与门禁保持。

## 行为和追踪

选择新历史条目时，旧图立即移除，原位置显示读取反馈；预览成功前打开编辑/贴图/导出不可用。损坏图片保留标签、收藏、移除和永久删除入口；切回健康图片恢复图片操作并清除旧错误。刷新时作废旧预览请求，沿用当前选择的代次保护。既有输出按所选ID读取、busy互斥和删除确认没有变动。

| 需求 | 实现 | 测试/证据 |
|---|---|---|
| HIS-001，T21 | HistoryWindow.SetPreview/UpdatePreviewAsync | 慢读取后预览与当前条目一致、成功后打开正确ID |
| HIS-002，异常反馈 | 同上及RefreshAsync的previewGeneration失效 | 坏图不阻止标签/删除，健康条目可恢复；既有分页关闭和坏图隔离回归 |
| EDT-003，T10 | 三个图片按钮的就绪状态，原输出流程 | 加载/失败时禁用，成功恢复；真实外部剪贴板与保存框另待验 |
| 实际程序/发行 | M4Probe.VerifyHistoryPreviewAsync、Validate-Package.ps1 | 新增4项，RC12 M4要求至少38项；三张真实自有窗口渲染 |

决策见[ADR-0028](../ADR/0028-history-preview-readiness.md)。没有新增依赖、网络、截图上传或历史存储格式。

## 命令与结果

Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。只使用隔离历史目录、自建图片、自有窗口；不访问用户剪贴板、不注入全局鼠标键盘。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~ChangingSelectionClearsOldPreview --logger 'trx;LogFileName=HistoryPreview.trx' --results-directory artifacts/M8/history-preview-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~ChangingSelectionClearsOldPreview --logger 'trx;LogFileName=HistoryPreview.trx' --results-directory artifacts/M8/history-preview-red
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~HistoryWindowTests --logger 'trx;LogFileName=HistoryPreview.trx' --results-directory artifacts/M8/history-preview-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/history-preview-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); Write-Output "Owned probe exit=$($probe.ExitCode)"
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~M3SecurityTests' --logger 'trx;LogFileName=HistoryPreview.trx' --results-directory artifacts/M8/history-preview-final
./scripts/Test.ps1 -NoBuild
```

- 首次测试编译失败CS0119：局部Button方法名遮蔽Button类型；已重命名FindButton，日志`history-preview-before.log`保留，此次没有执行测试。
- 修正测试名称后，原产品 **2 FAIL/0 PASS**，1秒：预览应为空，实际仍为旧CachedBitmap（`history-preview-red.log`及同名TRX目录）。
- 初步修复后历史窗口 **4 PASS/0 FAIL**，7秒（`history-preview-fixed`）；补充刷新代次失效/健康条目清除旧错误和实际应用诊断后，联合 **31 PASS/0 FAIL/0 SKIP**，18秒（`history-preview-final`）。
- 构建 **0警告/0错误**，2.34秒（`history-preview-build.log`）。实际App明确 **exit0、38项true、passed=true**，报告`history-preview-apphost/m4-probe.json`。
- 已逐张查看`history-preview-apphost/history-loading.png`、`history-ready.png`、`history-failed.png`：900×640最小窗口下加载文字、所选竖图、错误恢复提示可见；图片按钮禁用/恢复与元数据按钮状态正确。文件是WPF自有窗口渲染，外围非客户区黑色留边不作为产品内容；没有捕获外部用户桌面。

## 人工验证

在独立测试账户开启历史，用两张自有图片反复切换条目，读取时只显示等待提示，完成后显示对应图片再开放输出。用可丢弃的历史测试副本模拟缺失图片，确认提示与标签/删除入口仍可用；切回正常图后应能继续打开/贴图/导出且不残留旧错误。验证实际键盘导航、读屏提示、鼠标操作、不同DPI和Win10。自动化没有完成这些设备/真实输入场景。

完整回归Unit165 PASS、Integration321 PASS/0 FAIL/1 SKIP（集成2分8秒），合计 **486 PASS+1 SKIP**。日志和两份TRX独立保留在`artifacts/M8/history-preview-full`。唯一跳过仍为隔离剪贴板窗口站不可用，不计通过。

## RC12实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.12
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.12-win-x64.zip -OutputDirectory artifacts/M8/rc12-package-validation -IncludeM8 -IncludeLanguages
```

两条命令exit0。ZIP **155,079,852 bytes**，SHA256 `362D6DE362AE4A69134D486A029189BEBDAC56C51B32A1B3FD9136FB7A548E59`。日志`artifacts/M8/rc12-publish.log`、`rc12-package-validation.log`，汇总`rc12-package-validation/validation.json`。清除SDK查找环境并限制PATH后，实际解压程序十组功能 **168 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/管理分别17/11/21/38/10/11/5/17/19/19，各组exit0；39份许可证与源码哈希一致，三个包内coreclr运行时已观察。

另有30热样本，采集至覆盖层呈现P95 **150.044ms**（含80ms准备等待）；不是全局热键至剪贴板完整口径。6秒短负载通过并释放窗口，eightHourEvidence=false，不把短测算作8小时或168功能项。

08:04:33 +08:00原固定8小时进程仍running：负载11577.25秒、1127周期、188次worker、20贴图。PID38900与04:50:35启动时间匹配，仍响应；固定运行树不含RC12变化，不能证明RC12长稳。M8继续进行，下一步继续P0/P1失败路径与性能/稳定性证据。Win10、多屏DPI、读屏/真实鼠标键盘、专用剪贴板与清洁系统门禁仍未验收。
