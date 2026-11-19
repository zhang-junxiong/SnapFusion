# ADR-0037：贴图尺寸一次原生提交

- 日期：2026-11-07
- 状态：已实现，定向38项与真实程序20项通过；完整回归与实包见报告。
- 关联：PIN-002/004/006、NFR-001/002、T11/T13。

## 依据与决策

RC21大图缩放与透明度组合更新较慢。分项测量显示，RC21路径的缩放P95为189.3090/197.6156/98.4758ms，透明度属性更新分别0.2829/0.0133/0.0094ms（2/2/20图）；显示器枚举五次仅0.0045–0.0446ms，不能归因于显示器查询。

旧SetBounds先设置WPF Width和Height，再SetWindowPos。微软[WPF v10公开源码](https://raw.githubusercontent.com/dotnet/wpf/v10.0.0/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Window.cs)的Width/Height回调会更新原生尺寸，而WmSizeChanged会转换物理尺寸并回写两个属性，期间禁止递归更新HWND。结合本机PoC，删除预先分别设置宽高的步骤，保留一次[SetWindowPos](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)同步提交位置和双轴尺寸。

预算仍在原生调用之前保留。继续使用NOZORDER与NOACTIVATE，保留HighQuality缩放、软件渲染、完整来源、锚点和DPI物理尺寸语义；由正常WM_SIZE处理同步WPF逻辑尺寸，不拦截消息或反射私有状态。

试验过SWP_NOCOPYBITS，单次结果略低但不足以证明额外收益，最终撤回并保留原始报告。没有禁止重绘、暂时降画质、强制GC或降低预算。

## 验证与边界

新增0.5/1.5倍两例真实窗口测试，记录一次WM_SIZE，检查锚点、原生尺寸、WPF Width/Height/Actual尺寸和预算。保留一像素/长图/旋转镜像/显示变化/恢复/布局回归。PinCapacityProbe新增分项计时及三批每张图的一次尺寸消息与WPF回写检查，从17增至20项。

证据见[缩放报告](../reports/M8-PinResize-2026-11-07.md)。2/2/20个API样本不是物理滚轮或最终呈现时延验收。Windows10、跨屏DPI、当前候选长稳和内存回落仍待验。只查阅微软官方文档与MIT公开源码，没有商业软件反编译或新增第三方依赖。
