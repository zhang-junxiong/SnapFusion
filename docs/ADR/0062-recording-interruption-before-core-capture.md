# ADR-0062：录制让路超时的终止状态与恢复

- 日期：2026-11-07
- 状态：实现，见[RC47报告](../reports/M8-RecordingPriority-2026-11-07.md)
- 关联：NFR-004、REC-001、REC-002、CAP-006、APP-002

## 问题

RecordingWorkerClient.SendAsync在进入try之前等待exchange。核心截图暂停的250ms期限若在此处到期，PauseForCoreCaptureAsync会终止进程和释放高级任务入口，但旧Status仍可为Recording。两个反例复现“截图已经继续，录制窗口却仍认为正在录制”；正常暂停对照通过。

同时，已经在途的回复可能晚于中断到达，不能把已失效客户端重新发布为健康状态。失效客户端也不应让用户刷新两次才能进入恢复列表。

## 决定

增加单向interrupted标记。Interrupt先发布标记，再取消客户端生命周期、终止自有子进程并释放互斥入口；排队中的请求因此立即取消。Status保留最后合法回复中的JobId、帧数等信息，但只要已经中断就始终投影为Failed/WORKER_INTERRUPTED，不会被迟到回复改回Recording。后续请求直接报告进程中断。

RecordingWindow在请求完成后读取客户端当前状态，而不是直接发布旧任务返回的快照。EnsureClientAsync遇到中断或已退出进程时先清理再建立新连接，因此一次刷新即可列出可恢复作业并允许重新录制。核心截图的250ms暂停预算保持不变；正常截图后录制仍停在Paused，不自动恢复。

客户端DisposeAsync现在等待被终止的worker真实退出再释放Process对象，避免重建连接或清理暂存时仍有旧租约。核心让路路径仅发出中断，不等待整个Dispose，因此不把进程退出等待放进截图暂停预算。微软说明[Process.Kill异步执行](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill?view=net-10.0)；等待通过[WaitForExitAsync](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.waitforexitasync?view=net-10.0)完成。首次完整回归的租约占用异常触发此审查，但被其遮蔽的更早断言无法从原报告恢复，不能声称已确认其原始原因。

应用探针通过新录制worker的List协议验证确认帧，不向主应用增加录制引擎程序集引用。生产资源隔离和许可证清单不变。

## RC46窗口过渡纠正

RecordingWindow和ScrollCaptureWindow已经在SourceInitialized永久禁用自身过渡。将二者加入RC46临时作用域会在释放时错误地启用过渡；三个截图入口现在仅对默认启用过渡的工作台/历史/离线工具/贴图管理/对比/附件使用临时作用域。两类采集控制窗保留原策略。[ADR-0061](0061-hide-capture-windows-without-dwm-transitions.md)已追加纠正，原失败/通过证据保留。

## 验证范围

真实自有窗口WGC录制、真实录制子进程；受控阻塞客户端通信队列、主动终止自有worker、正常暂停三个场景。验证截图完成、UI状态、确认帧恢复、一次刷新后重新录制、排队请求取消和高级入口释放。M6实际应用另加入七项检查。

250ms是配置的等待预算，不是所有机器的绝对截止时间；测试使用1秒让路/2秒截图的宽限检测回归，实测耗时单独记录。未把这些短时故障检查当成全局热键端到端P95、真实第三方目标、磁盘极限、Win10/混合DPI或八小时稳定性验收。
