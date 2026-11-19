# M8：长贴图缩放与原生尺寸 / RC10

2026-11-07，基于RC9 `a664905`。前一轮RC9已经提交并完成实际解压验证，属于有效进展。本轮推进PIN核心日用正确性；M8整体仍在进行。

## 缺陷与修复

2%布局的100×3000贴图在缩小、镜像、旋转及恢复时跳到5%；长截图初始适屏也可能低于5%。改为依据最长边计算最小可见比例，保留既有最大倍数和面积预算。

缩小测试还暴露真实HWND尺寸与预算不符：请求1×1实际2×2；只修最小限制后，100%原始尺寸的3000像素高度又被压成1460。现在通过公开WM_GETMINMAXINFO保持1..32767物理像素边界，WPF不再把超出桌面的长图强行压缩。原始图像、复制/保存、穿透和锁定规则不变；没有新增依赖、联网或数据采集。决策和官方依据见[ADR-0026](../ADR/0026-pin-physical-size-limits.md)。

## 需求到代码与测试

| 需求 | 实现 | 证据 |
|---|---|---|
| PIN-002，T11 | PinWindow.SetZoom/Hook/Native.MinMaxInfo | 小比例缩小不反向变大；1像素轴和真实HWND尺寸/预算 |
| PIN-004，T11 | 同一物理边界用于OriginalSize/Rotate90/Mirror | 横/竖长图100%、旋转后宽高交换，小比例变换不变倍率 |
| PIN-005，T13 | 原有PinSessionService.Restore调用SetZoom | 新增SmallZoomSnapshotRestoresActualPixelsAndPhysicalSize，真实PNG/manifest保存读取恢复及像素一致 |
| PIN-006 | 原有ApplyLayout与小比例布局 | 布局后缩小/旋转/镜像/恢复比例保持 |
| 发行与隔离 | PinInteractionProbe、Validate-Package.ps1 | 新增4项，RC10贴图交互至少19项；其余核心/worker隔离回归沿用 |

## 命令和真实结果

Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。测试只用自建图片、自有窗口与临时快照，不读取用户剪贴板，不注入全局输入，不修改系统设置。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~SmallLayoutZoom|FullyQualifiedName~LongImageCanShrink' --logger 'trx;LogFileName=PinSmallZoom.trx' --results-directory artifacts/M8/pin-small-zoom-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=PinSmallZoom.trx' --results-directory artifacts/M8/pin-small-zoom-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~LongImageCanShrink' --logger 'trx;LogFileName=PinMinimum.trx' --results-directory artifacts/M8/pin-minimum-diagnostic
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~LongImageCanShrink' --logger 'trx;LogFileName=PinMinimum.trx' --results-directory artifacts/M8/pin-minimum-rounding
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~LongImageCanShrink' --logger 'trx;LogFileName=PinMinimum.trx' --results-directory artifacts/M8/pin-minimum-native
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~SmallLayoutZoom|FullyQualifiedName~LongImageCanShrink|FullyQualifiedName~SmallZoomSnapshot' --logger 'trx;LogFileName=PinSmallZoom.trx' --results-directory artifacts/M8/pin-small-zoom-native-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PersistenceIntegrationTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~PinInteractionProbeTests' --logger 'trx;LogFileName=PinGeometry.trx' --results-directory artifacts/M8/pin-geometry-final
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
```

- 原代码5 FAIL/0 PASS（1秒）：缩小期望0.01818、实际0.05；其他小比例操作期望0.02、实际0.05。
- 初步动态比例修复25 PASS/1 FAIL（17秒）：1×1请求实际2×2；`pin-minimum-diagnostic`再次确认WPF/Actual均2×2、预算1。
- 增加SnapsToDevicePixels的试验仍1 FAIL（`pin-minimum-rounding`），已撤销这个无效改动。
- 原生最小值修复让1×1检查通过，但同例恢复100%失败：期望高度3000，实际1460（`pin-minimum-native`）。最终同时明确原生最大值后，6项定向全部通过（`pin-small-zoom-native-fixed`）。
- 最终联合 **48 PASS/0 FAIL/0 SKIP**，22秒，包含新增11例、既有资源/预算/持久化/布局与真实应用跨进程探针。TRX在`pin-geometry-final/PinGeometry.trx`，相应日志使用同名`.log`，均位于`artifacts/M8/`。
- 完整构建 **0警告/0错误**，2.05秒，`pin-geometry-build.log`。全量回归及实际候选包结果在后文记录，不用定向结果替代。

## 待人工验证

在专用账户使用一张自有长图，先缩到低于5%，连续滚轮缩小应继续变小；旋转/镜像后倍率保持，宽高按方向交换。选择原始尺寸后可超过屏幕，用拖动查看；显示缩放不改变复制/保存像素。主动启用贴图恢复，退出重启核对小比例与位置。用贴图管理恢复小比例布局并重复操作。检查1像素窄图、4K/混合DPI、负坐标显示器和真实鼠标锚点；本轮没有声称上述设备/物理输入已验收。

完整回归Unit165 PASS、Integration315 PASS/0 FAIL/1 SKIP（集成2分4秒），合计 **480 PASS+1 SKIP**。原始日志及两份TRX独立保留于`artifacts/M8/pin-geometry-full`，不覆盖此前失败证据。唯一跳过仍是隔离剪贴板窗口站不可用，未把它算作通过。

## RC10实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.10
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.10-win-x64.zip -OutputDirectory artifacts/M8/rc10-package-validation -IncludeM8 -IncludeLanguages
```

两条命令exit0。ZIP **155,063,397 bytes**，SHA256 `0AECF62263C4D5E0FF7986BD98D03B27AFCEF39D215434F0F3E14E135D23866F`。日志`artifacts/M8/rc10-publish.log`、`rc10-package-validation.log`，汇总`rc10-package-validation/validation.json`。移除SDK查找环境、限制PATH后，实际解压程序十组功能 **162 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理分别17/11/21/32/10/11/5/17/19/19。39份许可证文件与源码哈希一致，3个包内coreclr运行时均被观察到。

另有30个热样本，采集至覆盖层呈现P95 **150.0096ms**，包含80ms准备等待；不含完整全局热键到剪贴板。6秒短负载通过且窗口释放，eightHourEvidence=false，不算8小时证据，也不混入162项功能数。

原固定8小时进程PID38900、启动04:50:35，07:45:22仍响应，报告running：负载10425.88秒、1015周期、170次worker、20贴图。它早于RC10，不能证明本轮几何改动长稳。M8尚未完成，继续核心流程/失败恢复检查及长测观察；Win10、多屏DPI、真实输入、专用剪贴板和清洁系统门禁仍保留。
