# M8：固定M7版本八小时自有窗口负载

该负载已完成，范围内结果为PASS；**不是RC30或正式版本的完整稳定性验收**。关联NFR-002、PIN-002、APP-002的局部资源与长时证据。固定运行树基于M7 `20d9594`，后续开发没有替换它的文件。

## 负载与时间

- Windows11 Pro25H2 build26200.9457，单屏2560×1440@100%，RTX5060Ti，64GB RAM。
- 20张不同的自建640×360贴图，非置顶、部分重叠；约每10秒缩放/透明度交替，每6轮旋转/镜像、关闭重建一张，并执行真实比较worker。
- 不读取屏幕/剪贴板，不注入鼠标键盘，不改变用户显示配置。测试期间同时进行了其他构建和短测，不是独占基准机。
- 本地时间2026-11-07 04:50:36开始，先空闲60秒；负载04:51:36.5239678开始，12:51:37.2477591完成。负载28,800.6394661秒，总时长28,861.094297秒。
- 2,803轮、468次worker；2,803条采样，轮号1–2803连续；相邻采样最大间隔11.0976404秒，探针周期最大间隔11.0998511秒，小于其120秒中断阈值。
- 最终`phase=finished`、`outcome=passed`、`eightHourEvidence=true`、`allWindowsReleased=true`；20个贴图句柄全部释放，最终pinCount=0。PID38900已不在进程列表。未保存进程退出码，不声称单独验证exit0。

## 资源结果

| 时点 | Private Bytes | Working Set | Handles | GDI | USER |
|---|---:|---:|---:|---:|---:|
| 60秒空闲 | 62,779,392 | 118,001,664 | 475 | 18 | 29 |
| 初始20贴图 | 128,253,952 | 201,973,760 | 515 | 102 | 70 |
| 最后负载样本 | 157,143,040 | 240,959,488 | 548 | 107 | 74 |
| 关闭后即时采样 | 143,273,984 | 220,119,040 | 495 | 25 | 25 |
| 全程峰值 | 262,217,728 | 348,184,576 | 572 | 107 | 78 |

各小时Private中位数（MiB）：151.66、151.20、152.06、151.53、151.36、152.58、152.85、152.35；每小时样本数351、350、350、350、350、351、350、351，最后一条略超过八小时的样本计入第8小时。此观察不构成无泄漏证明，关闭后也没有等待GC或操作系统回收。

整轮动作P95=578.9562ms，包含20窗批量操作及部分轮次的worker任务；它不是单次鼠标输入延迟，不能据此关闭“20贴图流畅”门禁。探针PASS条件是持续时间、无捕获异常、周期连续与窗口释放，不自动表示每个性能目标达标。

## 可复核证据

```powershell
artifacts/M8/soak-runtime/SnapFusion.exe --m8-soak artifacts/M8/soak-eight-hour
Get-Process -Id 38900 -ErrorAction SilentlyContinue
Get-Content artifacts/M8/soak-eight-hour/report.json
Get-FileHash artifacts/M8/soak-runtime/SnapFusion.exe
Get-FileHash artifacts/M8/soak-runtime/SnapFusion.dll
Get-FileHash src/SnapFusion.App/Diagnostics/M8SoakProbe.cs
```

启动记录`artifacts/M8/soak-launch.json`的三项哈希与结束时文件均匹配：

- EXE：`33670EFD3F44BCDF2E79F3BDC69B3FF8E0554811FE2B335C0DE2DFD3C44601E0`
- 程序集：`22B1559ECA6300591997FF527BA5F989459155DDC0A1DF7A98C69B86FBDEA725`
- 探针源码：`CBF7EAE2E5C3F4F810523E2790759D9688836B678E5328F6A00A1164A86BDEEA`

最终报告`artifacts/M8/soak-eight-hour/report.json` SHA256：`6597EA34A7DE8C5EE05FE15B9337CA4BC0626BD2EE3F6A0DBB5AE07CCE325A53`。逐轮记录`samples.jsonl`共699,305 bytes，SHA256：`E3620C1C3B971788EB9CD84FD03057524D981C525426B7346CF0F1AB8964C7F8`。用标准库逐行解析JSON，核对轮号、时间间隔、小时分桶和末条资源与最终报告一致。

## 保留门禁

不包含RC1–RC30后续修改、真实鼠标/键盘、用户剪贴板、8小时录屏、Win10、混合DPI、HDR/RDP、禁网、断电或干净系统。当前候选仍需相应长稳和真实场景验证，完整门禁见[发布门禁](../RELEASE_GATES.md)。
