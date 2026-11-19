# M8：遮挡与导出临时内存 / RC17

2026-11-07，基于RC16 `8ab59d0`。M8继续进行，完整需求范围不变。

## 实现与追踪

| 需求 | 实现 | 验证 |
|---|---|---|
| EDT-001/005、NFR内存 | AnnotationRenderer.GetPrivacyPatch逐行取样；Render直接栅格复制 | PrivacyPerformanceTests两例实际进程：修改前固定哈希与线程托管分配上限 |
| EDT-002/004、T07/T08/T10 | 保留前置缓存、撤销与输出变换 | 联合PrivacyCompositionTests/AnnotationTests/EditorTransformsTests共68项通过 |
| 可复现性能证据 | App.Diagnostics.PrivacyPerformanceProbe、scripts/Measure-Privacy.ps1 | 1920×1080、3840×2160、8000×4000及1093×241自有图，首次/缓存/前置修改三阶段 |

见[ADR-0032](../ADR/0032-privacy-row-buffers.md)。无第三方依赖变化。原始00–12不修改，没有使用REA、反编译或逆向分析。

## 方法与实际数据

本机Win11 Pro25H2 build26200.9457，64GB RAM，开始前空闲约40.48GiB；SDK10.0.403/runtime10.0.14。每个尺寸运行独立实际App进程，软件渲染，自造不透明图、矩形边框和两层全图Mosaic/Blur；不读用户图、不创建窗口、不操作输入或剪贴板。后台请求每10ms采样Private/WS，不能保证捕获精确峰值。没有强制GC。

RenderMs只计同步Render，首次包含JIT/首次初始化；输出哈希在计时外按32行读取。ManagedAllocatedBytes仅Render线程的托管分配，不包括原生内存或其他线程。进程峰值覆盖夹具创建、三个Render和哈希；单次样本不是P95、完整热路径或所有设备结论。旧固定长测同时运行，未为测量停止。

| 尺寸 | 前→后采样Private峰值 MiB | 前→后首次 ms | 前→后缓存 ms | 前→后失效 ms | 前→后首次托管分配 bytes |
|---|---|---|---|---|---|
| 1920x1080 | 98.1 → 131.1 | 505.0439 → 491.0978 | 112.1152 → 109.9526 | 223.7447 → 222.5857 | 25,300,968 → 564,304 |
| 3840x2160 | 330.2 → 299.2 | 1239.7139 → 1156.7231 | 464.8609 → 437.5631 | 935.4758 → 888.1332 | 100,900,488 → 1,668,304 |
| 8000x4000 | 1151.9 → 906.0 | 3979.3858 → 3760.3290 | 1765.7911 → 1699.3747 | 3597.1550 → 3423.0662 | 388,999,360 → 5,632,520 |

四种尺寸全部三个阶段的BGRA输出SHA256与RC16参考相同；缓存阶段等于首次，前置颜色修改后不同。3200万像素首次托管分配显著下降，进程峰值约下降21%；1920×1080峰值却上升，不能宣称所有尺寸内存改善。仍有完整原生位图，界面线程仍阻塞数秒，NFR响应与内存门禁不整体关闭。

参考源文件和DLL保留在`artifacts/M8/privacy-memory-reference`：AnnotationRenderer.cs SHA256 `FA74854EA54B01755AA793816949C2F8C5B48FD1DA6B7E051A3E3BCDAA0D5BEA`，SnapFusion.Editor.dll `8B566A84A76B6D6D4AF7DF732767D903559F80661FF659900D27DD6E943566F4`。

## 命令、失败和回归

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Measure-Privacy.ps1 -OutputDirectory artifacts/M8/privacy-memory-before
./scripts/Measure-Privacy.ps1 -OutputDirectory artifacts/M8/privacy-memory-tiled
./scripts/Measure-Privacy.ps1 -OutputDirectory artifacts/M8/privacy-memory-striped
./scripts/Measure-Privacy.ps1 -OutputDirectory artifacts/M8/privacy-memory-final
./scripts/Measure-Privacy.ps1 -OutputDirectory artifacts/M8/privacy-memory-raster
$p=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--privacy-perf','artifacts/M8/privacy-memory-raster/1093x241','1093','241' -WindowStyle Hidden -PassThru
$p.WaitForExit()
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=PrivacyMemory.trx' --results-directory artifacts/M8/privacy-memory-targeted-fixed
./scripts/Test.ps1 -NoBuild
```

- before为修改前；tiled为被拒绝的分块重渲染：3200万像素峰值1190.3MiB、首次4197.154ms、哈希改变。日志/JSON保留，不计通过。
- striped仅逐行读取，哈希一致，峰值1028.5MiB；尝试追加导出改动时辅助编辑脚本因默认GBK读取UTF-8失败，改动没有发生，但后续测量已运行，故名称为final的目录实际上也是逐行版本的重复测量（1029.4MiB），不是最终实现。该脚本错误已改为显式UTF-8并检查退出码。
- raster才是逐行取样+导出栅格复制的最终实现，各进程exit0；上表取before/raster，原始JSON保留。
- 首次定向构建缺少System.IO引用，编译失败，日志privacy-memory-targeted.log；补引用后定向 **68 PASS/0 FAIL**，4秒，privacy-memory-targeted-fixed.log及独立TRX。
- 最终解决方案构建 **0警告/0错误**，1.18秒，privacy-memory-release-build.log。
- 完整回归 **512 PASS+1 SKIP**：Unit165 PASS（4秒）、Integration347 PASS/0 FAIL/1 SKIP（2分35秒）；独立日志与两份TRX保存在privacy-memory-full。唯一SKIP仍是隔离剪贴板窗口站不可用，不计通过。

## 后续验证

用自有4K/大图叠加两层遮挡，修改下层对象、撤销、裁剪、旋转，保存后逐像素回读，与修改前参考核对。分别记录首次/缓存/失效时的响应、Private/WS和取消行为。不要使用敏感图或真实剪贴板内容。当前仍同步合成，不能把本次内存改善当作消除界面卡顿；Win10、混合DPI、真实鼠标/键盘、常用粘贴应用、干净系统与当前候选长稳仍待验证。

## RC17实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.17
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.17-win-x64.zip -OutputDirectory artifacts/M8/rc17-package-validation -IncludeM8 -IncludeLanguages
./scripts/Measure-Privacy.ps1 -Executable artifacts/M8/rc17-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/rc17-privacy-memory
```

- ZIP `artifacts/packages/SnapFusion-0.8.0-rc.17-win-x64.zip`，**155,114,436 bytes**，SHA256 **325DC45269FB771B4871EFEED6EAE26850CDCF4EC48DE9800F681B70EBE0F7A4**。ZIP内文档是构建时快照，本仓库报告补充构建后验证；不改写已经检验的ZIP。
- 实包十组 **176功能项**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理＝19/11/21/44/10/11/5/17/19/19，全部exit0；39许可文件哈希一致，三个coreclr均来自包内。验证时清除DOTNET_ROOT/X64并限制PATH。原始validation.json与日志位于rc17-package-validation及同名.log。
- 30热样本覆盖层P95 **150.0354ms**，含80ms准备，仅测规定片段，不含全局热键或真实剪贴板；6秒负载通过，eightHourEvidence=false。
- 另用实际包执行大图诊断，三个尺寸每个三阶段的输出哈希均与RC16参考相同；下表为独立新进程的单次结果，仍不是速度统计结论。脚本设置本地DOTNET_ROOT，运行时来源以独立实包验证为证，不由此诊断单独推定。

| 尺寸 | 采样Private峰值 MiB | 首次/缓存/失效 ms | 首次托管分配 bytes |
|---|---|---|---|
| 1920x1080 | 131.0 | 513.0439 / 109.5811 / 222.1850 | 564,304 |
| 3840x2160 | 299.9 | 1163.4774 / 445.2879 / 899.8573 | 1,668,304 |
| 8000x4000 | 905.8 | 3891.2251 / 1751.8017 / 3455.7075 | 5,632,608 |

09:07:56读取原固定长测报告（运行PID38900），09:07:46记录负载15369.8418秒、1496轮、250次worker、20贴图，outcome=running，eightHourEvidence=false，最大轮次间隔10.9109秒。该进程使用M7 `20d9594`固定运行目录，未包含RC17，不能作为当前候选8小时稳定性证据。保持运行，不重启。下一阶段继续大图合成对界面响应的影响，同时保留全部设备与人工门禁；M8尚未完成。
