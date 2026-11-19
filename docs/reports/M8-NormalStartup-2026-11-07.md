# M8：候选包正常启动、单实例与界面退出

基于`1660ea6`，开始时工作树干净。本轮新增独立测试程序和运行脚本，没有修改生产源码、依赖、版本或固定RC47包。实际为Windows 11单屏2560×1440@100%。执行前确认默认`%LocalAppData%/SnapFusion`不存在，唯一运行中的SnapFusion进程为既有独立长测PID40448；本轮不操作该进程。设计见[ADR-0063](../ADR/0063-normal-startup-owned-profile-probe.md)。

## 需求→代码→证据

| 需求 | 既有产品路径 | 本轮证据 |
|---|---|---|
| APP-001 | WorkbenchWindow.OnClosing、TrayService、实际“退出”按钮 | 正常窗口关闭后保持进程存活并隐藏到已注册托盘；UI Automation展开更多工具并调用真实退出按钮，进程正常退出 |
| APP-002/T14 | App.OnStartup无参数分支、Local互斥体、InstanceActivation、ShowWorkbench、退出会话标记 | 隐藏/最小化时第二实例唤回同一窗口；三个同时启动的第二实例退出且主实例继续；退出释放HWND/互斥体/会话标记，再启动成为新主实例并正常退出 |

测试代码为`tests/SnapFusion.StartupProbe/Program.cs`，入口为`scripts/Test-NormalStartup.ps1`。被测程序是实际解压RC47的SnapFusion.exe，全部七次启动均为**空参数列表**，不是诊断入口。生成的配置关闭热键、历史、启动项和自动恢复，启用敏感模式；没有截图、用户剪贴板、物理键鼠输入或商业软件分析。UI Automation仅从自建进程的窗口句柄进入控件树，并再次核对ProcessId。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build tests/SnapFusion.StartupProbe/SnapFusion.StartupProbe.csproj -c Release --no-restore
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc47-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-rc47-corrected -NoBuild
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=normal-startup-unit.trx' --results-directory artifacts/M8/normal-startup-unit-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~InstanceActivation|FullyQualifiedName~ActivationProbe|FullyQualifiedName~StartupPinRecoveryTests' --logger 'trx;LogFileName=normal-startup-targeted.trx' --results-directory artifacts/M8/normal-startup-targeted-trx
```

最终正常启动报告为`artifacts/M8/normal-startup-rc47-corrected/report.json`：14项全true、failure=null、timedOut=false；七个App进程40036、40928、21908、7360、24368、37044、8196全部exit0。独立helper PID2404也exit0，记录在同目录`process.json`。14项检查涵盖上述路径及配置字节不变；不是14个不同功能的完整验收。

正常退出后会话标记删除，默认目录恢复为不存在。带本轮所有权标记的配置和生成日志保留在报告`retainedProfile`指向的同卷唯一目录，本次为`%LocalAppData%/SnapFusion.NormalStartupProbe.1a20d31cecec4ecbb09adc072f1158ed`；没有删除或覆盖原有用户配置。此条件只证明本次受控运行，不能推广为已有真实用户数据的升级/卸载验收。

完整解决方案构建0警告/0错误、2.72秒，日志`normal-startup-solution-build.log`；单测192 PASS、0 FAIL、6秒，日志/TRX为`normal-startup-unit`；匹配到的四项InstanceActivation协议回归全部PASS、2秒，日志/TRX为`normal-startup-targeted`。没有重新执行整套集成回归或重新打包。新测试项目的project.assets.json中第三方package依赖为0。

再次以同一非空输出目录调用脚本，明确拒绝并保持原report.json哈希不变：`AC87906579B3B3EC04DD890F79933F5CC3C4E7D7C1394697C180D8AAF000BE73`，见`normal-startup-output-guard.json`。

## 保留的失败记录

1. `normal-startup-probe-build.log`：初版编译失败CS4007，Span比较接收者跨await；先读取字节数组再比较后构建通过（`normal-startup-probe-build-fixed.log`，2.43秒）。
2. 初版模块初始化入口停滞；自有helper PID12508于UTC09:53:57停止，真实exit−1，见`normal-startup-rc47-process.json`。没有正常App启动记录，默认目录未创建。该入口已移除，改为独立async Main；原因判断及边界见ADR。
3. 独立helper首轮`normal-startup-rc47-final/report.json`记录前五项通过，但BURST_RESTORE超时。测试曾直接ShowWindow(SW_HIDE)，没有使用产品的WPF关闭到托盘路径；修正为WM_CLOSE并等待实际隐藏。该失败轮五个第二实例exit0，主实例34116在失败清理时终止、exit−1，不能当作正常退出；配置已留存，默认目录恢复不存在。
4. 修正后才得到上述14项/7进程全通过。早期文件名中的“final”不代表成功，以报告failure与退出码为准。

## 长测与后续

北京时间17:58:52核对长测PID40448、路径与启动UTC刻度一致；负载3508.52秒、343轮/58次worker，outcome=running、failure=null。ZIP SHA256仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。本轮UI及构建与长测并行，八小时尚未完成；见[RC47长测记录](M8-RC47Soak-2026-11-07.md)。

下一步可在同样受控条件下验证异常退出后的正常启动恢复。仍需专用账户/设备补齐物理托盘点击、菜单Esc、Explorer重启、登录启动、真实用户配置迁移、睡眠/断电及Win10/混合DPI。若默认目录已有数据，此探针会拒绝；应使用独立测试账户，不搬走或删除日常数据来凑通过。M8和完整APP-001/002验收保持开放。
