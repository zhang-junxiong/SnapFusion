# ADR-0083：光标开关切换不能可靠预热 WGC 首帧

- 状态：已采纳为负结果；产品保持 RC60 行为，缺陷开放。
- 关联：REC-001/002、NFR-004、M8-REC-CURSOR-003、ADR-0076、ADR-0078。
- 日期：2026-11-08。

## 背景

原生 WGC 在开启光标时偶发首帧缺少光标，下一帧恢复；ADR-0076 保留原生诊断，ADR-0078 拒绝静态 CopyIcon/DrawIconEx 合成。本阶段验证一个不丢帧、不睡眠的候选：构造会话后把 `IsCursorCaptureEnabled` 先关再开，期望强制光标合成器初始化，使第一帧即带光标。

## 证据

- 测试内实验：10 个会话，每个会话构造一次 baseline、一次 toggle，均读取首个非空帧并统计光标区域像素；光标保持静止在自有测试窗口上。
- 结果：`baselineMissing=0; toggleMissing=1; sessions=10`。toggle 变体反而出现一例首帧光标像素为 0；未证明任何改善。
- 原生 24 会话诊断（`SNAPFUSION_CURSOR_STARTUP_EVIDENCE`）：`disableTransitions=False` 一例首帧 `CursorPixels=0`、`Enabled=true`，同组另一变体通过；逐帧 JSON 保存在 `artifacts/handoff/G07A/dev-20261108-01/startup/`。
- 同一轮产品 PNG 光标测试 2 PASS；通过不能关闭偶发缺陷。
- 额外观察：会话构造返回时 `NativeTimestamp` 已早于构造结束（约 -18.7ms），说明第一帧可能早于会话初始化完成；这与“开关切换”假设不充分一致。

## 决策

不将该 toggle 集成产品。理由：没有可重复的首帧改善，且引入一例新缺失；没有证据支持固定开关时序在所有窗口/区域/动画下成立。

## 后果与后续

- 首帧光标缺失、动画光标（CopyIcon 只有一帧）与区域背景偏差保持开放。
- 下一步只接受公开 API 的新 PoC：DXGI 桌面复制指针元数据，或基于内容哈希的 WGC 预热/延迟提交，但必须证明不丢首帧、不睡眠、动画/热点/缩放/遮挡/DPI/资源成本，且不得混叠原生与手工光标。
- 在完整修复前，不缩小需求、不放宽逐帧断言、不以静态光标 PoC 替代。
