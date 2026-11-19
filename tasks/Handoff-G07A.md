# G07A：录制光标首帧与动画缺陷

- 状态：**G07A开发/自检完成（缺陷开放，未修复），待统一验收，继续G07B。**
- 关联：REC-001/002、M8-REC-CURSOR-003、T19、NFR-004。
- 本轮改动：新增 opt-in WGC 光标开关切换实验；未改产品代码。原生24会话诊断复现首帧缺光标（1 FAIL/1 PASS）；toggle 10会话为 baselineMissing=0/toggleMissing=1，负结果，未集成。
- 证据：`artifacts/handoff/G07A/dev-20261108-01/`；ADR-0083。
- 开放：首帧光标、动画光标、区域背景偏差、DXGI指针元数据PoC、最终GIF/MP4逐帧复核、混合DPI/RDP。
- 报告：[Handoff-G07A-2026-11-08](../docs/reports/Handoff-G07A-2026-11-08.md)
