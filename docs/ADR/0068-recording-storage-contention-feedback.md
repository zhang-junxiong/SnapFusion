# ADR-0068：录制文件占用需要明确的重试反馈

- 状态：已实现；GIF/MP4两条受控占用流程通过，完整869 PASS+1 SKIP，实包21组484项、正常入口14项通过。
- 关联：REC-002、APP-002、NFR-004。

恢复校验遇到共享锁时，原有STORAGE_IO提示仅指向空间、写入权限或容量上限，不能指导用户解除占用后重试。按[Windows公开错误码](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)将IOException的0x80070020/0x80070021归为STORAGE_BUSY，界面提示等待占用结束、刷新列表并重试导出，保留已提交帧。其他IO/权限/容量分类不变，无新增依赖。

保持独占租约，不绕过活跃任务、不自动删除占用文件、不强制结束其他进程、不在截图路径等待重试。失败后释放离线任务门；用户在占用解除后明确重试，使用同一录制工作进程。状态和文案通过真实RecordingWindow与工作进程验证。

本决策不等同于解决RC52的间歇性退出后共享冲突。12次原测试复查未复现，锁持有者尚未确定。微软[进程终止说明](https://learn.microsoft.com/en-us/windows/win32/procthread/terminating-a-process)及[TerminateProcess说明](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess)不能作为本机具体锁持有者的证据；不据此推断是系统、杀毒软件或测试问题。

证据见[报告](../reports/M8-RecordingLease-2026-11-07.md)。
