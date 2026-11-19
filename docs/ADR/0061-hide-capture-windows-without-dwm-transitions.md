# ADR-0061：截图前临时关闭本应用窗口过渡

- 日期：2026-11-07
- 状态：实现，验证见[RC46报告](../reports/M8-CapturePath-2026-11-07.md)
- 关联：CAP-002、CAP-006、CAP-008、SCR-001、REC-001、NFR-001

## 问题与证据

旧性能探针从80ms等待开始，不经过工作台按钮和工具窗口隐藏。新增实际按钮流程后，Workbench和贴图管理的IsVisible均为false，但完整GDI帧仍不等于其下方自有纯色夹具；首次不匹配偏移553936。保持原80ms等待、改为隐藏前禁止这些窗口的DWM过渡后，连续33帧完整一致。该对照支持残留来自本应用窗口过渡的判断，不能外推为所有驱动/桌面环境都已解决。

Windows公开接口支持用BOOL类型的DWMWA_TRANSITIONS_FORCEDISABLED控制单窗过渡，返回HRESULT；见[枚举说明](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)、[DwmSetWindowAttribute](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmsetwindowattribute)。未分析商业软件或引入第三方依赖。

## 决定

CaptureWindowTransitions仅接收本应用的Window，跳过无HWND对象，去重后在隐藏前设置过渡关闭；必须先处理所有工具窗，再调用主窗Hide，因为Owner隐藏会连带隐藏子窗。常规截图/取色、长截图选区、录制选区复用此作用域。原80ms准备等待保留，不增加固定等待掩盖残影。

作用域在成功、取消或异常时释放：尚存活HWND恢复本应用默认启用过渡的策略，已经销毁的HWND跳过。设置中途失败会回滚已设置对象；失败由现有截图错误边界处理并保留原图。当前本应用没有其他修改DWM过渡的路径；将来引入长期关闭策略时须统一管理，不得直接叠加此作用域。恢复时的原生错误不能遮蔽主任务异常。

## 验证口径

CapturePathProbe通过真实按钮事件执行应用流程，使用可注入采集入口将真实GDI范围限制在自有显示器夹具；逐像素核对后才显示覆盖层，图片不落盘。30热样本从按钮触发前计时，到ContentRendered、ApplicationIdle及DwmFlush；包括完整夹具校验开销。通过定向投递到自有HWND的Esc/方向键/Enter验证取消、交付和释放；另验证采集失败后的重试，以及取色/长截图/两种录制选区取消。

这不是物理输入或全局热键测量，不覆盖活动录制/滚动任务让路、外部剪贴板、复杂桌面、混合DPI、Win10或长稳。保留旧片段探针，两个口径分别报告；不能混合样本或凭局部P95关闭NFR-001。

## RC47纠正

上述“没有其他修改DWM过渡的路径”判断不准确：RecordingWindow与ScrollCaptureWindow均在SourceInitialized永久关闭自身过渡。RC46把它们纳入临时作用域，会在释放时重新启用过渡。RC47将这两类窗口排除，仅对工作台及其他默认启用过渡的工具窗设置临时策略，保留录制/长截图原有策略。见[ADR-0062](0062-recording-interruption-before-core-capture.md)及录制优先级回归。
