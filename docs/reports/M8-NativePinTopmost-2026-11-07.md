# M8：贴图原生置顶、遮挡与焦点审计

基于`d69cc74`，开始时工作树干净。仅新增测试、扩展独立StartupProbe和显式脚本，产品源代码/依赖/版本不变。候选仍为未修改RC49包。环境为Windows 11、单屏2560×1440@100%；不是Win10、混合DPI或物理输入验收。

## 需求→代码→测试

PIN-003 → PinWindow.Topmost/NOACTIVATE原生样式、菜单切换与PinManager.ToggleTopmost → `tests/SnapFusion.Tests.Integration/PinNativeTopmostTests.cs`两例、`tests/SnapFusion.StartupProbe/PinTopmost.cs`正常入口实包流程。APP-002正常退出路径由同一StartupProbe保留检查。没有将WPF属性相等当作原生窗口层级已验证。

两例集成测试实际核对WS_EX_TOPMOST：单张默认置顶→取消→缩放/旋转/镜像/透明度变化→置顶→隐藏/显示→再取消；两张贴图批量取消/恢复。新增两例首次即通过，943ms，见`pin-native-topmost-first.log`及TRX。

## 正常入口的实际验证

通过`-PinTopmost`显式启用：沿用ADR-0063全新自有默认配置，敏感模式开启，热键/历史/贴图恢复/自动启动关闭。正常空参数启动RC49，原生文件框打开生成图并贴出一张真实贴图。

1. 将自有贴图移至其显示器工作区右下角，保留原生位置与源图尺寸；只移动本轮窗口，不移动鼠标或其他应用。
2. 在探针独立STA线程创建另一个进程中的非置顶夹具，校验原生可见与非置顶状态，并核对实际前台句柄。
3. 贴图置顶时，WindowFromPoint命中贴图；真实菜单取消置顶后，原生置顶位清除，另一个前台夹具遮住贴图并成为命中目标。
4. 再次从真实菜单置顶，原生位恢复，贴图重新成为命中目标；菜单结束后前台仍是夹具，NOACTIVATE样式仍在，原贴图HWND未被替换。
5. 正常界面退出、重启和再次退出，检查配置字节不变、会话/互斥体清理及真实退出码。

菜单消息阶段把自有贴图暂时移回原鼠标所在区域，菜单完成后移回隔离的遮挡测试位置；没有注入全局鼠标或键盘事件，不等同物理右键测试。

普通Window.Activate在本机会返回false。最终方法先核对前台属于本轮App/helper或不存在，再尝试普通激活；仅当本轮App仍占前台时，使用公开UI Automation.SetFocus切到自有夹具，并再次验证GetForegroundWindow。前台变为非本轮进程时不调用这一焦点请求；不修改前台锁定策略，不注入Alt键或附加其他程序输入线程。第一轮实际记录普通激活false、UIA请求成功；第二轮普通激活已成功。

## 实际命令和最终结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PinTopmostChangesNativeStyleAndSurvivesImageOperations|FullyQualifiedName~GroupTopmostChangesEveryNativeWindow' --logger 'trx;LogFileName=pin-native-topmost-first.trx' --results-directory artifacts/M8/pin-native-topmost-first-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=pin-topmost-unit.trx' --results-directory artifacts/M8/pin-topmost-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~PinResourceIsolationTests' --logger 'trx;LogFileName=pin-topmost-targeted.trx' --results-directory artifacts/M8/pin-topmost-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-pin-topmost-guarded-rc49 -PinTopmost -NoBuild
```

最终完整构建0警告/0错误、3.15秒（`pin-native-topmost-final-build.log`）；Unit192 PASS、5秒（`pin-topmost-unit.log`）；贴图定向78 PASS、52秒（`pin-topmost-targeted.log`），均exit0。后续仅修改独立探针焦点保护并再次构建/运行实包；没有重复计数或宣称重跑全量集成。

`normal-pin-topmost-guarded-rc49/report.json`：32项全true、failure=null、archived=true、defaultProfileAbsentAfter=true；七个App进程均exit0。helper PID35276 exit0、无超时，2026-11-07T11:28:34Z完成。原生样式、命中窗口、相对Z序和前台获取结果分别保存于`pin-topmost-observations.json`及`pin-layer-foreground-*.json`。仅记录本轮窗口和进程ID/样式信息，不保存其他应用标题、内容或屏幕图像。

## 失败和假设修正

- `normal-pin-topmost-rc49.log`首次构建因CS4014失败，未启动App；对明确由closed任务等待的Dispatcher调用使用显式弃值后编译通过。
- `normal-pin-topmost-built-rc49`、`normal-pin-topmost-observed-rc49`在非置顶夹具命中检查失败，但真实菜单已清除/恢复贴图原生置顶位。只读核对命中的现有窗口确有原生置顶位，证据为`normal-pin-topmost-occluder-style.json`；未操作该窗口，也不将遮挡直接认定为产品错误。
- `normal-pin-topmost-corner-rc49`移动贴图后原生菜单消息无法打开菜单，PIN_TOPMOST_MENU超时。后续仅把自有贴图移回原区域调用菜单，再移至测试角落；菜单恢复可用。
- `normal-pin-topmost-menu-position-rc49`、`normal-pin-topmost-raised-rc49`、`normal-pin-topmost-visible-rc49`、`normal-pin-topmost-zorder-rc49`的非置顶夹具命中仍失败。原生可见性一直为true，显式ShowWindow不是根因修复；Z序记录表明夹具仍在贴图之后（例如rank25对19），命中测试返回HTCLIENT，不能仅凭Show/SetWindowPos返回值认为它已处于前台。
- `normal-pin-topmost-foreground-rc49`、`normal-pin-topmost-precondition-rc49`明确停在真实前台前置条件。后者记录Window.Activate=false、foregroundIsFixture=false，前台仍属于本轮App；helper41056 exit1，受控配置成功留存且默认目录恢复不存在。
- `normal-pin-topmost-uia-focus-rc49`在公开UIA焦点操作后31项通过；加上菜单后的真实焦点检查形成`normal-pin-topmost-focus-return-rc49`32项通过；最终增加调用前的自有前台保护，形成上述guarded最终32项。

各失败报告/退出码和配置留存均保留，不把清理时终止的App称为正常退出。Windows限制前台获取，且可能拒绝满足一般条件的调用；参考微软[SetForegroundWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setforegroundwindow)。此次不能据此推断此前M6普通窗口置顶未生效的全部底层原因；但正常产品贴图路径在本轮条件下原生置顶切换、遮挡和焦点保持已有独立证据。

## 复现与仍待验证

在没有现有SnapFusion默认配置/实例的独立测试账户中，从项目目录运行上述显式脚本。若其他应用占据前台而检查拒绝继续，保留报告并在受控会话重新执行；不要修改系统前台策略或关闭日常应用来强行制造通过。完整人工检查仍需用物理鼠标/键盘，在常用应用之间切换，确认置顶、透明度、快捷键和托盘组合以及输入焦点；Win10、多屏和混合DPI分别记录，不以本机自有夹具替代。

RC49固定ZIP与产品代码未变，无新增依赖或重新打包。下一步继续透明度调整及贴图输入焦点的实际路径审计。M8与完整PIN-003验收仍开放。
