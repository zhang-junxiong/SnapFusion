# M8：替换确认的版本与重入保护（RC37）

基于`3f7a3ac`，开始时Git工作树干净。使用当前Windows 11、项目内.NET 10 SDK、自有WPF窗口、生成图与隔离目录。没有安装/调用REA、逆向商业软件、操作外部进程或用户剪贴板；无新依赖及许可证变化。

## 需求、代码与测试

| 需求 | 代码 | 证据 |
|---|---|---|
| CAP-006、EDT-003 | `WorkbenchWindow.ConfirmReplace`绑定Editor引用/编辑修订；截图确认后检查取消 | `ReplacementConfirmationTests.cs`中的截图/文件×换图/修改四例及取消截图一例 |
| HIS-001、SCR-001、APP-002 | 共用`ConfirmReplace`拒绝嵌套、退出或已结束生命周期，异常后释放保护 | 两种嵌套确认、一种异常重试；原有`ScrollCaptureWindowTests`结果保留/重试回归 |
| EDT-003 | `Diagnostics/M4Probe.VerifyConfirmationVersionAsync` | 实际App导入确认期间的新版本/新会话保留、嵌套拒绝、再次确认四项；M4入口共52项 |

决定见[ADR-0052](../ADR/0052-bind-replacement-confirmation-to-editor-version.md)。对话框接受不再批准等待期间新增的修改。若确认期间发生版本变化，保留当前内容，用户可重新操作；不自动重试覆盖，也不提前提交待编辑字段。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ConfirmationCannotApprove|FullyQualifiedName~NestedReplacementCannot|FullyQualifiedName~FailedConfirmationReleases|FullyQualifiedName~CaptureCancellationDuringConfirmation' --logger 'trx;LogFileName=confirmation-before.trx' --results-directory artifacts/M8/confirmation-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ReplacementFlowTests|FullyQualifiedName~ScrollCaptureWindowTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=confirmation-targeted.trx' --results-directory artifacts/M8/confirmation-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$confirmationProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/confirmation-app' -WindowStyle Hidden -PassThru
$confirmationProbe.WaitForExit(); $confirmationProbe.Refresh(); $confirmationProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

修复前7 FAIL、1 PASS、3秒（`artifacts/M8/confirmation-before.log`及TRX）；失败确实发生在版本保留、嵌套拒绝及取消截图断言。修复后定向116 PASS、39秒（`confirmation-targeted.log`及TRX）。构建0警告/0错误、2.26秒（`confirmation-build.log`）。实际App M4入口52项全部true、exit0（`confirmation-app/m4-probe.json`）。

完整回归exit0：Unit192 PASS、6秒，Integration543 PASS+1 SKIP、3分9秒；合计735 PASS、0 FAIL。唯一跳过为隔离窗口站剪贴板创建，未用用户剪贴板替代。证据`confirmation-full.log`及`confirmation-full-trx/`。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.37
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.37-win-x64.zip -OutputDirectory artifacts/M8/rc37-package-validation -IncludeM8 -IncludeLanguages
```

打包与实包验证均exit0：20组427项功能检查通过，另有性能和6秒短测，共22组全部exit0；M4入口52项与恢复入口92项均通过。39份许可文件哈希匹配，三个运行时来自包内。证据`rc37-publish.log`、`rc37-package-validation.log`及`rc37-package-validation/validation.json`。

30热样本覆盖层P95=140.7032ms、采集P95=102.3246ms，含80ms准备等待，不含全局热键、工作台隐藏、录制让路和实际选区/复制，不是完整端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.37-win-x64.zip`，155,352,235 bytes，SHA256 `D8C59807B85F2737444084AB2597571526E1181D8F4F2D014CD97500CD39C3A2`。541个相对文档链接有效，diff格式检查通过；打包产生的无依赖win-x64空锁节点已恢复，无依赖变化。

包内文档为构建时快照，最终结果以本报告和外置validation.json为准。

## 待用户执行

1. 专用测试配置中，保留未输出的文字、形状和属性字段修改；从截图、文件、历史、长截图或二维码工具请求替换。在原生确认框选择取消，确认当前图片和修改均保留。
2. 在两个操作先后完成时观察确认框，不应叠加两个替换确认。若等待时版本变化，旧确认应失效；再次明确请求后才替换。长截图拒绝后应保留完整结果并可再次交付。
3. 验证待编辑属性字段失焦提交后需要重试的反馈，以及真实托盘退出/全局截图交错。自动化使用嵌套Dispatcher替代人工操作确认框，不能宣称已完成物理输入测试。

Win10、混合DPI、完整端到端性能与当前候选长稳仍待验，固定M7八小时证据不覆盖RC37。[发布门禁](../RELEASE_GATES.md)保持开放。下一阶段继续审计工具交付后的反馈与重试，以及核心截图/贴图的实际交互。
