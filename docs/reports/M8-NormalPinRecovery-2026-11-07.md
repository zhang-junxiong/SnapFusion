# M8：正常入口打开图片、贴图与内容恢复

基于`2522c78`，开始时工作树干净。仅扩展独立StartupProbe与显式脚本，产品代码、依赖、版本和固定RC47包不变。实际环境为Windows 11、单屏2560×1440@100%；不是Win10或混合DPI验收。

## 需求→代码→测试

PIN-001 → Workbench打开图片/贴出当前图与PinManager；PIN-005、APP-002 → Workbench周期/退出快照与正常启动恢复；PIN-004 → PinWindow穿透菜单与恢复安全状态。上述路径由`tests/SnapFusion.StartupProbe/PinRecovery.cs`及`Program.cs`调用未修改RC47包的空参数入口验证，脚本开关为`-PinRecovery -SimulateCrash`。不使用产品诊断入口代替正常启动。

沿用ADR-0063的全新受控默认配置：原默认目录和正常实例必须不存在；仅此模式开启贴图恢复并关闭敏感模式，历史/热键/自动启动仍关闭。输入为探针生成的256×160确定性PNG，无用户截图或剪贴板内容。

1. UI Automation调用真实“打开图片…”按钮，在原生文件框填入生成图绝对路径，通过公开GetDlgItem/BM_CLICK点击真实确认按钮；核对按钮所属PID。
2. 调用“贴出当前图”，确认实际贴图HWND。通过界面退出，读取真实快照清单，验证文件SHA256以及解码后每个BGRA像素与源图相同。
3. 正常重启核对恢复窗口位置、物理尺寸、非穿透样式，再正常退出并验证第二次快照像素。
4. 再启动后用SetWindowPos移动自有贴图至160,160，通过实际右键菜单开启穿透，确认WS_EX_TRANSPARENT已置位。等待产品15秒周期快照确实记录新位置，再验证落盘像素。
5. 明确终止指定故障实例；重新正常启动，读到未完成退出提示。贴图位置/尺寸匹配周期快照，穿透自动关闭。最后从界面退出并再次验证像素、会话标记与互斥体释放。

四份快照的解码像素SHA256均为`9A52F6181AB222F5F9D6E4635441E166F162CD18131428C1C632AA3221E4B4AD`。这里证明持久化内容和恢复窗口几何，不把落盘像素比较说成实际屏幕渲染像素验收。

## 实际命令与结果

```powershell
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc47-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-pin-pass-recovery-rc47 -SimulateCrash -PinRecovery
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=normal-pin-unit.trx' --results-directory artifacts/M8/normal-pin-unit-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~InstanceActivationTests' --logger 'trx;LogFileName=normal-pin-targeted.trx' --results-directory artifacts/M8/normal-pin-targeted-trx
```

最终`normal-pin-pass-recovery-rc47/report.json`：41项全true、failure=null、无超时。九个App进程中八个正常exit0；指定故障PID24580 exit−1且expectedCrash=true，恢复实例PID6080 exit0。helper PID37544 exit0，2026-11-07T10:24:45Z完成，见`process.json`。配置字节不变，受控数据留存于报告指定的`.bcdf425a03174eb985e301460bbcce53`目录；默认配置目录恢复不存在。长测进程未被操作。

完整构建0警告/0错误、4.43秒；Unit192 PASS、4秒；定向集成116 PASS、41秒，均exit0。输出为`artifacts/M8/normal-pin-solution-build.log`、`normal-pin-unit.log`、`normal-pin-targeted.log`及对应TRX。未重新执行全量集成或重新打包，无新第三方依赖。

## 保留的失败与修正

- 首次`normal-pin-recovery-rc47`通过六项启动检查，但UIA没有找到文件框确认按钮，报OPEN_DIALOG_BUTTON。清理后原报告archived=false；稍后再次核对自有标记、非重解析点、互斥体不存在和同父目录目标后，安全移至原所有权目录，补充`cleanup-recheck.json`，未修改原失败报告。未证明最初清理未完成的精确原因；最终清理增加最多3秒互斥体释放等待。
- `normal-pin-dialog-corrected-rc47`扩大UIA按钮匹配后仍超时；受控目录成功留存。不能据此声称产品没有确认按钮。诊断只保留控件类型/ID/布尔标签匹配，未记录系统文件列表内容。
- 改用公开Win32对话框确认按钮后，`normal-pin-native-dialog-rc47`40项通过。随后增加崩溃前真正开启穿透的路径，形成最终41项通过的独立证据。参考微软[GetDlgItem](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getdlgitem)与[BM_CLICK](https://learn.microsoft.com/en-us/windows/win32/controls/bm-click)，未逆向任何商业软件。
- 恢复贴图时不能依赖Process.MainWindowHandle代表工作台，探针改为按自有PID和工作台标题查找。产品行为未改。

## 验收边界

异常退出发生在周期快照已提交之后，不是写入中断、系统断电或磁盘满；本轮没有历史/编辑对象恢复、多贴图布局、断屏迁移、实际拖动或物理菜单点击。原生消息和UI Automation不等于物理输入。真实Win10、混合DPI、托盘操作、剪贴板粘贴、原生保存框与当前RC47八小时长稳仍保留门禁；用户执行步骤见`docs/RELEASE_GATES.md`和`docs/USER_GUIDE.md`。M8未完成。
