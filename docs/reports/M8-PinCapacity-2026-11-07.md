# M8：大图贴图初始尺寸与资源容量（RC21）

2026-11-07，基于RC20 `d6ac598`，修改前工作树干净。本轮属于实现/验证进展；M8继续进行，完整FR和日用替代验收未完成。本机Windows11 Pro25H2 build26200.9457、2560×1440@100%、RTX5060Ti、64GB，SDK10.0.403/runtime10.0.14。没有真实Windows10、8K或混合DPI设备测试。

## 实现与追踪

PIN-001/002、NFR-001/002：Core.Geometry.PinPlacement.Fit将初始贴图同时限制在工作区、单轴32767、100%与单窗1600万显示像素内。PinWindow使用该结果而不改变来源像素；PinManager原有总6400万来源/6400万显示/数量预算继续执行。相关[ADR-0036](../ADR/0036-initial-pin-surface-fit.md)。

问题算术复现：8000×4000来源图在7680×4280合成工作区，旧算法Zoom=.96，初始7680×3840＝29,491,200像素，被单窗16,000,000显示上限拒绝。新算法在创建前缩小显示；这是纯几何验证，不能宣称在8K硬件上跑过。

PinPlacementTests新增14例（含2000个固定种子组合），PinWindowTests新增真实两张3200万图保留原图、超限拒绝、关闭重建；PinCapacityProbe/`--pin-capacity`提供三批真实大图资源检查。没有依赖变更，无需新增许可证；未使用REA、逆向、网络或真实剪贴板/输入。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-restore --filter 'FullyQualifiedName~PinPlacementTests' --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/M8/pin-capacity-targeted
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~PinSessionTests' --logger 'trx;LogFileName=integration.trx' --results-directory artifacts/M8/pin-capacity-targeted
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
Start-Process -FilePath src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--pin-capacity','artifacts/M8/pin-capacity-apphost' -WindowStyle Hidden -PassThru
./scripts/Test.ps1 -NoBuild
```

- 定向Unit **14 PASS**（52ms），Integration **36 PASS**（18秒），共50项，无失败或跳过；独立TRX和pin-capacity-unit.log/integration.log保留。
- 完整构建exit0、0警告/0错误、2.17秒，pin-capacity-build.log。
- 真实App等待退出后exit0，**17/17 true、passed=true**，pin-capacity-apphost/report.json。三批共24张独立自建图片，原始来源每批6400万像素；拒绝额外1像素图后计数不变，全部原生窗口关闭、预算归零，窗口/图片弱引用在诊断GC后释放。
- 完整回归 **563 PASS / 0 FAIL / 1 SKIP**：Unit179 PASS（4秒），Integration384 PASS+1 SKIP（385总数，2分38秒）；exit0，pin-capacity-full.log及pin-capacity-full目录独立TRX保留。隔离剪贴板测试仍SKIP，未访问用户剪贴板。实际解压包已验证，见下。尚未发生代码或测试失败；初次rg的Windows通配符路径写法失败，改用-g筛选后正常读取，未影响文件。

## 源码真实程序资源样本

| 批次 | 来源 | 活跃Private/WS MiB | 关闭未主动GC Private MiB | 诊断GC后Private MiB | 关闭未主动GC GDI | API操作P95 ms |
|---|---|---:|---:|---:|---:|---:|
| 首批 | 2×8000×4000 | 587.1 / 635.9 | 571.7 | 298.8 | 11 | 184.0681 |
| 重复批 | 2×8000×4000 | 603.8 / 655.9 | 588.9 | 311.3 | 11 | 184.3486 |
| 20图 | 20×1600×2000 | 567.6 / 731.2 | 458.9 | 67.3 | 15 | 110.3959 |

初始暖身后GDI7；每批未主动GC关闭后GDI不超过固定基线+16。所观测活跃Private最高633,147,392 bytes、WS最高766,672,896 bytes，只是离散样本，不是连续采样峰值。创建到等待首帧的耗时包含造图和150ms调度等待，分别706.6814/696.8296/1537.2564ms，不是用户创建贴图耗时。

操作样本每图执行SetZoom(当前×.9)+SetOpacity(.8)，2/2/20个样本的P95不是鼠标到画面延迟，且大图184ms/20图110ms已经表明有待改进。没有宣称“20张复杂图无卡顿”。关闭后内存不立即回落，诊断GC仅用于区分持有对象和延迟清理；不能用GC后数值冒充产品空闲内存，也未在生产代码加GC。

## 待验与下一步

大图滚轮/透明度更新的同步成本与关闭后内存回落需要继续剖析。真实8K屏、100/125/150/200%混合DPI、连续物理拖动/滚轮、20张日常复杂图、当前候选8小时长稳仍待验。用户可用自有8000×4000 PNG贴出两张，检查原图导出尺寸、第三张超限提示、关闭后重试，并在高分辨率屏确认初始窗口可见且不因单张显示预算拒绝；只使用专用非敏感测试内容。

## RC21实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.21
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.21-win-x64.zip -OutputDirectory artifacts/M8/rc21-package-validation -IncludeM8 -IncludeLanguages
```

两命令exit0；日志rc21-publish.log / rc21-package-validation.log，validation.json及各组独立报告保留。ZIP **155,178,051 bytes**，SHA256 **97D3E9E42E877E783903335ECEDFE21035B49F7660A4BE25BB9FA6192C41BE59**。ZIP内文档是构建时快照，本仓库报告补齐包后结果；不修改已验证ZIP。

十四组功能 **217项通过**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理/后台预览/异步输出/后台导入/大图容量＝19/11/21/44/10/11/5/17/19/19/6/9/9/17。39许可证文件哈希一致、三个coreclr均从包内加载；验证时清空DOTNET_ROOT/X64并限制PATH。

| 实包批次 | 活跃Private/WS MiB | 关闭未主动GC Private MiB | 诊断GC后Private MiB | 关闭未主动GC GDI | API操作P95 ms |
|---|---:|---:|---:|---:|---:|
| 两张3200万首批 | 587.3 / 637.9 | 586.5 | 313.1 | 11 | 182.0130 |
| 两张3200万重复 | 603.3 / 655.7 | 588.4 | 313.1 | 11 | 180.8604 |
| 20张320万 | 578.9 / 743.2 | 465.3 | 64.9 | 15 | 88.6827 |

实包大图17项全true；活跃所观测Private最大632,602,624 bytes、WS最大779,333,632 bytes，仍是离散样本。API耗时和内存回落保留为后续问题，不以GC结果声称产品空闲达标。

实包30热样本覆盖层P95 **153.1820ms**、采集P95 112.8902ms，含80ms准备，不含全局热键/工作台隐藏/真实剪贴板；6.0112秒负载passed但eightHourEvidence=false。10:13:12核对旧长测PID38900仍存活且Responding=true，固定M7 `20d9594`报告负载19295.6319秒、1878轮、313次worker、20贴图，running/eightHourEvidence=false；不作RC21长稳，保持运行。M8和所有设备/人工/完整FR验收继续开放。
