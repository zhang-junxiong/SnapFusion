# M8-REC-TEMP-001：强制终止编码后的临时导出清理

- 状态：已修复，源码/RC58包内专项通过；全量另有光标失败，M8未关闭。REC-002、NFR-004。
- 证据：`large-gif-opaque.trx`中的`CoreCaptureRemainsUsableDuringRealMaximumSizeGifEncoding`。4096×4096编码到第1帧后截图触发WORKER_INTERRUPTED，415.2ms返回，刷新新worker后3张确认PNG可恢复、哈希不变，但仍有1个`.encoding.tmp`，23044914字节。
- 原代码：RecordingEngine.EndEncoding仅在正常清理时删除临时输出；强杀不执行清理。新worker的List/恢复路径没有回收旧编码临时文件。本轮测试的通过范围是核心截图与帧恢复，不包含临时清理验收。
- RC58实现：在确认作业所有权和排他租约后，有限地清理应用生成且未提交的编码临时文件；不得删除完整GIF/MP4、确认PNG、未知文件或越出作业目录。
- 必要验证：真实编码强杀/重连后的回收；活动worker租约保护；文件占用失败及随后重试；重解析路径/坏清单/未知名称保护；原确认帧与已有成功导出哈希不变；清理不得阻塞核心截图路径。
- 不改变00–12需求基线，也不以该任务文档代替实现。

- RC57实包组件再次复现：截图427.8ms、worker PID7732退出、3张确认帧完整；遗留1个23044914字节临时文件，见rc57-package-pressure.trx。八例通过不包含临时清理验收。

- RC58：日志相关34例、真实worker专项13例通过。最大尺寸截图374.2ms返回且残留0；GIF/MP4强杀后重连保留原成功输出和40张确认帧。见[修复报告](../docs/reports/M8-AbandonedExports-2026-11-07.md)、ADR-0074。

- 固定RC58：包内回收专项13 PASS，实际最大尺寸编码截图420.2ms后残留0；成功GIF/MP4与确认帧哈希不变。包内功能484项/正常入口14项通过；全量906 PASS/1 FAIL/1 SKIP，光标失败另见M8-REC-CURSOR-003。仅关闭本缺陷范围，不关闭性能/完整FR验收。
