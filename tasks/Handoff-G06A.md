# G06A：离线 OCR 与二维码

- 状态：**G06A开发/自测完成，待统一验收，继续G06B。**（2026-11-08，连续开发批次）
- 关联：OCR-001/002、AUX-001、T15/16、NFR-004/005/008。
- 本轮改动：新增“OCR文本关闭重开不保留”真实识别回归；产品代码未改。
- 结果：构建0/0、单测202、OCR/QR专项52 PASS、AdvancedTools 19 PASS、完整集成825 PASS/1 FAIL/5 SKIP/831；唯一FAIL为G07B `.lease`。
- 开放：干净机无VC++运行库、真实用户截图OCR、第三方扫码器交叉识别、断网矩阵G09；Tesseract仅en/de，混排走嵌入Paddle。
- 报告：[Handoff-G06A-2026-11-08](../docs/reports/Handoff-G06A-2026-11-08.md)
