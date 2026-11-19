# ADR-0069：保留原始失败并只读诊断测试租约

- 状态：测试诊断已实现；受控自有锁验证通过。
- 关联：APP-002、NFR-004、REC-002；不改变产品行为。

录制让路测试的恢复/清理偶发共享冲突再次出现；目录清理异常可能遮盖更早失败。先在测试主体的catch中记录原始异常，再在失败清理时记录异常并查询自有测试目录内最多8个.lease文件。失败仍向上抛出，不通过固定睡眠、重试删除或放宽独占保护获得绿灯。

采用公开的[Restart Manager查询接口](https://learn.microsoft.com/en-us/windows/win32/api/restartmanager/nf-restartmanager-rmgetlist)，为具体测试文件注册临时会话，最多读取64个占用者；记录返回码和PID，关闭会话。只调用StartSession/RegisterResources/GetList/EndSession，不调用Shutdown或Restart，不读取屏幕、剪贴板或其他进程内存；不输出应用/服务名称。无新增第三方依赖，诊断只编译在测试程序中。

自测用本进程持有的真实FileShare.None租约：查询返回当前PID，随后另一次独占打开仍失败，证明查询没有释放保护锁。查询时没有占用者或非零返回码不能证明更早不存在占用；也不能确定已退出的进程就是当时持有者。

证据见[光标导出及回归报告](../reports/M8-RecordingCursorExport-2026-11-07.md)。
