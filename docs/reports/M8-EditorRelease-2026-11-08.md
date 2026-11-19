# M8：九种拖动工具的原生释放位置与输入前置条件

2026-11-08，源码基线 `f336696`，产品仍为RC59。本轮只修改测试和文档，没有产品行为、依赖或包版本变化。

## 已验证范围

EDT-001/002/004 → `EditorView`、`EditorSurface`、`AnnotationDocument` → `EditorNativeGestureTests.NativeReleasePositionCompletesEveryDragTool`。

新增36例：箭头、直线、矩形、椭圆、画笔、马赛克、模糊、涂抹、局部放大九种工具 × 有/无中间移动消息 × 50%/200%编辑缩放；分别使用90°/270°旋转，同时包含裁剪和边距。向自有真实HWND发送移动/按下/释放消息，不调用产品私有手势方法、不移动系统指针、不注入全局键鼠。

特意不发送最终位置的WM_MOUSEMOVE，而让WM_LBUTTONUP携带最终坐标。验证实际鼠标捕获、释放前WPF移动事件、最终图形边界/笔迹端点、非空合成输出、重复释放不重复提交，以及撤销/重做逐像素一致。原有36例移动、缩放、Esc、捕获中断和四种旋转保持通过。

起初怀疑EditorSurface释放时没有主动读取位置会遗漏落点。有效原生日志证实，当前WPF在该消息路径中先提供新位置的MouseMove，再处理释放；矩形最小四例已通过，随后全九种通过。没有证实产品缺陷，因此没有加入重复更新逻辑。微软[WM_LBUTTONUP文档](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-lbuttonup)说明释放消息自身包含客户区坐标；本轮的WPF事件顺序结论来自实际观测，并非该文档承诺所有输入路径相同。

## 测试夹具问题与修正

定向运行最初全部在IsMouseCaptured前置条件失败，旧36例也失败，不能当作落点缺陷反例。调整布局、尝试激活、显式原生显示、置顶分别未解决；路由观测显示合成位置命中自有窗口且窗口可见，但没有WPF鼠标事件。

最后将自有夹具移动到现有系统指针下方，保留不激活显示及置顶，原生消息才形成有效WPF事件。最终测试用GetCursorPos定位夹具，ShowWindow确保实际显示，IsWindowVisible和WindowFromPoint明确检查前提，然后验证捕获。移窗不等同于移动用户指针；窗口在finally关闭。没有保留强求前台的试验代码，也没有降低产品断言。

这修复了定向测试对当前指针所在位置的依赖；不据此推断所有Windows版本的内部路由实现。测试仍使用本机100%系统DPI，50%/200%是编辑缩放，不能替代混合DPI或物理鼠标验收。文字、编号不是拖动创建工具，未计入新增九种。

## 真实命令与结果

项目根目录PowerShell：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=editor-release-unit.trx' --results-directory artifacts/M8/editor-release-trx
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~EditorNativeGestureTests|FullyQualifiedName~EditorKeyboardTests|FullyQualifiedName~EditorRecoveryTests' --logger 'trx;LogFileName=editor-release-final.trx' --results-directory artifacts/M8/editor-release-trx
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~EditorKeyboardGeometryTests|FullyQualifiedName~EscapeLeavesDrawingToolBeforeAllowingWorkbenchDismissal|FullyQualifiedName~SelectionEscapeThenIdleEscapeRoutesToExistingHostCommandWithoutDiscardingEdits' --logger 'trx;LogFileName=editor-release-keyboard.trx' --results-directory artifacts/M8/editor-release-trx
```

- 构建：exit0，0警告/0错误，3.53秒；`editor-release-build.log`。
- 单测：202 PASS，7秒，exit0；`editor-release-unit.log`。
- 最终原生手势：72 PASS，7秒，exit0；`editor-release-final.log`。该轮过滤器后两个类名未匹配任何用例，72项均为EditorNativeGestureTests，不能声称覆盖键盘/恢复类。
- 随后使用实际键盘几何类与两个Esc方法名补跑：30 PASS，6秒，exit0；`editor-release-keyboard.log`。
- 有效最小路由观测：`editor-release-under-pointer.log`为矩形4 PASS，1秒；对应TRX含实际事件顺序。

中间失败全部保留于artifacts/M8：`editor-release-baseline.log` 36 FAIL/5秒；`editor-release-baseline-layout.log` 72 FAIL/9秒；`editor-release-baseline-active.log` 72 FAIL/8秒；`editor-release-baseline-visible.log` 72 FAIL/10秒；`editor-release-baseline-topmost.log` 72 FAIL/10秒；`editor-release-routing.log` 4 FAIL/1秒。所有这些轮次产品代码相同，失败未取得有效捕获，不作产品功能结论。对应TRX全部在editor-release-trx。只读输入桌面审计的字符串封送未指定Unicode，名称只读到D，因此不将名称作为桌面判据。

使用UI/UX Pro Max做交互范围核对；检索没有提供此WPF原生释放问题的直接规则，采用本项目现有捕获/取消约定与实际事件证据。未采用与桌面项目无关的移动端布局建议、未更改外观。

未重跑整套回归，也不把本轮分项结果拼成新一轮全量；产品不变，不重打包。RC59全量及实包证据仍见原报告。物理鼠标/键盘、输入法、Win10/混合DPI、光标首帧等发布缺口继续开放。2026-11-08 00:34:34+08核对RC47八小时负载PID40448，路径/启动时间匹配，已运行27246.86秒、running、failure=null；仍未达到28800秒，不宣称完成。
