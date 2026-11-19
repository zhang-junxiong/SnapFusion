# ADR-0082：跳过已确认完全透明的顶层窗口候选

- 日期：2026-11-08
- 状态：验收修复，完整 CAP-004 仍开放；未打包。
- 关联：CAP-004；延续 ADR-0079/0080/0081。基线 T04 是 4K 200% 放大镜测试，本次窗口专项不计为 T04 通过。

## 问题与决定

G02 自有顶层分层窗口设置全局 alpha=0，系统 WindowFromPoint 返回可见下层，但 FindCandidates 返回不可见上层并阻断下层候选。这是可修复的识别缺陷，不能只归类为矩形语义限制。

在既有顶层候选过滤中调用公开 GetLayeredWindowAttributes；仅当调用成功、flags 含 LWA_ALPHA 且 alpha==0 时继续枚举下一顶层窗口。失败、仅颜色键、非零 alpha 保留既有矩形语义；不跳过所有分层/点击穿透窗口。不读取窗口内容，不注入，不引入依赖。子窗口分支仍有 ChildWindowFromPointEx 遮挡约束，本次不声称修复其透明行为。

微软文档说明 alpha=0 为整窗透明，并指出 UpdateLayeredWindow 模式下读取属性会失败。因此读取失败不能按透明处理，也不能将本修复等同逐像素 alpha 命中。参考：[GetLayeredWindowAttributes](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlayeredwindowattributes)、[SetLayeredWindowAttributes](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setlayeredwindowattributes)。

## 验证

需求→代码→测试：CAP-004 → Win32WindowLocator.GetCandidate / NativeMethods.GetLayeredWindowAttributes → G02TransparentCandidateTests.LayeredTopLevelCandidateSkipsOnlyKnownZeroGlobalAlpha。

自有独立进程创建四组真实顶层窗口：全局 alpha=0、128、255，以及仅颜色键模式（alpha 参数为0但未启用 LWA_ALPHA，绘制色不等于键色）。每组同时断言系统命中和唯一候选 HWND；先保存 JSON，失败数据同样保留。旧代码为3 PASS/1 FAIL，失败恰为全局 alpha=0。修复后四例通过；完整结果见 G02 验收报告。

## 未覆盖

透明子窗口、UpdateLayeredWindow 逐像素透明、SetWindowRgn 非矩形、API竞态和真实多屏/DPI/Win10矩阵；阴影边缘配置仍缺失。查询失败仍保留矩形候选，是保守降级而非视觉正确性证明。五次性能样本不能关闭 NFR 门禁。
