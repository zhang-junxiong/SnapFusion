# ADR-0042：工作台适应显示器工作区

- 日期：2026-11-07
- 状态：实现；证据见[RC27报告](../reports/M8-WorkArea-2026-11-07.md)
- 关联：基线03布局/可访问性、APP-001、EDT-001/004、NFR-010

## 问题与选择

RC26固定最小840×600 DIP，无法在较小的逻辑工作区完整容纳。1920×1032物理工作区在200%下仅960×516 DIP；这是算术推导，并非当前设备已切换到200%。独立紧凑布局测试还复现683×360时展开更多工具会把画布挤到0。

不缩小字体、不改变系统缩放。按窗口所在显示器工作区与窗口DPI约束尺寸，空间不足时让命令区滚动；保留可编辑原图选择与反馈固定可见。正常工作区维持原840×600最小尺寸与1120×820初始尺寸，不强制把用户窗口扩展到最大。

## 实现

- `WorkbenchWindow.WorkArea.cs`在源初始化、显示/恢复、DPI变化、WM_DISPLAYCHANGE、WM_SETTINGCHANGE和WM_EXITSIZEMOVE后合并调度一次调整。先由WPF处理原生变化，再在Loaded优先级读取最终几何。关闭清除hook，迟到回调检查退出/源状态。
- 复用DisplayGeometryService获取物理工作区和窗口DPI；MonitorFromWindow选择最大交叠或最近显示器。宽高除以DPI/96得到DIP，最小值取原限制与工作区的较小者，正常状态窗口宽高夹入允许范围。最大化/最小化不强行改状态或位置，恢复后重新调整。
- GetWindowRect与SetWindowPos在当前PerMonitorV2应用上下文中约束物理位置，包含非客户区和不可见调整边框，不激活、不更改Z序、不重复改尺寸。只在越界时移动。
- 命令区（标题、主操作、更多工具）可滚动。原图保留选项、反馈留在外部；动态高度为布局高度减233、选择项和反馈高度，最小48。233预留画布120、编辑工具72、两层边距/边框33及选择项下边距8。极小窗口不足以保证120时仍保留可用画布；683×360实测约99.66。
- 显示器查询/调整失败保留窗口与文档，显示可手动调整提示；记录新增WindowPlacementFailed脱敏事件，不记录图片、文本或显示器名。无新增依赖。

## 公开依据与验证限制

[MonitorFromWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-monitorfromwindow)定义显示器选择与最近显示器回退；[GetWindowRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect)说明屏幕坐标、DPI虚拟化和不可见边框；[Window.OnDpiChanged](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.ondpichanged?view=windowsdesktop-10.0)提供WPF变化通知。未复制第三方实现。

ui-ux-pro-max首个查询仅命中Web视口，不适用；重试WPF只得到一般DPI原则，没有具体工作区算法。决策基于基线和官方API，通用技能指导仅用于不缩文字、控件可达与安全区域检查。移动端专有触摸尺寸/375px条目不当作桌面验收。

新增12例覆盖紧凑布局、参数化DPI计算、原生位置、恢复常规最小值、保留用户尺寸与三个自有窗口通知。真实App32项包含原17项和新增15项，检查所有滚动祖先的实际裁剪边界。自有窗口消息不改变系统显示配置；真实125/150/200%、跨屏拖动/断屏、任务栏变化和物理键盘/滚轮仍待专用环境验收。
