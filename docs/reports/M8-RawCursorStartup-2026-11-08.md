# M8：WGC 光标首帧原生诊断

2026-11-08，源码基线 `5afb33a`（RC59）。产品代码和固定候选包不变，M8-REC-CURSOR-003继续开放。

## 结果与边界

本机 Windows 11 Pro 25H2 / 26200.9457、RTX 5060 Ti、单屏2560×1440、100%缩放。两个批次各执行默认/禁用自有夹具过渡动画两组，每组24个WGC会话，窗口关闭光标→窗口开启→区域关闭→区域开启循环六次。共96会话、840个原生帧；48个开启光标会话中四个首帧光标像素为0，其下一帧均402。其余帧未发现光标开关或背景像素异常。这是观察值，不是故障率统计结论。

| 批次/过渡 | 帧数 | 异常会话（零起始） | 模式 | 下一帧接收时间 |
|---|---:|---|---|---|
| startup/default | 209 | 3 | 区域 | 首帧11.243ms，下一帧26.5273ms |
| startup/disabled | 212 | 无 | — | — |
| clock/default | 210 | 17 | 窗口 | 首帧3.0856ms，下一帧19.5583ms |
| clock/disabled | 209 | 1、11 | 窗口、区域 | 2.9242→21.6446ms；11.2933→25.9721ms |

接收时间从WgcCapture构造完成后起算，和原生QPC时间不混用。clock批次另外读回原生IsCursorCaptureEnabled，48个会话均与请求值一致。三张异常首帧的系统时间戳分别晚于构造完成3.126/3.0846/3.1617ms；不能用“构造前旧缓存帧”解释。禁用自有夹具过渡后仍出现，不能把动画禁用当作修复。

每20ms及每帧观察GetCursorInfo/WindowFromPoint：可见标志1、句柄65539、指针未移动且仍位于自有夹具。测试不移动系统指针、不注入全局输入、不改变系统光标或全局动画设置。保留全部原生帧；区域采集仅保存自有320×200夹具裁剪，整屏原始内存使用后清零。像素判断只排除8像素WGC边框，其余像素全部检查，容差仍为1。

原生PNG中已经出现缺失，证据将症状定位到编码/日志之前。但RC58原失败没有PNG，因此不能声称已证明两次失败的根因相同；操作系统、驱动、公开ABI使用方式等具体原因尚未确定。产品的窗口/区域PNG及GIF/MP4逐帧断言保持不变。

## 可复现命令与实际结果

从项目根目录执行PowerShell；路径必须为新的归档目录。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/cursor-raw-clock'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RawWgcCursorFramesSurviveWindowRegionAndSessionSwitches --logger 'trx;LogFileName=cursor-raw-clock.trx' --results-directory artifacts/M8/cursor-startup-trx
Remove-Item Env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE
```

- `cursor-raw-startup.log`：首轮编译CA1416失败，未运行测试。补充Task.Run内Windows版本保护后，`cursor-raw-startup-run.log`为1 PASS/1 FAIL，27秒，exit1。
- `cursor-raw-clock.log`：新增只读原生标志/QPC观测时，QueryInterface的ref参数触发CS9191，未运行测试。改为in后，`cursor-raw-clock-run.log`为0 PASS/2 FAIL，27秒，exit1。
- 上述原始日志、TRX、840张PNG和JSON全部保留在 `artifacts/M8`。`cursor-raw-evidence-hashes.json`记录两个批次文件哈希。
- 此诊断用于显式复现已知原生问题，只有设置上述归档变量才运行；没有设置时明确SKIP，不能算PASS。不是放宽断言，也不是关闭缺陷。常规成品光标测试继续默认执行。

## 技术判断

[Microsoft光标开关文档](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.iscursorcaptureenabled?view=winrt-26100)描述开关含义；[SystemRelativeTime文档](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.direct3d11captureframe.systemrelativetime?view=winrt-26100)说明其为合成器渲染帧的QPC时间。两者没有给出开启后首帧完整光标的同步屏障。

阅读WebRTC公开实现前先核对其[BSD许可证](https://webrtc.googlesource.com/src/+/refs/heads/main/LICENSE)（blob `4c41b7b251e2f7606c70fad48eb92c8a2bc8e357`）；[WGC会话实现](https://webrtc.googlesource.com/src/+/refs/heads/main/modules/desktop_capture/win/wgc_capture_session.cc)（blob `9a887d7c0edcc89299b9867de0c918eee1c3be2a`）包含首帧等待及静止画面行为处理，但没有提供本缺陷已解决的证据。未复制代码、添加依赖或修改产品。

暂不采用任意延迟/无条件丢弃首帧/强迫移动指针；不假定静止内容必有下一帧。手工光标合成需要另做形状、热点、alpha/XOR、DPI与时间一致性PoC。依据ADR-0076保存可重现难点并继续核心编辑输入验证，不让录制问题牵连截图/贴图。

## 默认验证复查

加入显式诊断开关后执行：

```powershell
Remove-Item Env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE -ErrorAction SilentlyContinue
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/cursor-post-diagnostic-product'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording|FullyQualifiedName~RawWgcCursorFramesSurviveWindowRegionAndSessionSwitches' --logger 'trx;LogFileName=cursor-post-diagnostic.trx' --results-directory artifacts/M8/cursor-startup-trx
```

实际为2 PASS（成品窗口/区域含GIF/MP4导出）、2 SKIP（原生诊断未显式开启），12秒，exit0；构建成功。日志 `cursor-post-diagnostic.log`，成品PNG和导出保留在上述目录。该通过不覆盖或撤销两次原生诊断失败，也不是新一轮完整回归。未修改产品，因此不重发RC59固定包。
