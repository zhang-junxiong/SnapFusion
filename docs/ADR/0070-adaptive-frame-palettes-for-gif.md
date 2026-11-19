# ADR-0070：GIF逐帧精确/自适应调色板

- 状态：已实现；专项14 PASS；完整879 PASS + 1 SKIP、RC54实包484项、普通入口14项、包内录制组件3例通过。
- 关联：REC-001/002、NFR-004；替代ADR-0013的固定RGB332量化选择，其余工作进程/预算/恢复架构不变。

旧固定RGB332会把单色RGB(220,40,60)改为(219,36,85)，低色数界面产生不必要偏色。每帧在白底合成后最多256种颜色时，直接构造精确调色板；超过256色时，用系统WIC的[InitializeFromBitmap](https://learn.microsoft.com/en-us/windows/win32/api/wincodec/nf-wincodec-iwicpalette-initializefrombitmap)生成优化调色板。通过[逐帧SetPalette](https://learn.microsoft.com/en-us/windows/win32/api/wincodec/nf-wincodec-iwicbitmapframeencode-setpalette)保存，首帧同时设置全局表；所有帧仍写完整画布，时长、循环和Disposal行为保留。

PoC发现WIC默认格式转换在选定渐变上的平均RGB误差5.6585，显著高于同一调色板可实现的约2.72。因此采用本地精确RGB平方距离映射：最多256个颜色的平衡三维树，加固定32768槽直接映射缓存，完整颜色键防止碰撞误用，每4096像素检查取消。系统仍负责调色板生成和GIF编码，不引入第三方依赖，也不使用反编译或逆向。

每次仅处理当前帧：精确路径沿用一字节/像素索引缓冲；复杂路径延迟分配四字节/像素白底缓冲，WIC位图在映射前释放。不保存帧序列或无限增长颜色字典。保留16M像素、帧数/时长、512MiB输出上限和既有768MiB工作进程限制。WIC调色板生成本身不支持中途取消，前后检查取消；核心截图原有250ms让路/终止路径不变，此次不宣称最坏复杂帧耗时已全部验证。

低色数输出在白底合成后精确保色；复杂画面仍是有损256色，不承诺所有图片误差均降低或无跨帧量化变化。新的逐帧表可能增加文件开销，由原有输出硬限制约束。

质量、边界、资源和失败证据见[报告](../reports/M8-AdaptiveGif-2026-11-07.md)。

## 后续补充

RC56由[ADR-0072](0072-gif-delta-transparency-for-stable-colors.md)为连续复杂帧加入透明像素复用，局部表最多255个不透明色加透明索引；低色数精确路径及首帧完整绘制保留。
