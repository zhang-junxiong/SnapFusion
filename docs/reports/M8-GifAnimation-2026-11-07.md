# M8：GIF动画静止区域保真与资源验证

基于`f122e8c`，开始工作树干净。版本RC56；Windows 11单屏100%，无REA/逆向、无新增第三方依赖，全部图像为测试生成的本机内容。

## 需求→代码→测试

REC-001/002、NFR-004 → BgraGifWriter的相邻复杂帧缓冲、NativeGifWriter的透明索引与逐帧元数据 → GifAnimationTests四例（120帧运动、两种alpha/精确帧重置、场景切换）及GifAnimationWorkerTests一例（1280×720真实worker、120帧）。GifFrameComposer按WIC原始帧元数据合成，GifSystemPlayback独立使用系统GDI+核对播放帧；原RecordingGifTests、RecordingWorkerTests及RecordingMp4Tests继续回归。见[ADR-0072](../ADR/0072-gif-delta-transparency-for-stable-colors.md)。

## 先失败，再修复

animation-first：1 FAIL。120帧/15fps样例总长800厘秒、帧序正确，最大平均RGB误差3.0253，但源像素不变的背景发生平均3.2137、99%分位17的跨帧变化；测试预设门槛分别为3和16。旧文件720370字节，编码771.6ms。

以GIF透明索引保留未变化的复杂帧像素，保持完整画布和Disposal=1；只有连续复杂帧启用，低色数整帧精确路径继续重置画面。animation-delta-first 1 PASS，编码566.1ms，最大平均误差3.0488、静止区变化0，文件184031字节。该首轮测试总耗时71秒，瓶颈是测试合成器在每个透明像素重复查询COM元数据；将查询移到每帧一次后消除测试自身开销，产品编码逻辑未因此变化。

一次扩充脚本因匹配断言失败，没有创建HD测试；animation-long实际只跑了12例，不作为HD证据。随后实际创建后animation-long2为13 PASS、8秒，120帧720p实际worker编码3653.5ms，峰值工作集84545536字节，后段私有内存比第20帧附近多5345280字节。失败/中间日志保留，没有冒称未执行的测试通过。

相关回归animation-related为57 PASS、1分02秒。增加独立GDI+播放检查后四例专项8秒通过；补充整幅画面反转与重复帧，最终animation-final为5 PASS、9秒。无原有质量阈值放宽。

## 最终专项证据

320×180、120帧：帧序0–119全部正确，总长8秒，编码696.4ms。静止区域平均变化和99%分位变化均0；最大平均RGB误差3.0488≤4。文件184031字节，比旧样例减少74.45%。新增零变化断言，比最初3/16门槛更严格。

1280×720、120帧真实worker：编码4051.0ms，同一PID完成，峰值工作集84299776字节；第20帧附近私有内存43130880字节，第100帧及以后采样最大47972352字节，增长4841472字节。预设导出预算45秒、进程768MiB及后段增长128MiB均未放宽。输出519815字节，逐帧解码确认所有120个帧标记和8秒总长，全部原PNG/清单SHA256不变，临时导出已清理。

两种尺寸都用独立GDI+播放解码，与WIC合成结果每帧核对81个分布采样点；不是把自写合成器当作唯一正确性依据。单帧图片预览可能只显示原始透明片段，不能据此判断动画是否正确；本轮已追加独立解码验证。此处均为生成的8秒内容，不是真实720p桌面采集、十分钟上限或8小时长稳，也不覆盖所有第三方查看器。

样例与完整采样数据：[旧GIF](../../artifacts/M8/animation-first/animation.gif)、[新GIF](../../artifacts/M8/animation-final/animation.gif)、[720p GIF](../../artifacts/M8/animation-final/hd-animation.gif)、[颜色数据](../../artifacts/M8/animation-final/animation-metrics.json)、[资源数据](../../artifacts/M8/animation-final/hd-animation-metrics.json)。

## 实际命令

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_ANIMATION_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/animation-first'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~MovingUiAnimationRetainsFrameOrderTimingAndStableBackgroundColors --logger 'trx;LogFileName=animation-first.trx' --results-directory artifacts/M8/animation-trx
# 修复后的同一过滤器使用新的animation-delta-first证据目录和日志名。
$env:SNAPFUSION_ANIMATION_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/animation-related'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~RecordingWorkerTests|FullyQualifiedName~RecordingGifTests|FullyQualifiedName~RecordingMp4Tests' --logger 'trx;LogFileName=animation-related.trx' --results-directory artifacts/M8/animation-trx
$env:SNAPFUSION_ANIMATION_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/animation-final'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~MovingUiAnimationRetainsFrameOrderTimingAndStableBackgroundColors|FullyQualifiedName~DeltaTransparencyPreservesCompositedPixelsAndResetsAfterExactFrames|FullyQualifiedName~LongerHdGifStreamsWithoutAccumulatingFramesAndDecodesInOrder|FullyQualifiedName~SceneCutsReplacePreviousColorsWhileRepeatedFramesStayIdentical' --logger 'trx;LogFileName=animation-final.trx' --results-directory artifacts/M8/animation-trx
```

完整检查在不设置证据环境变量的独立上下文执行：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc56-unit.trx' --results-directory artifacts/M8/rc56-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc56-integration.trx' --results-directory artifacts/M8/rc56-trx
```

构建0警告/0错误、2.98秒；单测192 PASS、6秒；完整集成700 PASS + 1 SKIP、4分27秒，共892 PASS + 1 SKIP。隔离剪贴板跳过不计为通过；此前两项间歇性问题本轮未复现，仍不关闭。RC56实包验证亦通过，详情如下。

## 固定RC56实包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.56
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.56-win-x64.zip -OutputDirectory artifacts/M8/rc56-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc56-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc56 -NoBuild
```

固定ZIP155571072字节，SHA256 `1740B57E9AE46ED749A59C63489D2599EA6A95F580B1BF11BDAFA65CF8DAB93D`。23个子进程均退出0，21组功能484项、39个许可文件哈希和3个包内运行时通过。实际按钮到覆盖层P95=159.492ms，旧采集切片P95=100.794ms，口径不混用；短测不算8小时。普通入口14项通过，7个App进程退出0、辅助进程22784退出0，22:50:49 +08:00完成；无超时、failure为空，仅自有配置已归档，默认配置目录随后不存在。本轮未重跑透明度102项或文件输出52项。

另建独立测试目录，复制源码测试/界面宿主，替换完整recorder目录，并将包内recorder/SnapFusion.Recording.dll复制到测试宿主根目录，确保直接编码测试也调用包内库。初次准备错误地从包根查找录制库而失败；实际库只在recorder内，纠正来源后才执行测试。198个录制组件文件逐一哈希一致，额外替换的录制库SHA256为`FD4078C05C019917FAE27ADCB963E8C305D329DF1951F65FEF78191B344C9897`，记录于rc56-package-animation-tests/package-copy-verification.json。此范围是源码UI宿主加真实包内库/工作进程，不冒充普通入口完整UI故障注入。

最终准备及执行命令（重跑需使用新的证据目录）：

```powershell
$testSource=(Resolve-Path 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows').Path
$recorderSource=(Resolve-Path 'artifacts/M8/rc56-package-validation/package/recorder').Path
$harnessRoot=Join-Path (Get-Location) 'artifacts/M8/rc56-package-animation-tests'
if(Test-Path -LiteralPath $harnessRoot){throw 'A fresh evidence directory is required.'}
New-Item -ItemType Directory -Path $harnessRoot|Out-Null
Get-ChildItem -LiteralPath $testSource|Where-Object Name -ne 'recorder'|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $harnessRoot -Recurse}
Copy-Item -LiteralPath $recorderSource -Destination (Join-Path $harnessRoot 'recorder') -Recurse
Copy-Item -LiteralPath (Join-Path $recorderSource 'SnapFusion.Recording.dll') -Destination (Join-Path $harnessRoot 'SnapFusion.Recording.dll') -Force
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_ANIMATION_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc56-package-animation-evidence'
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc56-package-animation-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~MovingUiAnimationRetainsFrameOrderTimingAndStableBackgroundColors|FullyQualifiedName~DeltaTransparencyPreservesCompositedPixelsAndResetsAfterExactFrames|FullyQualifiedName~LongerHdGifStreamsWithoutAccumulatingFramesAndDecodesInOrder|FullyQualifiedName~SceneCutsReplacePreviousColorsWhileRepeatedFramesStayIdentical|FullyQualifiedName~CoreCaptureSuspendsActualEncodingAndControlsCanResumeOrCancel|FullyQualifiedName~EncodingPauseBeforeFirstFrameStopsValidationAndCanResumeOrCancel' '--logger:trx;LogFileName=rc56-package-animation.trx' '--ResultsDirectory:artifacts/M8/rc56-trx'
```

实包组件13 PASS、23秒（rc56-package-animation.log/TRX）：动画静止区变化0，320×180编码641.0ms；720p真实worker编码3702.2ms、峰值工作集84328448字节、后段私有内存增长4882432字节。独立GDI+采样、场景切换和精确帧重置通过。六条编码截图/继续/取消/关闭路径102.8–169.9ms，仅为本次直接选区捕获样本，不是物理热键P95。原确认帧哈希和临时清理断言通过。

22:51:16重新核对固定RC47长测PID40448，启动时间及程序路径匹配，负载21055.19秒、outcome=running、failure=null；尚未8小时，也不覆盖RC56。固定ZIP不改写，包内报告为封包快照，最终结果以本工作区报告为准。

## 仍待验证

最大分辨率/十分钟录制/多场景压力、更多GIF播放器、Win10/混合DPI/物理输入仍需验证。用户可在自己的允许录制窗口中移动局部控件、滚动和切换全画面，导出GIF后在日常查看器检查静止背景、运动边缘、循环首尾及总长；分别在编码时截图、暂停继续和取消。超时终止保护及帧恢复仍以ADR-0071为准。

此前录制租约共享冲突、区域背景像素异常保持开放；RC47固定长测独立进行，不作为RC56长稳。M8不关闭。
