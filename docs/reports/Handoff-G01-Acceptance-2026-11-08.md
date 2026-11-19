# G01 验收与修复记录

验收人：原Codex。日期：2026-11-08（Asia/Shanghai）。送验HEAD：`ef0b0ba00ed9553cf72528fb9cf15d11699ba788`。本记录接续[开发送验报告](Handoff-G01-2026-11-08.md)，保留原R1/R2失败，不覆盖旧证据。

## 审查发现与已实施修复

1. **测试采集越过自有窗口**：原夹具将20×20前景子窗口中心移到指针处，父窗口右缘距指针120px；原320px宽居中采集范围右缘距指针160px，远离屏幕边缘时会多采夹具外40px。验收修复为父窗口与虚拟桌面交集内选取采集范围，断言采集/候选完整包含关系，并用自有纯色图逐像素验证。旧产物保留，不重新展示或外发其中可能存在的夹具外内容。
2. **冻结断言无效**：删除同一局部变量的两条Assert.Same；独立复制冻结像素。自有测试进程通过显式测试消息从红色变为绿色，采集前后核对真实GDI帧；覆盖层Tab三次回绕后仍输出红色，PNG回读逐字节一致，确认后源窗口仍为绿色。此证明的是冻结内容保持，不声称直接计数了所有采集API调用。
3. **证据准确性与清理**：候选“已裁剪”从非空相交改为完整包含断言；取消用例不再在JSON中硬写未执行的候选排除检查为true；Process观察对象显式释放；STA测试完成后等待线程和Dispatcher退出。Esc证据以返回null和窗口句柄释放为主，某个从未写入的cancel.png不存在不能单独证明所有磁盘副作用已验收。
4. **GDI计数测试隔离不足**：原测试在运行过大量WPF测试的同一进程比较全进程计数，无法区分本循环资源与此前对象延迟回收。改在只运行该原生PoC的独立自有进程测500循环，仍要求正常组GDI/USER精确相等。另增加保留一个位图和释放一个基线位图的正反对照，严格要求GDI变化+1/-1，不放宽计数容差、不忽略下降。

这次验收只修改三个测试文件，没有修改生产代码。`CaptureOverlayWindow`三个只读诊断属性接受保留：返回候选副本、不改状态、不进入生产调用路径。相对交接基线`362c87c`，它们仍是9行产品源码新增；“产品代码零改动”仅适用于`eb5fea5`之后的特定差异区间，不能泛指整个G01。

## 原始失败的时序核查

直接读取qa02完整TRX，当前测试项目关闭并行：

| 事件 | 本地时间 |
|---|---|
| GDI计数29→27失败 | 03:39:00.0379023至03:39:00.1041589 |
| 录制租约失败 | 03:41:36.6918671至03:41:37.7941639 |
| G01零偏移用例开始 | 03:42:06.8164488 |
| G01取消用例开始 | 03:42:07.0656579 |
| G01确认用例开始 | 03:42:07.6637288 |

因此本轮GDI下降发生在新增G01窗口测试之前，不能解释为这些测试已经执行后留下的资源回收。原下降的具体两个GDI对象没有被追溯，仍不声称已经定位其真实持有者；其他先前UI用例/进程级观测干扰也未逐个归因。隔离修复解决测量归属问题，不把qa02失败改写成通过。时序摘录保存在`artifacts/handoff/G01/reviewer-original-order.json`。

录制租约失败属于既有症状复现，根因与最终修复留G07B；不因本轮专项成功关闭，也不把“代码未改”当作完整因果证明。

## 当前已取得的验收证据

- `reviewer-r1.log`及TRX：补强后的G01三例和窗口生命周期五例，8 PASS，4秒，exit0。
- `reviewer-resources.log`：新增子进程清理WaitForExitAsync未显式传取消令牌，xUnit1051编译失败；补显式清理令牌后再运行，保留本日志。
- `reviewer-resources-fixed.log`及TRX：3 PASS，736ms。正常组GDI4→4/USER1→1；保留位图组4→5；释放基线位图组5→4，USER均1→1。三个子进程exit0。
- `reviewer-build.log`：完整Release构建0警告/0错误，2.31秒，exit0。
- `reviewer-unit.log`及TRX：202 PASS，6秒，exit0。
- `reviewer-targeted.log`及TRX：G01、窗口生命周期、选区、冻结截图和三个资源测量用例共14 PASS，7秒，exit0。
- 当前验收测试环境为既有Windows11实机/单屏100%，输入为原生消息及仅移动自有窗口，不是物理键鼠验收。
- 定向确认PNG的SHA256为`14208744a80a5f7fadc20e4514881d6508717fb56ad181e711228a16d3839ac0`。独立像素断言验证红色冻结输出与绿色当前源图不同；查看了tab-0/tab-1实际渲染，窗口序号1/3→2/3，候选20×20→100×100，确有界面反馈。

全部本次日志位于`artifacts/handoff/G01/`的`reviewer-*`文件或目录，TRX位于`reviewer-tests/`，每次证据使用新目录。完整结果和最终决定见下。

## 未关闭的范围与下一阶段要求

- G01只覆盖本机矩形前景分支过滤、零偏移/RTL局部、原生消息Tab/确认/取消闭环；不等于CAP-004全验收或正式发布。
- 阴影语义、透明/非矩形控件、物理热键/鼠标、复杂应用的完整入口、混合DPI与其他平台保持G02/G09范围。
- ADR中“有上界”须限于单条祖先链深度256；`.Take(64)`发生在完整FindCandidates之后，只限制界面候选展示，**不限制原生枚举总量/耗时**。80ms是查询节流而非完成期限。当前五窗口样本不证明大量或深层子窗口性能，G02需补复杂窗口成本与响应证据。
- CandidateError实际故障注入仍未执行，不能把静态catch分支审查说成动态验证。
- `.lease`、原生光标首帧、既往区域背景像素差异、T09剪贴板、硬件与最终固定候选长稳/发布门禁继续开放。
- `deliverables/software-company/snapfusion-g01/`两份过程文档保留原文件、不删除、不纳入Git。有效决策以docs/基线、ADR、任务卡和验收记录为准，后续Agent不应把额外“最多两轮/常规测试修复请示”等内部流程扩大成用户要求。

## 本次实际执行命令

从项目根运行，输出分别保存为上述reviewer日志；所有证据目录均为本次新建。下面列出实际命令，省略的只有日志重定向，不是下一轮计划。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=reviewer-unit.trx' --results-directory artifacts/handoff/G01/reviewer-tests
$env:SNAPFUSION_G01_EVIDENCE_DIR=Join-Path (Get-Location) 'artifacts/handoff/G01/reviewer-targeted'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~G01OverlayClosedLoopTests|FullyQualifiedName~WindowLocatorLifecycleTests|FullyQualifiedName~SelectionUiTests|FullyQualifiedName~FrozenWindowCaptureTests|FullyQualifiedName~Win32CursorRasterPocReleasesCopiedIconsMasksAndDibResources' --logger 'trx;LogFileName=reviewer-targeted.trx' --results-directory artifacts/handoff/G01/reviewer-tests
$env:SNAPFUSION_G01_EVIDENCE_DIR=Join-Path (Get-Location) 'artifacts/handoff/G01/reviewer-full'
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/handoff/G01/reviewer-full-cursor'
Remove-Item Env:SNAPFUSION_CURSOR_RASTER_EVIDENCE -ErrorAction SilentlyContinue
Remove-Item Env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE -ErrorAction SilentlyContinue
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=reviewer-full.trx' --results-directory artifacts/handoff/G01/reviewer-tests
```

原始补修验证命令：将上述集成filter设为`FullyQualifiedName~G01OverlayClosedLoopTests|FullyQualifiedName~WindowLocatorLifecycleTests`，使用`-c Release --no-restore`和`reviewer-r1.trx`；资源用例filter为`FullyQualifiedName~Win32CursorRasterPocReleasesCopiedIconsMasksAndDibResources`，同样构建后运行，TRX为`reviewer-resources-fixed.trx`。资源首轮编译失败未运行测试，不计PASS。

## 完整回归与验收决定

最终验收代码提交：`a74708a583d0253c6984adc3dd3cc7290fff988b`。后续验收文档提交不改变这些测试代码。完整Integration为**771 PASS / 1 FAIL / 5 SKIP，777总计，6分8秒，exit1**；与Unit合计973 PASS/1 FAIL/5 SKIP。G01三例及三个隔离资源用例在完整回归中均PASS，正常资源组仍GDI4→4/USER1→1。不是全绿发布结论。

唯一FAIL为`CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased`的`.lease`共享冲突，仍留G07B。新增失败目录`C:\Users\14852\AppData\Local\Temp\SnapFusion-recording-test-9680ff3a5979486a8666226b75d5668f`及日志保留，禁止清理来掩盖失败。五个SKIP仍为四个显式光标诊断和T09隔离剪贴板，均不计通过。原R1/R2报告不改写。

`reviewer-evidence-hashes.json`归档本轮88个证据文件；清单本身SHA256为`d79942ff3a6e91daac9ad83ba75d713ff8319160c741cae0512dcb7a7fafec5e`。未重发包、未修改RC60固定ZIP、未push/merge/发布。

**验收结论：G01限定范围验收通过，允许开发Agent进入G02；不允许直接进入G03或更后阶段。** 接受的范围是当前窗口前景分支修复、局部坐标/状态回归及真实覆盖层消息闭环。接受只读诊断属性；无效冻结断言、越界采集、测试线程清理与资源测量归属问题已由验收人修正。此结论不把全部G01计划文字、CAP-004、NFR-003或M8判为完全完成。

明确带入G02的未完成项：大量/深层子窗口压力与实际响应、窗口阴影语义、复杂透明/非矩形场景、完整截图入口与异常降级验证。真实物理输入和平台设备证据按G02/G09逐项处理。`.lease`根因仍在G07B，不因此任意扩大本次修复；若G02发现它造成实际核心截图不可用或数据丢失，应立即回报并按核心优先处理，不等到G07B才报告。

开发Agent必须从包含`a74708a`和本验收文档的最新HEAD继续，不可回退到`ef0b0ba`覆盖验收修复。下一任务见[tasks/Handoff-G02.md](../../tasks/Handoff-G02.md)，完成后再次停等原Codex验收。
