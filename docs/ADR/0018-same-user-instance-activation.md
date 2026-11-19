# ADR-0018：重复启动唤回已有工作台

2026-11-07，采纳；APP-002/T14。负责人：主工程代理。

RC1使用会话级命名互斥量保证单实例，但已有窗口隐藏时，再次双击程序只退出第二进程，用户可能误认为启动失败。保留原互斥量，增加仅用于显示工作台的本机命名管道；不增加命令行文件打开、截图或数据传输接口。

管道名由会话ID和当前用户SID的SHA256前缀构成，不将SID写日志。客户端和服务端均使用`.NET PipeOptions.CurrentUserOnly`，Windows核对相同账户与提升级别；服务端FirstPipeInstance拒绝接管已占用管道。客户端只连本机`.`，请求和确认均为单字节1；未知请求返回0，不触发动作。使用固定小缓冲，单个连接1秒截止，第二实例等待至多3秒。未回应时提示从托盘打开，不创建第二个工作台。

主进程在Dispatcher执行原有ShowWorkbench，恢复隐藏/最小化状态。第二进程从管道句柄取得目标PID，仅尝试将自身已有的前台许可授予该PID；不模拟输入、不改系统前台策略、不提权，Windows可拒绝前台切换。退出取消监听并关闭句柄，托盘入口始终保留。

首轮测试发现过早Disconnect丢弃未读确认，保留失败TRX；改为等待客户端读取确认并关闭连接，同一1秒截止避免慢连接占用。后续全量测试发现EOF使IsConnected=false但原生句柄仍须Disconnect才能复用；改为记录成功连接并无条件执行该次断开，连续30次请求覆盖。客户端对瞬时IO错误在原3秒总截止内重试；显示工作台是幂等操作。UI回调也受等待截止约束，迟到的已排队显示操作可能随后执行，但不阻塞管道继续处理。

依据：[PipeOptions官方定义](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions?view=net-10.0)、[DisconnectNamedPipe未读数据语义](https://learn.microsoft.com/en-us/windows/win32/api/namedpipeapi/nf-namedpipeapi-disconnectnamedpipe)、[AllowSetForegroundWindow前台限制](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-allowsetforegroundwindow)。这不是网络上传接口，不能承诺跨权限级别或跨账户唤回。无新增第三方依赖；回滚可移除监听并恢复第二实例仅退出。
