# M8：贴图原生滚轮、菜单与关闭补验

基于`d4f513c`，开始时工作树干净。本轮只修改测试和证据，没有修改产品代码、依赖、版本或固定RC47包。实际环境仍为Windows 11单屏2560×1440@100%。使用生成图和自有贴图HWND，没有使用用户剪贴板、移动系统光标、SendInput或商业软件分析。

## 需求→代码→测试

PIN-002、APP-002 → PinWindow.MouseWheel/HandleWheel/ApplyWheelZoom/ContextMenuOpening/BuildMenu/Closed、PinManager关闭回收 → `PinNativeInputTests.cs`中的六个理论测试，复用`PinWindowTests`的STA与原生窗口辅助代码。

- 每例向自有HWND连续发送八条正或负30单位的WM_MOUSEWHEEL。检查16ms合并队列存在且尚未调整尺寸；放行后只收到一次WM_SIZE，缩放倍率、鼠标锚点、实际窗口矩形和面板像素预算正确，源图未替换。
- 另两种结束路径分别在队列执行前：通过WM_RBUTTONDOWN/UP打开实际菜单，并用菜单弹窗的鼠标消息点击“关闭贴图”；或直接发送WM_CLOSE。菜单打开应取消排队缩放，等待后不能再改变尺寸。
- 关闭后验证HWND失效、窗口/图像/菜单引用解除、队列清空、计数和面板预算归零。使用**同一个**maxCount=1、源图预算64000像素的管理器重新创建贴图，确认旧对象没有占住名额或源图预算。

测试保留产品默认置顶，先发送鼠标进入消息以建立该自有窗口的输入目标。锚点来自当前系统光标的只读位置；光标在任务栏/工作区外、物理修饰键按下或测试期间移动时明确SKIP，不能计为通过。本次最终六例均执行通过，无SKIP。

## 命令、失败与最终结果

最终实际命令如下；日志和TRX均在`artifacts/M8`：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~NativeWheelBurstHonorsAnchor' --logger 'trx;LogFileName=pin-native-menu-click.trx' --results-directory artifacts/M8/pin-native-menu-click-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~PinInteractionProbeTests|FullyQualifiedName~PinResourceIsolationTests' --logger 'trx;LogFileName=pin-native-final-targeted.trx' --results-directory artifacts/M8/pin-native-final-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=pin-native-unit.trx' --results-directory artifacts/M8/pin-native-unit-trx
```

| 日志与同名TRX目录 | 结果与解释 |
|---|---|
| pin-native-initial | 4 PASS/2 FAIL、2秒、exit1；仅WM_CONTEXTMENU未打开WPF菜单，修正为完整右键按下/松开序列 |
| pin-native-right-button | 6 PASS、3秒、exit0；此时菜单关闭由测试设置IsOpen=false，尚未验证菜单项鼠标路径 |
| pin-native-targeted | 73 PASS/4 FAIL、56秒、exit1；两例未建立预期滚轮目标，另两例向弹窗发送Esc未关闭；记录保留 |
| pin-native-routing | 4 PASS/2 FAIL、3秒、exit1；保留默认置顶并补鼠标进入后滚轮例通过，改向贴图HWND发送Esc仍失败；诊断Keyboard.FocusedElement为空 |
| pin-native-menu-click | 6 PASS、3秒、exit0；菜单鼠标消息点击关闭项通过，替代测试手动关闭菜单；**不计Esc通过** |
| pin-native-final-targeted | 77 PASS、0 FAIL、0 SKIP、55秒、exit0；包含六个新增场景及既有贴图管理/资源/跨进程命中探针 |
| pin-native-build.log | 0警告/0错误、1.43秒、exit0 |
| pin-native-unit | 192 PASS、0 FAIL、0 SKIP、5秒、exit0 |

前五轮同一新增测试过滤器或相关回归过滤器，分别使用表中对应日志/TRX名称；早期相关回归未加`--no-build`。没有重跑整套集成回归或重新打包，不将局部结果合并冒充一次全量通过。无新增产品架构决策或第三方依赖。

## 未解决的输入验收

T06“Esc全程可退出”没有因本轮菜单鼠标路径通过而关闭。原生Esc消息探针中，WPF键盘焦点为空；向弹窗和贴图HWND发送消息均未关闭菜单。这是受控消息测试的失败事实，尚不能据此证明或否定物理右键打开后的实际键盘行为。微软说明键盘焦点决定键盘输入接收对象，且逻辑焦点不等于键盘焦点，见[WPF焦点文档](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/focus-overview)；已参考公开[ContextMenu实现](https://source.dot.net/PresentationFramework/System/Windows/Controls/ContextMenu.cs.html)，没有反编译商业软件。

待用户在专用环境：前台应用持续可输入时用真实右键打开贴图菜单，测试上下键、Enter和Esc，以及菜单关闭后的焦点归属；同时验证连续滚轮、拖动、20张大图及混合DPI。若实际Esc无效，需修复菜单焦点生命周期并重新验证不抢占输入的要求；不能凭本轮77项通过宣称T06或完整PIN-002已验收。

## 长测

北京时间17:42:29核对PID40448、实际路径及启动UTC刻度一致；固定RC47负载2524.17秒、247轮/42次worker，outcome=running、failure=null。ZIP SHA256仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。本轮构建/窗口测试与长测并行；八小时尚未完成，不能判定通过。后续见[RC47长测记录](M8-RC47Soak-2026-11-07.md)。
