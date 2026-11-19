# M8：鼠标指针是否真实进入录制帧

基于`cb759d4`，开始工作树干净。上一轮为实质进展；本轮新增可执行像素验证，没有修改产品代码、升级依赖或改变RC53固定包。Windows 11、单屏2560×1440@100%，当前可见静止指针坐标940,573；未调用REA、商业软件逆向、SetCursorPos或全局输入。

## 需求→代码→测试

REC-002 → RecordingWindow.StartAsync的“录入鼠标指针”、RecordingOptions.IncludeCursor、RecordingEngine.Start、WgcCapture的IsCursorCaptureEnabled → `tests/SnapFusion.Tests.Integration/RecordingCursorTests.cs`，CursorOptionChangesOnlyCursorPixelsInActualRecording(window/region两例)。属性的公开语义及最低Windows版本见[微软文档](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.iscursorcaptureenabled?view=winrt-26100)。

## 方法和证据范围

读取当前指针状态，把自有纯色窗口放在原指针下方，不移动指针、不修改光标、不模拟全局按键或鼠标。通过真实RecordingWindow复选框与开始/停止按钮，按关闭→开启→关闭运行三次录制。窗口/区域模式分别执行；期间检查指针坐标、可见性及WindowFromPoint仍属于自有源窗口。不存在可见指针时测试明确SKIP，不记通过。

实际worker经WGC采集、裁剪、写入PNG和原子日志；测试停止后重新打开已确认帧，每帧实际解码为BGRA。只排除8像素捕获外边缘；其余像素全部检查。关闭时背景RGB误差≤1且无指针区域差异；开启时差异必须位于指针周围96×96范围且数量16–4096；再次关闭与首次关闭全帧字节相同。没有绘制假指针，没有替换采集器。初次成功两例2 PASS、6秒，窗口4/7/3帧、区域5/7/3帧；开启帧均402个变化像素，关闭均0。

最终相关回归19 PASS、34秒；窗口三阶段3/3/7帧，区域3/7/7帧，开启均402个变化像素且其余检查区域不变；关闭均0。`recording-cursor-related-frames`保留六次录制的每个被检查PNG，仅含自有源窗口范围。单测192 PASS、5秒；构建0警告/0错误、1.75秒。没有宣称本轮重新执行全套集成、固定包探针或GIF/MP4最终导出验证；原RC53对应验证仍保留原范围。

样图：

![关闭指针的实际区域录制帧](../../artifacts/M8/recording-cursor-ready/region-phase-0.png)

![开启指针的实际区域录制帧](../../artifacts/M8/recording-cursor-ready/region-phase-1.png)

已查看开启/关闭样图。窗口开启样图与区域开启样图SHA256相同：`5C2D5AE627CC55E47314945E2F842B130ECA8CA13282AE02CEA5F2B0BEAAED16`。

## 失败记录与未解决事项

1. `recording-cursor-first.log`：新增测试缺少RecordingTargetFactory的命名空间，CS0103；没有执行测试。
2. `recording-cursor-native.log/TRX`：1 PASS/1 FAIL。窗口测试观察到帧数后立即点击停止，碰到状态轮询尚未结束、按钮临时禁用；区域测试通过。测试现在等待既有PendingOperation完成后再点击，未改变产品行为。
3. `recording-cursor-ready.log/TRX`：两例通过。
4. `recording-cursor-related.log/TRX`：18 PASS/1 FAIL。区域模式关闭指针时坐标(275,111)出现BGRA(60,40,218,255)，与预期背景红通道220相差2，超出原≤1断言。该轮没有逐帧留档，无法确定是否窗口动画/遮挡/采集或渲染变化；不能把任何猜测写成根因。
5. 只增加在断言前可选保存每帧证据，不改产品、不放宽断言，`recording-cursor-related-frames.log/TRX`为19 PASS。异常像素仍作为待复现的测试/采集问题保留，不抹掉第4项失败。建议复现时设置下述证据目录并保持输出目录全新。

原RC52录制进程退出后租约共享冲突仍开放，和此处区域像素异常不是同一问题。静止指针的单屏已观察结果不证明移动轨迹、光标变形/放大、HDR、多屏混合DPI、跨屏、远程会话或真实用户操作均通过。M8保持开放。

## 实际命令

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/recording-cursor-ready'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording --logger 'trx;LogFileName=recording-cursor-ready.trx' --results-directory artifacts/M8/recording-cursor-trx
```

以下三条在未设置证据环境变量的另一个PowerShell执行上下文中运行：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=recording-cursor-unit.trx' --results-directory artifacts/M8/recording-cursor-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter FullyQualifiedName~RecordingWorkerTests --logger 'trx;LogFileName=recording-cursor-related.trx' --results-directory artifacts/M8/recording-cursor-trx
```

增加逐帧留档后的最终回归：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/recording-cursor-related-frames'
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecordingWorkerTests --logger 'trx;LogFileName=recording-cursor-related-frames.trx' --results-directory artifacts/M8/recording-cursor-trx
```

命令在独立PowerShell执行上下文中运行；首次ready命令使用早期仅保存每阶段首帧的测试版本，最后命令使用逐帧留档版本；失败日志均保留。证据开关仅属于测试代码，未加入产品环境变量或遥测。

## 后续验证

下一步检查录制文件导出后的光标与画面一致性，并继续追踪两个间歇性问题。Win10、多屏/混合DPI和物理输入仍需相应设备/人工矩阵，不作已完成声明。

最终核验：本轮五份文档344个本地链接均存在，diff --check通过。RC53 ZIP SHA256仍为`2290A531B5B8DE49D6DE0BADA987E2EDA9BBD97E39ABE04292AFD710AE238ED5`。原RC47长测PID40448启动时间与路径匹配，elapsedLoadSeconds=15829.5333999，outcome=running、failure=null；尚未完成八小时，不计作RC53长稳证据。
