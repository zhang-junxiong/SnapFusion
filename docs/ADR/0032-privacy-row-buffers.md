# ADR-0032：遮挡按降采样行读取，导出直接复制栅格

- 日期：2026-11-07
- 状态：已实现；定向68项通过，完整回归/实包结果见报告。
- 关联：EDT-001/005、T07/T08/T10、NFR编辑内存与响应。

## 证据与决策

RC16正确地取样已经合成的图层，但每层遮挡创建整个区域的托管BGRA数组，最终输出又创建整图数组。8000×4000、两层全图遮挡的首次Render线程托管分配388,999,360 bytes；10ms请求间隔采样到的进程私有内存峰值1,207,803,904 bytes。该操作仍在界面线程执行。

保留整区域RenderTargetBitmap合成，FormatConvertedBitmap.CopyPixels每次只读一个降采样块高度，复用该行缓冲区。原来的平均、边缘覆盖、透明度、模糊、前置内容缓存规则均保留。行缓冲大小为区域宽度×min(块高,区域高度)×4，并非进程总内存硬上限。

最终导出从新渲染目标的BGRA转换结果创建WriteableBitmap并Freeze，直接复制独立栅格，省去显式整图托管暂存数组。仍需完整原生渲染目标和输出位图；不声称整个流程没有大图分配。沿用32MiB遮挡缓存、64Mi取样预算和既有导入/输出限额，无新增依赖、网络或用户数据访问。

曾尝试复用1024×128分块渲染目标，但整图SHA256改变，峰值和耗时也变差。拒绝该方案，保留失败数据，不改变正确输出以换取指标。逐行读取和最终栅格复制的四种尺寸、三个阶段均与修改前哈希相同。

## 验证与限制

新增显式`--privacy-perf`诊断和`Measure-Privacy.ps1`，仅创建合成图，每个尺寸独立进程，无窗口/桌面/剪贴板操作。记录首次、缓存和前置编辑失效后的耗时、线程托管分配、输出哈希及采样进程峰值，不强制GC。两例实际App进程回归固定RC16像素哈希，并检测Render再次引入整图托管暂存分配。既有透明像素、旋转、裁剪、PNG回读、冻结结果和撤销测试仍执行。

大图峰值下降，但1920×1080单次进程峰值反而增加；不宣称所有尺寸内存改善或统计学速度提升。8000×4000首次约3.76秒、缓存约1.70秒，界面线程阻塞仍是未关闭问题，下一步需要保持输出版本/取消语义的异步合成。完整FR和M8验收不因此通过。

依据：[Microsoft WriteableBitmap构造方法](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.imaging.writeablebitmap.-ctor?view=windowsdesktop-10.0)、[CopyPixels](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.imaging.bitmapsource.copypixels?view=windowsdesktop-10.0)。测量、原始日志和命令见[内存报告](../reports/M8-PrivacyMemory-2026-11-07.md)。
