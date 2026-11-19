# M8：受控异常退出后的正常入口恢复

基于`95a47af`，开始时工作树干净。仅扩展独立StartupProbe和显式脚本，不修改产品代码、依赖、版本或固定RC47包。环境为Windows 11单屏2560×1440@100%。新建带所有权标记的受控配置沿用ADR-0063：关闭热键、历史、自动恢复和启动项，启用敏感模式；默认目录原先不存在，结束后恢复不存在。

## 需求→代码→测试

APP-002/T14 → App.OnStartup正常互斥体分支、WorkbenchWindow.InitializePersistenceAsync会话标记与未完成退出提示、正常退出清理 → `tests/SnapFusion.StartupProbe/Program.cs`的`--simulate-crash`模式，由`scripts/Test-NormalStartup.ps1 -SimulateCrash`显式启用。

保留原有正常启动、第二实例唤回及界面退出14项路径，再新增八项检查：

1. 以空参数启动新的自有主实例，确认窗口和会话标记已创建后，明确终止此进程。
2. 真实退出码非零，原窗口失效；会话标记仍存在，互斥体已释放。
3. 再次以空参数启动候选包，通过UI Automation核对新进程的窗口，并实际读到“上次退出未完成”提示。
4. 调用新实例界面“退出”，确认正常结束、窗口/互斥体释放、会话标记删除。

报告逐进程记录`expectedCrash`，将指定故障注入与意外退出区分。默认脚本不启用故障模式；只终止探针创建的指定进程，不操作长测进程或其他应用。所有正常启动子进程均无参数，没有用诊断入口伪装正常恢复。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build tests/SnapFusion.StartupProbe/SnapFusion.StartupProbe.csproj -c Release --no-restore
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc47-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-crash-rc47 -NoBuild -SimulateCrash
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=normal-crash-unit.trx' --results-directory artifacts/M8/normal-crash-unit-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~InstanceActivationTests' --logger 'trx;LogFileName=normal-crash-targeted.trx' --results-directory artifacts/M8/normal-crash-targeted-trx
```

`artifacts/M8/normal-crash-rc47/report.json`：22项全true、failure=null、timedOut=false。九个App进程中，明确注入故障的PID2348真实exit−1且expectedCrash=true；其他八个均exit0，恢复后实例PID40204也为0。不能写成“九个进程全部正常退出”。helper PID33204 exit0，见同目录`process.json`。本轮一次执行即通过，没有未披露的失败重跑。

探针构建0警告/0错误、1.13秒（`normal-crash-probe-build.log`）；完整解决方案构建0警告/0错误、3.25秒（`normal-crash-solution-build.log`）；单测192 PASS、6秒（`normal-crash-unit.log`及TRX）；协议回归4 PASS、2秒（`normal-crash-targeted.log`及TRX），均exit0。未重新执行整套集成回归或重新打包。

配置字节保持不变。受控数据保留在报告retainedProfile指定目录，本次为`%LocalAppData%/SnapFusion.NormalStartupProbe.74b4fd3ae2fd4850bbb03d27d814b3d2`；默认SnapFusion目录不存在。运行中的SnapFusion只剩原长测PID40448。

## 精确边界与后续

此处“恢复”仅指异常退出后的正常再启动、会话提示及资源释放。测试配置关闭历史和贴图自动恢复，**没有证明图像、编辑对象、贴图快照或历史内容在异常退出后恢复**，也没有模拟正在写文件、磁盘满、系统断电或系统级崩溃。已有服务层恢复测试仍按其原范围记录，不与本轮拼接为完整数据恢复验收。

下一阶段通过正常界面和原生文件对话框打开生成图片、贴出并保存快照，再验证正常入口的内容恢复。真实物理输入、菜单Esc、Win10/混合DPI、睡眠/断电和用户数据升级门禁继续保留。M8未完成。

北京时间18:10:03核对固定RC47长测PID40448、路径及启动UTC刻度一致；负载4174.86秒、408轮/68次worker，running、failure=null。ZIP SHA256仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。与本轮测试/构建并行，八小时尚未结束，不能判定通过；见[长测记录](M8-RC47Soak-2026-11-07.md)。
