# ADR-0043：历史、设置和贴图管理的紧凑工作区

- 日期：2026-11-07
- 状态：实现；证据见[RC28报告](../reports/M8-SecondaryWindows-2026-11-07.md)
- 关联：基线03布局/可访问性、APP-001、HIS-001/002、EDT-005、PIN-006、NFR-010

## 问题与决定

RC27只适配工作台。历史、设置、贴图管理的最小高度分别640、480、530 DIP；紧凑布局实验复现历史与贴图列表为0，设置长错误把重试按钮挤出窗口。保持正常字体与原有操作语义，滚动非列表操作区并保留数据区，不能只把窗口缩小后让内容裁掉。

四个窗口共用`Services/WindowWorkArea.cs`：从RC27工作台抽取已验证的工作区读取、DIP换算、物理定位和消息合并，每个实例记住对应窗口原始最小尺寸。工作台保留原调用入口；其余三个窗口挂接同一服务。源初始化、显隐和状态改变、WPF DpiChanged及显示/工作区/结束移动通知触发重算；关闭移除hook，队列回调检查closed，不保留全局窗口集合。

DPI采用[Window.DpiChanged公开事件](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.dpichanged?view=windowsdesktop-10.0)，避免各个Window子类重复重写。原生hook不标记handled，保持WPF和系统原有处理；其行为依据[AddHook文档](https://learn.microsoft.com/en-us/dotnet/api/system.windows.interop.hwndsource.addhook?view=windowsdesktop-10.0)。不伪造WM_DPICHANGED或调整系统缩放。其他工作区约束延续[ADR-0042](0042-workbench-work-area.md)。

仅处理`OriginalSource`为该Window的DPI事件。[WPF 10 Image源码](https://github.com/dotnet/wpf/blob/v10.0.0/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/Image.cs)明确Image复用Window的冒泡事件，并在首次Measure发出；新增/回收缩略图不能被误当作窗口DPI变化。真实Image首次布局的回归在修复前复现683→800，修复后保持683×360；不禁用生产通知或替换探针工作区来源。

## 各窗口布局

- 历史：顶部筛选和底部标签/操作分别滚动，最多占内容高30%/34%；列表和预览保留其余空间。左右分栏改为42:58，列表最小宽200，禁止整行横向滚动，日期/尺寸可换行，来源和标签仍省略并提供提示。标签说明可换行。原分页、取消、预览隔离、删除确认和输出处理器不变。
- 贴图管理：上下控制区分别滚动，各不超过内容高32%；保留DataGrid区域，列较宽时仍允许表格横向滚动。原分组、锁定、预设和确认行为不变。
- 设置：各分类已有滚动；将底部完整反馈放入最高52 DIP滚动区，使长错误不遮挡保存/取消和当前输入。更正过时说明：默认仅存合成图，但明确选择可保留原图/标注并恢复遮挡前内容，内容仅在本机。
- 历史/管理边距20→12，正常文字和按钮尺寸不缩小。服务失败交由对应窗口报告；有诊断日志的窗口使用固定WindowPlacementFailed事件，无屏幕内容、路径或窗口标题入日志。

## 验证与权衡

紧凑场景增加滚动操作，标题或当前不操作的按钮可移出滚动视口；不宣称所有命令同时显示。程序化BringIntoView检查实际ScrollContentPresenter裁剪边界，实际App使用生产资源、隔离历史与生成图片。参数化DPI换算等待布局后断言，真实显示通知独立验证恢复实际工作区；缩略图初始化事件不会触发窗口工作区重算。

新增14个WPF测试，原工作台/历史/管理/设置回归继续运行；新增实际App20项。物理Tab/滚轮、屏幕阅读器、混合DPI、Win10和断屏仍待专用环境。其他独立工具窗口未因此被宣称已适配。无新依赖、无商业软件逆向、无内容上传；继续沿用UI技能的控件可达与安全区域原则，不把上轮无匹配的具体布局查询当成新证据。
