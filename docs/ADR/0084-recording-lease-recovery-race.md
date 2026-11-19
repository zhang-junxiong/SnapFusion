# ADR-0084：录制租约恢复竞态源于进程退出后的句柄释放

- 状态：采纳；修复测试同步，不改变产品排他租约语义。
- 关联：REC-001/002、APP-002、T19/20、NFR-004、G07B。

## 背景

完整集成长期间歇出现 `RecordingJournal.OpenLease` 的 `.lease` 共享冲突。原失败测试在 `Process.Kill()` 后 `WaitForExitAsync` 返回即调用 `RecordingJournal.Recover`。

## 证据

新增 `KilledWorkerReleasesItsJournalLeaseBeforeRecovery`：启动真实录制 worker、提交帧、强杀并 `WaitForExit`，然后以 `FileShare.None` 反复尝试打开同一 `.lease`。

本机结果：`leaseOpened=True; attempts=5; waitMs=51.964`；前 4 次仍为“being used by another process”。说明 `WaitForExit` 返回时 Windows 尚未释放 worker 的排他文件句柄，立即恢复会与系统清理竞争。

## 决策

- 不删除/放宽排他租约，不忽略 `IOException`，不把重试当产品修复。
- 在测试恢复前增加有界 `WaitForLeaseReleaseAsync`：每 10ms 探测，最多 2s；仍被持有则抛错，仍能区分“真正的活动录制”。
- 覆盖已强杀/失败后恢复的测试调用点；恢复产品 API 仍立即执行，活动任务不会被误恢复。

## 后果

- 目标失败测试连续 3 次通过；G07B 完整集成不再出现 `.lease` FAIL。
- 产品恢复逻辑没有新增等待/重试；真实活动录制仍由排他租约保护。
- 仍开放：真实磁盘满、GIF/MP4 系统播放器、真实动画光标、G07A 首帧缺光标；某次通过不关闭这些门禁。
