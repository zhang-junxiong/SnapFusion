# M8：GIF颜色保真改进

基于`1a2edd3`，开始工作树干净。前一轮最终导出检查提供实际偏色证据，本轮改进产品实现；Windows 11单屏100%。无REA、商业软件逆向或新增第三方依赖，仍使用已有系统WIC；版本RC54。

## 需求→代码→测试

REC-001/002、NFR-004 → BgraGifWriter、NativeGifWriter、AdaptivePaletteMap → AdaptiveGifTests（四种色数、渐变、混合路径六例）、AdaptiveGifWorkerTests（1080p真实worker一例）、原RecordingGifTests预算/取消/时长五例和RecordingCursorTests两种实际UI录制导出。关键决策见[ADR-0070](../ADR/0070-adaptive-frame-palettes-for-gif.md)，替代ADR-0013的固定调色板选择。

## 失败证据及实现选择

新增低色数/渐变五例在旧实现全部失败（adaptive-gif-before.log/TRX，5 FAIL），包括单色图RGB(220,40,60)被改为(219,36,85)。首次自适应PoC八例通过、两例失败（adaptive-gif-first）：低色数已精确，但WIC默认转换的渐变平均误差5.6585未达到预设≤3；原512字节输出限制测试因新调色板和压缩使旧样图实际小于限额而不再抛出。

没有降低质量门槛。adaptive-gif-palette/nearest日志保留对选定调色板的独立穷举诊断：同一调色板最小绝对误差均值可达2.7165。改为平衡颜色树精确平方距离查找和固定容量缓存，最终渐变平均RGB误差2.7328，旧RGB332为14.2957；选定像素另与整张调色板穷举平方距离核对。输出预算测试改为真实高色数内容，仍在512字节硬上限内抛错并保持既有文件不被覆盖；未放宽流的限制。

低色数路径对白底合成后1/2/16/256种颜色逐像素精确，含半透明输入、三帧调色板切换、输入字节不变。另验证精确/复杂帧交替时旧索引和缓存不污染后续帧。时长累计、循环、Disposal、预算、取消与生命周期原测试保留。adaptive-gif-mapped 10 PASS；补齐混合路径和真实worker后最终专项14 PASS、15秒（adaptive-gif-quality）。

## 真实画面与资源结果

通过实际RecordingWindow录制静止光标，窗口/区域模式各关闭→开启→关闭，然后真实导出并解码GIF/MP4。六个GIF的每帧平均RGB误差均0，原先同样样例约10；高对比光标保留比例1，原始PNG/manifest哈希不变。不能把该低色数结果推广到所有GIF画面。样例来自自有窗口，没有移动鼠标或采集用户文件。

![RC53固定调色板的实际输出](../../artifacts/M8/recording-cursor-exports-first/region-phase-1.gif)

![RC54逐帧调色板的实际输出](../../artifacts/M8/adaptive-gif-cursor/region-phase-1.gif)

已查看新样图。1920×1080三帧高色数GIF在实际隔离worker中完成编码并实际解码，耗时1511.5ms；同一PID，峰值工作集91017216字节，完成时私有内存48771072字节，原三帧仍可恢复，未放宽既有768MiB限制。这是生成的1080p内容编码测试，不是实际1080p显示器采集、4K/HDR或长时资源验收。

## 实际命令

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~LowColorFramesRetainExactCompositedColorsAcrossPaletteChanges|FullyQualifiedName~AdaptivePaletteImprovesSmoothUiGradientComparedWithRgb332' --logger 'trx;LogFileName=adaptive-gif-before.trx' --results-directory artifacts/M8/adaptive-gif-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecordingGifTests --logger 'trx;LogFileName=adaptive-gif-first.trx' --results-directory artifacts/M8/adaptive-gif-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~AdaptivePaletteImprovesSmoothUiGradientComparedWithRgb332 --logger 'trx;LogFileName=adaptive-gif-palette.trx' --results-directory artifacts/M8/adaptive-gif-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~AdaptivePaletteImprovesSmoothUiGradientComparedWithRgb332 --logger 'trx;LogFileName=adaptive-gif-nearest.trx' --results-directory artifacts/M8/adaptive-gif-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecordingGifTests --logger 'trx;LogFileName=adaptive-gif-mapped.trx' --results-directory artifacts/M8/adaptive-gif-trx
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/adaptive-gif-cursor'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~RecordingGifTests|FullyQualifiedName~AdaptiveHdGifCompletesWithinExistingWorkerBudget|FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording' --logger 'trx;LogFileName=adaptive-gif-quality.trx' --results-directory artifacts/M8/adaptive-gif-trx
```

在未设置证据环境变量的独立上下文执行完整检查：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc54-unit.trx' --results-directory artifacts/M8/rc54-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc54-integration.trx' --results-directory artifacts/M8/rc54-trx
```

构建0警告/0错误、1.47秒；单测192 PASS、6秒；完整集成687 PASS + 1 SKIP、4分05秒，共879 PASS + 1 SKIP。隔离窗口站剪贴板例仍跳过，不计为通过。日志为artifacts/M8/rc54-build.log、rc54-unit.log、rc54-integration.log，TRX位于rc54-trx。

## 固定候选包验证

实际执行：

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.54
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.54-win-x64.zip -OutputDirectory artifacts/M8/rc54-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc54-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc54 -NoBuild
```

固定ZIP大小155553842字节，SHA256 `21A87F8FEBF684AB9AEA4DF2F09748D848EE3CAA35D94034CCDDBBCC84BCFFE3`。23个验证子进程全部退出0，21组功能检查484项通过，39个许可文件哈希及3个包内运行时通过。实际按钮到覆盖层P95为162.5119ms；旧采集切片口径P95为102.2283ms，两者不能混用。短测不等于8小时稳定性。包内文档为封包时快照，最终结果以本工作区报告为准，不改写固定ZIP。

普通入口14项全部通过，7个App进程退出0，辅助进程PID7424退出0，完成时间2026-11-07 21:55:32 +08:00。无超时、failure为空；仅探针创建的隔离配置已归档，默认配置目录随后不存在。覆盖正常启动、托盘隐藏/恢复、并发第二实例、正常退出和重新启动；未模拟物理输入，本轮未重跑透明度102项或文件输出52项。

完整回归后仅增强测试断言：不透明且最多256色的实际录制GIF必须整帧逐字节等于原PNG。测试项目再次构建0警告/0错误（2.39秒）；产品代码没有再变。将测试输出复制到新目录，排除原recorder，再复制固定候选包recorder；198个录制组件文件逐一SHA256一致，保存recorder-copy-verification.json。该验证使用源码UI测试宿主加真实包内录制组件，不冒充完整包UI故障注入。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore
$testSource=(Resolve-Path 'tests/SnapFusion.Tests.Integration/bin/Release/net10.0-windows').Path
$recorderSource=(Resolve-Path 'artifacts/M8/rc54-package-validation/package/recorder').Path
$harnessRoot=Join-Path (Get-Location) 'artifacts/M8/rc54-package-encoder-tests'
if(Test-Path -LiteralPath $harnessRoot){throw 'A fresh evidence directory is required.'}
New-Item -ItemType Directory -Path $harnessRoot|Out-Null
Get-ChildItem -LiteralPath $testSource|Where-Object Name -ne 'recorder'|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $harnessRoot -Recurse}
Copy-Item -LiteralPath $recorderSource -Destination (Join-Path $harnessRoot 'recorder') -Recurse
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/rc54-package-encoder-evidence'
.tools/dotnet/dotnet.exe vstest artifacts/M8/rc54-package-encoder-tests/SnapFusion.Tests.Integration.dll '--TestCaseFilter:FullyQualifiedName~AdaptiveHdGifCompletesWithinExistingWorkerBudget|FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording' '--logger:trx;LogFileName=rc54-package-encoder.trx' '--ResultsDirectory:artifacts/M8/rc54-trx'
```

结果3 PASS、14秒（rc54-package-encoder.log/TRX）。三帧1080p耗时1293.7ms，峰值工作集90730496字节、私有内存50216960字节。六个实际GIF平均RGB误差0、强光标保留比例1、整帧精确断言通过，原PNG/manifest哈希保持。对应PNG/GIF/MP4证据保存在rc54-package-encoder-evidence。

22:00前复核原RC47长测PID40448，启动时间及可执行文件路径均匹配，负载17947.34秒，outcome=running、failure=null，仍未达到8小时。这不是RC54长稳结果。

## 剩余门禁

保留此前录制租约共享冲突及区域背景像素异常，不因本轮质量改进关闭。复杂动画的跨帧调色板稳定性、最大像素压力/取消、Win10、多屏混合DPI、物理输入和当前候选长稳仍需继续验证。RC47原长测独立运行，不作为RC54证据。M8不关闭。
