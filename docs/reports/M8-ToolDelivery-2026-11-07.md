# M8：二维码交付反馈与重试（RC38）

基于`f127f7d`，修改前Git工作树干净。当前Windows 11、项目内.NET 10 SDK，使用生成图、真实二维码worker、自有WPF窗口与隔离目录。不调用REA、不分析商业软件、不操作用户剪贴板或注入全局输入；无新依赖及许可证变化。

## 需求→代码→测试

| 需求 | 实现 | 证据 |
|---|---|---|
| AUX-001、EDT-003、PIN-001 | `AdvancedToolsWindow`两个图像交付回调返回bool；仅接受时报告成功，拒绝保留图像并提示重试 | `AdvancedDeliveryTests.cs`四例，真实生成二维码，拒绝/异常后同一Bitmap重试成功 |
| APP-002、AUX-001 | `WorkbenchWindow.OpenAdvancedToolsAsync`在退出/替换取消时返回false，实际交付后true | `WorkbenchToolDeliveryTests.cs`两例：持有快照存储门、文件锁制造失败，工作台拒绝后恢复并接受重试 |
| AUX-001 | `M4Probe.VerifyToolDeliveryAsync`；其余工具构造调用点显式返回交付结果 | App新增四项，总56项；拒绝截图`qr-pin-rejected.png`、`qr-edit-rejected.png` |

决定见[ADR-0053](../ADR/0053-acknowledge-tool-image-delivery.md)。本次只更正反馈和交付契约，不用清空结果或重复生成来处理取消。历史写入失败与已经完成的图像交付仍为不同结果。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~RejectedOrFailedQrDelivery' --logger 'trx;LogFileName=tool-delivery-before.trx' --results-directory artifacts/M8/tool-delivery-before-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~ToolWindowLayoutTests|FullyQualifiedName~ReplacementFlowTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=tool-delivery-verified.trx' --results-directory artifacts/M8/tool-delivery-verified-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$deliveryProbe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/tool-delivery-app' -WindowStyle Hidden -PassThru
$deliveryProbe.WaitForExit(); $deliveryProbe.Refresh(); $deliveryProbe.ExitCode
./scripts/Test.ps1 -NoBuild
```

修复前2 FAIL/2 PASS、2秒，失败断言为拒绝后仍出现成功反馈（`artifacts/M8/tool-delivery-before.log`及TRX）。首轮定向43 PASS、14秒（`tool-delivery-targeted.log`），增加真实工作台边界用例后114 PASS、40秒（`tool-delivery-verified.log`及TRX）。构建0警告/0错误、1.27秒（`tool-delivery-build.log`）。实际App56项全部true、exit0（`tool-delivery-app/m4-probe.json`）。已查看`qr-edit-rejected.png`：生成图完整，底部拒绝/重试说明可见，不含用户内容。

完整回归exit0：Unit192 PASS、6秒，Integration549 PASS+1 SKIP、3分1秒；合计741 PASS、0 FAIL。唯一跳过为隔离窗口站剪贴板创建，未使用用户剪贴板替代。证据`tool-delivery-full.log`及`tool-delivery-full-trx/`。

## 实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.38
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.38-win-x64.zip -OutputDirectory artifacts/M8/rc38-package-validation -IncludeM8 -IncludeLanguages
```

打包与实包验证均exit0：20组431项功能检查通过，另有性能和6秒短测，共22组全部exit0；M4入口56项、恢复入口92项通过。39份许可文件哈希匹配，三个运行时来自包内。证据`rc38-publish.log`、`rc38-package-validation.log`及`rc38-package-validation/validation.json`。

30热样本覆盖层P95=143.8052ms、采集P95=100.2017ms，含80ms准备等待，不含全局热键、工作台隐藏、录制让路与实际选区/复制，不是完整端到端指标。ZIP `artifacts/packages/SnapFusion-0.8.0-rc.38-win-x64.zip`，155,359,586 bytes，SHA256 `C00E4EFC576DAFAC5D2C0229B9DB7B944A422405EEE312C09ACD192368C602AB`。550个相对文档链接有效，diff格式检查通过；打包产生的无依赖win-x64空锁节点已恢复，无依赖变化。

包内文档为构建时快照，最终结果以本报告与外置validation.json为准。

## 待用户执行

1. 工作台保留未输出标注，生成二维码后点击“二维码回到编辑器”，在原生确认框取消。原图应不变，工具应提示尚未替换，二维码仍可复制、保存或重试；重新点击并确认后才显示成功。
2. 在专用测试会话达到贴图数量/面积限制后“贴出二维码”，确认错误不清空二维码；释放一张贴图后重试。该完整人工场景仍待执行，自动化覆盖拒绝和异常回调及既有容量规则。
3. 开启贴图恢复并在专用目录制造可恢复文件占用，退出失败后继续使用工具；再解除占用并正常退出。

真实键鼠、Win10、混合DPI、外部剪贴板和当前候选长稳继续待验；固定M7八小时证据不覆盖RC38。[发布门禁](../RELEASE_GATES.md)保持开放。后续继续检查历史/长截图等交付反馈的一致性及日常核心操作。
