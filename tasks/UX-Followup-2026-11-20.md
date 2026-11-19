# UX 反馈与更新闭环（2026-11-20）

基线：`72d14da`，`main`，开始前工作树干净。用户要求本人直接实施，不使用其他 Agent。

| ID | 用户要求 | 代码 | 验收证据 / 状态 |
|---|---|---|---|
| UXF-01 | 工具图标易辨识 | UiTheme、QuickEditWindow | 统一自有矢量图标、短标签、明确高级编辑；两主题 GUI 实拍通过 |
| UXF-02 | 贴图后不弹回工作台 | WorkbenchWindow.CaptureAsync | PinnedCaptureKeepsWorkbenchHiddenAndCanBeReopened；取消返回回归通过 |
| UXF-03 | 贴图有细边框 | PinWindow | 双层对比线，仅呈现层；ContrastRimIsVisibleButNeverChangesTheExportedPixels 已在完整回归与定向复验通过 |
| UXF-04 | 选区更流畅 | CaptureOverlayWindow、CoreCaptureDeadline | 按需逐帧合并移动，复用放大镜像素；CoreCaptureDeadlineTests 验证 80ms 截止与释放；像素检查、微基准、快速释放、真实 GUI 交接；人工手感待用户核对 |
| UXF-05 | 截图与录制分开 | WorkbenchWindow.Navigation | 独立录制页，保留原录制控制器；跨页文档保留、路由和窄窗检查 |
| UXF-06 | 软件内下载更新 | GitHubUpdateClient、UpdateVersion、UpdateView；Publish/Release-GitHub | 22 单测、显式点击 UI 闭环；ux.5 公开 Release 实际匿名下载及哈希校验通过 |

当前：相关集成 140 PASS，单元 325 PASS；第二轮完整集成 1132 PASS / 4 FAIL / 26 SKIP，4 项录制颜色失败在旧基线同样复现，仍开放。导航 276 检查、GUI 30 图 / 121 检查通过，源码交接 P95 66.3322ms。最终 ux.5 专项 324 PASS / 0 FAIL / 1 SKIP，单元 325 PASS；实际 ZIP 26 组 / 891 检查、包 GUI 30 图 / 121 检查通过，交接 P95 88.0657ms。已发布公开预览版且匿名完整下载校验通过。另修复常驻渲染订阅性能回退与托管截止时间提前取消，记录见[报告](../docs/reports/UX-Followup-2026-11-20.md)。人工手感及多环境仍待用户验证。

ADR：[0089](../docs/ADR/0089-capture-feedback-and-pin-presentation.md)、[0090](../docs/ADR/0090-public-binary-release-updates.md)。发布操作见 [UPDATE_RELEASES](../docs/UPDATE_RELEASES.md)。
