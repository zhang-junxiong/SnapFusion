# M8：退出期间取消截图选区（RC36）

基于`f0a7d2d`，修改前Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、自有WPF窗口、生成图和隔离数据目录；没有使用用户截图或剪贴板、模拟全局输入、安装/调用REA、分析商业软件。无新第三方依赖或许可变化。

## 实现与追踪

| 需求 | 代码 | 验证 |
|---|---|---|
| CAP-002/006/008、APP-002 | `WorkbenchWindow.CaptureAsync`及`FreezeExitInteractions`：独立取消令牌、可取消等待、返回检查、关闭覆盖层 | `CaptureExitTests.ExitCancelsPendingCaptureAndRejectsLateFrames`，普通/全屏/取色/长截图/录制×退出成功/失败共十例 |
| CAP-007、APP-002 | `CaptureCountdownWindow.WaitAsync`接收本次捕获取消令牌；返回后校验 | 现有`CaptureExtrasTests`倒计时取消/关闭回归；本次未用物理按键验证倒计时与退出交错 |
| SCR-001、REC-001、APP-002 | `StartScrollCaptureAsync`、`StartRecordingAsync`，选区/长截图首帧返回检查 | `ExitClosesAnExistingCaptureOverlayBeforeSnapshotCompletes`三例；HWND已释放，旧编辑图保留 |
| APP-002 | `RestoreCaptureWindows`及退出失败恢复 | 十例中五个保存失败场景验证原工具可见、可用，且可再次截图；`CaptureExitProbe`六场景18项，恢复入口共92项 |

决定见[ADR-0051](../ADR/0051-cancel-capture-selection-on-exit.md)。退出取消选区不取消已存在的图片；快照保存失败后继续使用会话，但旧捕获请求不再恢复。可取消等待不等于底层原生采集立即停止。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ExitCancelsPendingCaptureAndRejectsLateFrames' --logger 'trx;LogFileName=capture-exit-before.trx' --results-directory artifacts/M8/capture-exit-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests|FullyQualifiedName~CaptureExtrasTests|FullyQualifiedName~ReplacementFlowTests' --logger 'trx;LogFileName=capture-exit-targeted.trx' --results-directory artifacts/M8/capture-exit-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$captureProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--startup-recovery','artifacts/M8/capture-exit-app' -WindowStyle Hidden -PassThru
$captureProbe.WaitForExit(); $captureProbe.Refresh(); $captureProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

修复前十例全部FAIL、8秒，确实出现迟到覆盖层或图片变化，证据`artifacts/M8/capture-exit-before.log`及对应TRX。初步修复后十例PASS、7秒（`capture-exit-after.log`）；扩展后定向112 PASS、40秒（`capture-exit-targeted.log`及TRX）。构建0警告/0错误、2.24秒（`capture-exit-build.log`）。实际App恢复入口92项全部true、exit0（`capture-exit-app/report.json`）。

完整回归exit0：Unit192 PASS、6秒，Integration535 PASS+1 SKIP、2分55秒，合计727 PASS、0 FAIL。唯一跳过为隔离窗口站剪贴板创建，未用用户剪贴板替代。证据`capture-exit-full.log`及`capture-exit-full-trx/`。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.36
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.36-win-x64.zip -OutputDirectory artifacts/M8/rc36-package-validation -IncludeM8 -IncludeLanguages
```

打包与验证均exit0：20组423项功能检查全部通过，另有性能和6秒短测，共22组全部exit0；恢复入口92项通过。39份许可文件哈希匹配，3个运行时来自包内。证据`rc36-publish.log`、`rc36-package-validation.log`及`rc36-package-validation/validation.json`。

30热样本覆盖层P95=140.7477ms、采集P95=102.0269ms，含80ms准备等待；不含全局热键、工作台隐藏、录制让路或实际选区/复制，不能当作端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.36-win-x64.zip`，155,344,811 bytes，SHA256 `35002C8F4ED92873077191CD94D5A75035AF5A4BECE944BDA23FF421BE7A297F`。532个相对文档链接有效，diff格式检查通过。打包产生的无依赖win-x64空锁节点已恢复，无依赖变化。

包内文档是构建时快照，最终结果以本报告与外置validation.json为准。

## 待用户环境验证

1. 使用专用测试配置，分别在3/5/10秒倒计时、区域/取色覆盖层、长截图与录制选区显示时从托盘退出；确认没有残留覆盖层或稍后重新出现的窗口。
2. 在专用数据目录开启贴图恢复并制造可恢复的快照文件占用；截图过程中退出，确认保存失败后原图、贴图、原先显示的工具保留，可重新截图。解除文件占用后重试退出。
3. 在Win10、混合DPI、多屏负坐标、睡眠恢复、慢设备和真实键鼠下复核。上述自动化不等价于系统关机、强制断电或底层采集即时中断。

固定M7八小时证据不覆盖RC36；当前候选长稳和[发布门禁](../RELEASE_GATES.md)保持开放。下一阶段继续工具结果交付与核心截图/贴图的交互验证，仍以真实可运行行为为准。
