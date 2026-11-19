# M8：固定RC47八小时贴图与worker负载

2026-11-08完成，规定负载范围内PASS，实际进程exit0。关联NFR-002、PIN-002、APP-002 → `Diagnostics/M8SoakProbe` → 固定包 `--m8-soak` 入口及逐轮JSON。不是RC60或正式V1.0的完整稳定性验收。

## 固定版本与实际完成

- 源码基线 `f3e87ca2e6665748fa01568ee11af05beeae42ea`；固定包RC47，ZIP SHA256 `336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。
- 可执行文件：`artifacts/M8/rc47-package-validation/package/SnapFusion.exe`；EXE SHA256 `D0641258D250A1A93368ADE077F759D9CE9AC69221DF38E69A5A707E75644E3C`。
- 自有App PID40448，启动2026-11-07 16:59:20.4882287+08；先空闲60秒，负载17:00:21.6551549开始；次日01:00:21.8890298最终报告完成，实际进程01:00:21.9324731退出，exit0。
- 负载28,800.1638151秒，总探针时长28,860.7379019秒；2,826轮、471次真实比较worker任务。
- 最终phase=finished、outcome=passed、failure=null、eightHourEvidence=true、allWindowsReleased=true、pinCount=0。
- 原监视进程实际等待并返回退出码，不仅依据文件状态。结束前反复核对PID的启动时刻/路径；结束后启动记录与退出记录相符，原进程已不存在。
- 结束后逐一比较解压目录中全部1,013个原归档文件与固定ZIP，SHA256均一致，排除开发构建替换原运行文件的情况。详细列表在audit.json。

## 负载与环境边界

Windows11 Pro25H2 / 26200.9457、RTX5060Ti、64GB RAM、单屏2560×1440@100%。20张不同的自建640×360贴图，非置顶、部分重叠，每约10秒切换缩放/透明度；每六轮旋转/镜像、关闭重建一张并调用真实离线比较worker。无桌面/剪贴板读取、无全局键鼠注入。其他构建、原生夹具和短测同时进行，不是独占基准环境。

2,826条samples.jsonl记录，轮号1–2826连续；相邻采样最大间隔11.8814083秒，探针周期最大间隔11.8829242秒，低于120秒中断阈值；末条资源与最终报告last字段完全相同。

## 资源观察

| 时点 | Private Bytes | Working Set | Handles | GDI | USER |
|---|---:|---:|---:|---:|---:|
| 60秒空闲 | 62,029,824 | 115,662,848 | 450 | 18 | 27 |
| 初始20贴图 | 127,574,016 | 200,388,608 | 490 | 102 | 68 |
| 最后负载样本 | 141,766,656 | 236,904,448 | 550 | 107 | 74 |
| 关闭后即时采样 | 121,622,528 | 198,287,360 | 497 | 25 | 28 |
| 全程峰值 | 204,324,864 | 284,176,384 | 562 | 107 | 78 |

每小时Private中位数（MiB）：132.445、132.633、132.283、132.867、132.377、133.199、133.113、133.055；对应样本数351、353、354、353、354、353、353、355。最后一条略超八小时的样本归入第八小时。该观察不是无泄漏证明，关闭后未额外等待GC回收。

整轮动作P95=455.7408ms，包含20张窗口批量操作及部分轮次的worker任务，不能当作单次鼠标输入延迟。PASS条件是完成规定时间、没有捕获异常、周期连续及窗口释放；它不自动证明全部性能目标达标。

## 证据与复核

`rc47-soak-eight-hour-launch.json`记录固定版本、路径、启动时刻与目标28800秒；原shell命令未逐字保存，以下为等价复现入口，重跑必须使用新的证据目录：

```powershell
& artifacts/M8/rc47-package-validation/package/SnapFusion.exe --m8-soak artifacts/M8/rc47-soak-eight-hour-new 28800
```

本次实际复核读取报告、监视进程及哈希的命令包括：

```powershell
Get-Content artifacts/M8/rc47-soak-eight-hour-launch.json
Get-Content artifacts/M8/rc47-soak-eight-hour-process.json
Get-Content artifacts/M8/rc47-soak-eight-hour/report.json
Get-Process -Id 40448 -ErrorAction SilentlyContinue
Get-FileHash artifacts/packages/SnapFusion-0.8.0-rc.47-win-x64.zip
Get-FileHash artifacts/M8/rc47-package-validation/package/SnapFusion.exe
```

原启动监视会话最终实际返回exit0和完成时间。另用Python标准库逐行解析样本、检查连续轮号/间隔/末条资源/小时中位数，并用zipfile及hashlib核对全部1,013个文件，结果写入audit.json。

| 文件 | Bytes | SHA256 |
|---|---:|---|
| report.json | 1,721 | A01619A6E72B4745C2AF24F90E8B470CF06C84BC0DE98F2089FE420F4DE009ED |
| samples.jsonl | 704,426 | 4AA2A5A16BFFEAD9E7A9123FD9F7A1D0721F18443C7E740E49195069D580C6E1 |
| audit.json | 156,678 | 27A02015ED2BF90E6FCD4C72C495BBDB17FCC7D30E4A60677E8FF94483BF04AA |

上述三文件位于artifacts/M8/rc47-soak-eight-hour，实际退出码在同级rc47-soak-eight-hour-process.json。

## 保留门禁

这是固定RC47的真实Windows受控长时负载，不能代替RC48–RC60改动后的完整候选长稳，不包含真实键鼠、用户剪贴板、8小时录制、Win10、多屏/混合DPI、HDR/RDP、禁网或断电。当前RC60及其录制光标缺陷仍按发布门禁管理，M8不关闭。
