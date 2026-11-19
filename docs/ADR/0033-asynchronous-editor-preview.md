# ADR-0033：合并过时请求的后台编辑预览

- 日期：2026-11-07
- 状态：已实现，联合79项通过；完整回归与实际包结果见报告。
- 关联：EDT-001/002/004/005、NFR-001/002、T07/T08/T10。

## 问题

RC17降低了托管临时分配，但EditorSurface.OnRender仍直接计算Mosaic/Blur/Magnify取样。大区域预览会占用界面线程，无法及时处理下一次编辑或撤销。仅把保存改为异步不能解决该入口。

## 决策

累计已提交取样面积达到256×256像素时，预览在专用后台STA上构建冻结DrawingGroup；小区域沿用原即时绘制，避免普通编辑反复显示加载状态。该阈值是切换策略，不是性能验收线或允许的最大图像面积。

AnnotationDocument复制独立列表和画幅快照，沿用已经验证且不可变的对象/点集合；草稿单独复制点集合。每个视图最多一个运行请求、一个最新待处理请求。新请求取消运行请求并替换尚未执行的请求；跨视图使用单一栅格计算槽，避免后台多张大图同时计算。STA无待处理任务后关闭自己的Dispatcher并退出，后续请求可重用冻结缓存。

取消在对象、降采样行、原生渲染后检查；单次原生Render不能中途打断，不能宣称即时取消。卸载视图时清空待处理任务，取消运行任务；重新加载会创建新请求。结果必须匹配文档版本、草稿、替换对象与请求代次，避免过时结果和卸载前回调污染当前预览。

等待时画布显示不透明底色和“正在更新预览…可继续编辑或撤销”，保持工具栏、焦点、布局可用；不展示可能尚未遮挡的旧图。失败显示可操作的文字提示，撤销或下次修改可恢复。状态文本使用Polite自动化属性，不包含异常路径或图片内容。UI/UX技能的加载反馈与布局稳定建议用于此状态设计。

冻结图形跨线程传递、通过Dispatcher更新UI依据[Microsoft Freezable文档](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/freezable-objects-overview)和[WPF线程模型](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model)。无新增依赖、网络或存储格式。

## 边界与后续

这是编辑预览的真实入口改动。同步Export/保存/复制/贴图及最终WPF呈现仍可能阻塞，下一步必须把输出快照/取消/版本确认接入后台流程，不能把本ADR当作完整无卡顿验收。

预览和同步导出各有独立AnnotationRenderer；每个遮挡缓存仍限32MiB，但新增后台缓存可能增加视图总内存，32MiB不是全进程或整个视图的总上限。没有放宽图像、对象和总取样预算；高频切换、极限内存与当前候选长稳仍待测。完整FR/M8状态不关闭。

参见[异步预览报告](../reports/M8-AsyncPreview-2026-11-07.md)：像素一致、过时合并、快照隔离、故障恢复、真实UI响应/撤销/卸载与实际4K应用探针。

## G03 验收补证（2026-11-08）

EDT-005 → EditorSurface.PreparePreviewAsync 的 requested/generation 校验 → PrivacyCompositionTests.StaleAsyncPreviewFrameCannotShowContentAfterANewMaskIsAdded。测试通过 RasterSlot 的释放确认旧绘制已发布完成，不以 Thread.Sleep 猜测；不泵UI直到添加新遮挡，随后等待旧 PreviewReady 真正结束、新绘制仍被门闩阻挡，再核对画布内区域仍为占位。最终区域与当前导出逐像素一致且无预览错误。

验收人临时去掉成功提交分支的旧版本校验（仅故障注入，不交付），该测试实际FAIL：期望占位BGRA 79/79/47/255，实际旧图20/85/98/255。随后立即还原产品源并重建；原始失败证据保留在 artifacts/handoff/G03/reviewer-20261108/mutation/。这证明断言能捕捉目标回归，不代表真实敏感资料或物理输入测试。

测试等待函数原先忽略 timeoutMilliseconds，现按时退出 DispatcherFrame，并用永不成立条件验证失败路径；finally释放新帧门闩并取消/等待渲染工作，避免失败用例阻塞其他截图/编辑测试。没有改变产品架构或引入依赖。完整阶段结论见 G03 验收报告。
