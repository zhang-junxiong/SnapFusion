# M8：跨进程热键占用、回退和释放补验

基于`e09ac5a`，开始时工作树干净。本轮只新增测试和证据；产品代码、依赖、版本及固定RC47包不变。实际环境为Windows 11单屏2560×1440@100%，不代表Windows 10或完整平台验收。未安装或调用REA、未分析商业软件，未使用用户剪贴板或发送键盘输入。

## 需求→代码→测试

| 需求 | 实现 | 新验证 |
|---|---|---|
| CAP-001、APP-002 | HotkeyService.TrySet/Dispose；WorkbenchWindow.ApplySettingsAsync | WorkbenchHotkeyConflictTests四种动作冲突：原四绑定互换时，其中一个改为独立进程占用的组合；设置失败提示、内存及磁盘原配置保留、四个原组合仍不可被其他注册者占用；占用进程正常退出后同一设置成功、被替换组合释放，工作台退出后全部新组合释放 |
| CAP-001 | WorkbenchWindow构造与RegisterConfiguredHotkey | 启动配置的截图组合被独立进程占用：显示冲突提示、没有冒称注册成功、截图按钮保持启用、配置不被静默更改；外部释放后重新应用设置成功，退出后组合可重新注册 |

HotkeyConflictFixture是独立测试程序的专用启动模式，使用公开Win32 RegisterHotKey/UnregisterHotKey。它只尝试尚未被占用的Ctrl+Alt+Shift+F13–F24组合；没有足够空闲组合时明确SKIP，不能当作通过。本次五例均实际执行，没有SKIP。注册与注销在同一线程，父测试通过标准输入请求退出并检查真实退出码0；异常清理只终止本测试创建的进程，夹具另有20秒超时。正常测试宿主不会进入夹具模式。

“原绑定保留”的自动证据是另一个HotkeyService注册同组合被Windows拒绝，结合CurrentSettings/磁盘配置相等；并未声称实际物理按键已经触发截图。启动场景检查按钮启用，完整截图按钮管线另见[截图路径报告](M8-CapturePath-2026-11-07.md)。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ExternalHotkeyConflictRollsBackSwaps|FullyQualifiedName~StartupReportsExternalCaptureHotkeyConflict' --logger 'trx;LogFileName=hotkey-conflict-initial.trx' --results-directory artifacts/M8/hotkey-conflict-initial-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~Hotkey' --logger 'trx;LogFileName=hotkey-conflict-targeted.trx' --results-directory artifacts/M8/hotkey-conflict-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=hotkey-conflict-unit.trx' --results-directory artifacts/M8/hotkey-conflict-unit-trx
```

- 首轮4 PASS/1 FAIL、2秒，exit1；测试误用按钮名“截图”，实际为“区域 / 窗口截图”，查询无匹配。修正测试文案，没有修改产品行为。日志`artifacts/M8/hotkey-conflict-initial.log`及TRX保留。
- 工作台与热键定向回归98 PASS、0 FAIL、0 SKIP、39秒，exit0；日志`hotkey-conflict-targeted.log`及同名TRX目录。
- 完整解决方案构建0警告/0错误、3.09秒，exit0；日志`hotkey-conflict-build.log`。
- 单测192 PASS、0 FAIL、0 SKIP、6秒，exit0；日志`hotkey-conflict-unit.log`及同名TRX目录。

没有重新运行整套集成回归或重新打包；不把本轮局部结果与此前RC47完整796 PASS+1 SKIP合并冒充一次全量运行。无新生产架构决策或第三方依赖，未新增ADR。

## 长测状态与剩余门禁

北京时间17:24:04核对PID40448、实际路径及启动UTC刻度一致；固定RC47负载1416.15秒、139轮、24次worker，outcome=running、failure=null。ZIP SHA256仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。本轮构建/测试与长测并行，可能影响系统调度；不是静默独占环境。八小时尚未完成，后续见[RC47长测记录](M8-RC47Soak-2026-11-07.md)。

待用户在对应环境执行：用实际键盘触发四项快捷键；让常用常驻应用占用所选组合，确认设置提示及旧组合仍可触发；退出占用应用后重新保存并触发新组合；禁用后确认不再触发、退出后其他应用可以使用该组合。以上需在Windows 10/11及实际日常软件环境验证。当前CAP-001仍为部分验收，M8和正式发布门禁保持开放。
