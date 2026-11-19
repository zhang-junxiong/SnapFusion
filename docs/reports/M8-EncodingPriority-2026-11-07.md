# M8：导出编码为核心截图让路

基于`032535f`，开始工作树干净。原计划继续长动画质量/负载检查时，发现更直接违反核心优先要求的编码暂停缺口，优先修复；长动画颜色稳定性仍开放。实际环境为Windows 11单屏100%，不代表Windows 10、混合DPI或物理热键验收。版本RC55，无新依赖、REA、逆向或上传行为。

## 需求→代码→测试

REC-001/002、NFR-004 → RecordingEngine.Handle/PauseEncoding/BeginRecovery、RecordingMessages.EncodingPaused、RecordingWorkerClient.SendAsync、RecordingWindow → RecordingEncodingPriorityTests的八例真实工作进程/UI集成测试；沿用RecordingCapturePriorityTests的队列超时、进程终止和工作台恢复测试。决策见[ADR-0071](../ADR/0071-pause-encoding-for-core-capture.md)。

## 失败证据与修复

旧Pause只处理Recording，Encoding时返回成功并继续Tick。先加入GIF/MP4各恢复/取消两例真实工作台截图测试，旧实现4 FAIL（encoding-priority-before.log/TRX），状态均仍为Encoding。新增EncodingPaused后，在帧边界暂停并保留已完成进度；首帧前的背景校验取消并等待资源释放，之后可重新校验。超过250ms仍走既有终止/恢复边界。

第一次修复后四例走到暂存文件校验，但测试用File.ReadAllBytes的共享模式与仍打开的写句柄冲突，4 FAIL（encoding-priority-first）。仅把测试读取改为FileShare.ReadWrite|Delete的只读流，不改变产品锁或断言；随后4 PASS、8秒（encoding-priority-shared-read）。补充首帧前暂停和关闭路径时，两次编译因测试取消令牌分析失败，日志complete/complete2保留；补齐令牌后8 PASS、14秒（encoding-priority-complete3）。

六条实际UI路径使用各40帧640×360的高色数本机生成作业，GIF/MP4各继续、取消、关闭。实际工作台CaptureAsync捕获自有窗口区域；不是直接调用编码引擎或伪状态。检查同一worker、编码暂停状态、350ms后帧数及临时输出SHA256不变、按钮文字和禁用状态。继续路径还通过真实暂停/继续按钮再暂停一次，最终GIF和MP4独立解码40帧、总长4秒；取消/关闭后帧仍可恢复，临时导出删除；全部原PNG和清单哈希不变。另两例120帧作业在首帧前暂停，校验租约可实际重新打开，编码/开始命令被拒绝，随后恢复或取消成功。

可选SNAPFUSION_ENCODING_EVIDENCE仅用于测试，自有录制窗口截图存到指定证据目录；默认产品不生成这些截图。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel --logger 'trx;LogFileName=encoding-priority-before.trx' --results-directory artifacts/M8/encoding-priority-trx
# 同一过滤器依次记录first与shared-read；扩充八例后记录complete、complete2、complete3。
$env:SNAPFUSION_ENCODING_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/encoding-priority-ui'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~RecordingWorkerTests|FullyQualifiedName~RecordingGifTests|FullyQualifiedName~RecordingMp4Tests' --logger 'trx;LogFileName=encoding-priority-related.trx' --results-directory artifacts/M8/encoding-priority-trx
```

相关回归53 PASS、58秒（encoding-priority-related）。其中六次实际工作台截图耗时分别为GIF继续202.7ms、取消160.7ms、关闭169.7ms；MP4继续103.1ms、取消105.2ms、关闭101.7ms，暂停时已编码3帧或9–10帧。同一worker继续完成，两个早期暂停例均encoded=0、total=0。这不是物理热键→覆盖层P95，测试传入自有选区直接捕获，不含交互选区耗时。

已查看自有WPF窗口渲染证据：暂停说明、进度条、“继续编码”“取消编码”和禁用操作清晰，原布局未新增占位区域。截图是实际窗口Visual渲染，不冒充物理键盘/鼠标操作。

![GIF暂停窗口](../../artifacts/M8/encoding-priority-ui/paused-Gif-0.png)

完整检查在没有证据环境变量的独立上下文执行：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc55-unit.trx' --results-directory artifacts/M8/rc55-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc55-integration.trx' --results-directory artifacts/M8/rc55-trx
```

构建0警告/0错误、2.87秒；单测192 PASS、6秒；完整集成695 PASS + 1 SKIP、4分17秒，总计887 PASS + 1 SKIP。跳过的隔离剪贴板例不计为通过；两项已知间歇性问题此次未复现，仍不关闭。实包验证也已通过，详情见下文。日志位于artifacts/M8，专项TRX位于encoding-priority-trx，完整TRX位于rc55-trx。

## 固定RC55候选包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.55
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.55-win-x64.zip -OutputDirectory artifacts/M8/rc55-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc55-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc55 -NoBuild
```

固定ZIP大小155561884字节，SHA256 `03E80E8B9F471E351EDB94628AD7CD383CD42CD818C173B3FB80D134E78CCBA4`。23个子进程全部退出0，21组功能检查484项通过，39个许可文件哈希和3个包内运行时通过。实际按钮到覆盖层P95=156.5489ms；旧采集切片P95=109.7317ms，两种口径不混用。短测不冒充8小时。日志rc55-publish.log、rc55-package-validation.log和固定validation.json保留；包内文档为封包快照，最终结果以本工作区报告为准，不重写ZIP。

正常入口14项全部通过，7个App进程退出0，辅助进程32556退出0，2026-11-07 22:19:23 +08:00完成；failure为空，无超时，探针自有配置已归档，默认配置目录随后不存在。本轮未重跑透明度102项或文件输出52项，也未模拟物理输入。

为验证新增行为确实来自包内组件，新建独立测试目录，复制源码UI测试宿主但排除原recorder，再复制已解压候选包recorder。198个文件逐一SHA256一致，记录在rc55-package-encoder-tests/recorder-copy-verification.json。该范围是源码UI测试宿主加真实包内录制组件，不冒充普通入口完整UI故障注入。

```powershell
$testSource=(Resolve-Path 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows').Path
$recorderSource=(Resolve-Path 'artifacts/M8/rc55-package-validation/package/recorder').Path
$harnessRoot=Join-Path (Get-Location) 'artifacts/M8/rc55-package-encoder-tests'
if(Test-Path -LiteralPath $harnessRoot){throw 'A fresh evidence directory is required.'}
New-Item -ItemType Directory -Path $harnessRoot|Out-Null
Get-ChildItem -LiteralPath $testSource|Where-Object Name -ne 'recorder'|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $harnessRoot -Recurse}
Copy-Item -LiteralPath $recorderSource -Destination (Join-Path $harnessRoot 'recorder') -Recurse
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_ENCODING_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc55-package-encoder-evidence'
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc55-package-encoder-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel' '--logger:trx;LogFileName=rc55-package-encoder.trx' '--ResultsDirectory:artifacts/M8/rc55-trx'
```

新增八例在固定包组件上8 PASS、14秒（rc55-package-encoder.log/TRX）。六条UI路径的截图样本102.4–204.6ms，暂停点GIF第3帧、MP4第10帧；两条校验阶段样本均尚未编码首帧。真实继续、取消、关闭、重复暂停、独立解码、临时文件与原帧哈希断言全部通过。样本不是物理热键P95，不把204.6ms隐藏或按200ms目标记为通过。

22:19:50复核原RC47长测PID40448，启动时间和程序路径均匹配，负载19169.27秒，outcome=running、failure=null，仍未到8小时；不作为RC55长稳验收。

## 未关闭门禁

此前租约共享冲突与区域背景像素异常仍开放，单轮通过不能证明根因消失。长动画跨帧颜色变化、极限分辨率和内存压力、Win10/混合DPI/物理输入仍需继续。固定RC47长测独立运行，不能作为RC55长稳结果。M8不关闭。

## 待用户环境执行的交互验证

1. 在Win10及混合DPI设备上解压候选包，使用自己允许录制的测试窗口生成一段录制，分别导出GIF和MP4。
2. 导出进度尚未完成时，通过实际截图热键截取自有测试区域，检查截图正常进入编辑、录制窗显示“编码已暂停”，等待后进度不再增长。
3. 实际鼠标点击“继续编码”，确认完成导出可播放、帧顺序/总长正确；再分别验证暂停后取消和关闭，重新打开“录制恢复”可找到原帧。
4. 对4K和复杂高色数内容单独记录截图响应；若触发原有250ms终止保护，应明确显示中断，刷新恢复后可重新导出，不把这种情形记为“保留编码进度”。

这些步骤尚未替代真实用户输入执行，设备矩阵继续见发布门禁。
