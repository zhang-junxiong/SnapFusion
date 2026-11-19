# M8：截图按钮流程与窗口过渡残影（RC46）

基于`24b4e04`，开始时Git工作树干净。本机Windows 11、项目内.NET 10 SDK，自有纯色窗口、隔离配置和目录；未读取用户剪贴板、未启动真实录制、没有图像落盘或上传。无新增依赖，无REA或商业软件分析。

## 需求→代码→测试

| 需求 | 实现 | 验证 |
|---|---|---|
| CAP-002、CAP-006 | WorkbenchWindow.CaptureAsync、CaptureWindowTransitions | CapturePathProbeTests/实际App：工作台和管理窗隐藏后整帧一致、取消保留、方向键和Enter交付、原生HWND释放 |
| CAP-008、SCR-001、REC-001 | 同一作用域覆盖取色、StartScrollCaptureAsync、StartRecordingAsync | 取色/长截图/录制区域/录制窗口选区分别取消，恢复窗口和原编辑器 |
| NFR-001 | CapturePathProbe从真实按钮处理至覆盖层呈现 | 1冷+30热样本，包含隐藏、80ms等待、GDI、全帧校验、ContentRendered、ApplicationIdle、DwmFlush |
| NFR-004、APP-002 | 原捕获取消/退出及失败恢复路径 | WorkbenchPersistenceTests、SelectionUiTests及新的跨进程探针 |

决定与微软官方来源见[ADR-0061](../ADR/0061-hide-capture-windows-without-dwm-transitions.md)。固定80ms等待未增加；仅对本应用窗口临时关闭过渡。

## 失败证据与修正

初始构建0警告/0错误、2.70秒。`capture-path-initial/report.json`在setup失败：新探针未等待布局、未展开工具区即查询按钮。修正夹具后，`capture-path-second`在sample-0超时；增加安全元数据定位的`capture-path-third`显示采集时两窗均已隐藏，但首次像素不匹配偏移553936，验证帧数0。所有失败报告保留，未计为通过。

仅在主截图入口加入窗口过渡作用域后的`capture-path-transitions/report.json`：exit0、15项全部通过、33帧完整一致；按钮至采集热P95=108.7447ms、至覆盖层热P95=153.2421ms、冷样本175.0291ms。随后将同样修复覆盖长截图/录制选区，并扩展为19项、37帧。该15项复验实际启动命令如下（最终版本采用同一开关，目录必须为空）：

```powershell
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--capture-path','artifacts/M8/capture-path-transitions' -WindowStyle Hidden -PassThru
$p.WaitForExit(); $p.Refresh(); $p.ExitCode
```

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~CapturePathProbeTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~SelectionUiTests' --logger 'trx;LogFileName=capture-path-targeted.trx' --results-directory artifacts/M8/capture-path-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
./scripts/Publish.ps1 -Version 0.8.0-rc.46
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.46-win-x64.zip -OutputDirectory artifacts/M8/rc46-package-validation -IncludeM8 -IncludeLanguages
```

定向94 PASS、0 FAIL、50秒（`capture-path-targeted.log`及TRX）；跨进程报告`capture-path-integration-7abfef83662d4d3e8685f7195ab8e3d8/report.json`19项全true、37帧、热覆盖层P95=156.4220ms、冷168.6412ms。最终构建0警告/0错误、1.70秒（`capture-path-build.log`）。619个文档相对链接有效，`git -c core.safecrlf=false diff --check`通过。完整回归exit0：Unit192 PASS、6秒；Integration600 PASS+1 SKIP、3分31秒；合计792 PASS、0 FAIL（`capture-path-full.log`及`capture-path-full-trx`）。唯一跳过是隔离窗口站剪贴板，未使用用户剪贴板替代。发布及验证exit0：`rc46-package-validation/validation.json`记录23个子进程全部exit0，21组功能检查476项全通过，另含性能和6秒稳定性冒烟；39份许可文件哈希一致，三个运行时均来自包内。ZIP155,435,837 bytes，SHA256 `1A60E6457A60A6677AE23C3C16EE20C0EB2BFB68B1FD62C80D788B941A2F1C7B`。实包截图流程19项全true、37帧完整一致；按钮至采集热P95=108.7251ms、至选区热P95=153.3481ms、冷178.0000ms。旧片段探针热P95=140.6807ms、冷221.8945ms；两个口径不可合并。完整回归中的新流程报告`capture-path-integration-01a6c5de22b14841b8c4ef1fe5797dca`也有19项、37帧通过，热P95=150.0779ms。日志及原始报告保留于`artifacts/M8/capture-path-*`、`rc46-*`。包内文档是构建时快照，最终证据以本报告和外置validation.json为准。

## 待用户执行

1. 打开工作台和贴图管理，连续从按钮及全局热键截图，确认冻结帧没有工作台、工具窗的淡出残影；分别取消和确认选区，核对原图保留与新图交付。
2. 对取色、长截图、录制区域、录制窗口的选区入口重复上述过程；取消后检查工具恢复，未启动任务不应产生录制文件。
3. 在真实录制/滚动任务活动期间触发核心截图，核对让路、继续使用和退出；本轮没有把空闲选区测试算作活动录制验证。
4. Win10、混合DPI/多屏、HDR、RDP、不同动画设置、物理输入、真实全局热键、剪贴板及当前候选长稳仍待验。

下一阶段验证活动录制让路与故障时的核心截图响应，继续截图/贴图日用流程及发布门禁，M8开放，不能声明完整替代验收通过。
