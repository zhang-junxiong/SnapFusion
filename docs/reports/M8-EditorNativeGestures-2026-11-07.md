# M8：编辑器原生窗口消息手势补验

基于`82420e7`，开始时工作树干净。本轮新增测试，不修改产品代码、依赖、版本或固定RC47包。实际为Windows 11单屏2560×1440@100%。测试采用生成纹理图和本测试创建的WPF窗口；通过公开Win32 SendMessage向该HWND定向发送鼠标和Esc消息，未移动系统光标、未使用SendInput或用户剪贴板。工具按钮通过真实WPF Click路由选取，未通过反射写入手势状态；反射仅定位现有控件。

## 需求→代码→测试

EDT-001、EDT-002 → EditorView工具切换/取消、EditorSurface原生输入路由/CompleteInteraction/CancelInteraction、AnnotationDocument历史、AnnotationRenderer导出 → `tests/SnapFusion.Tests.Integration/EditorNativeGestureTests.cs`。

新增36例＝3个编辑缩放（50%/100%/200%）×4个旋转方向×3种结束方式。每例均使用已裁剪、带留白的纹理图，依次执行：

1. 鼠标窗口消息创建矩形，检查鼠标捕获、预览存在、释放后对象几何与导出像素；撤销回到原合成图，重做恢复逐字节相同的结果。
2. 切换选择工具后移动对象，再拖动右下角缩放；检查源坐标几何、导出变化及两次操作各自的撤销/重做像素。
3. 开始第二个矩形，再分别以鼠标松键、Esc或WM_CANCELMODE导致的捕获丢失结束。Esc应放弃草稿且不新增撤销记录；正常松键和捕获丢失沿既有逻辑提交一次。之后迟到的松键消息不得重复提交。三种路径均无悬挂鼠标捕获或未提交草稿。

整数设备像素无法精确表达布局产生的小数DIP偏移，因此几何断言容许半个设备像素折算到图像坐标的误差；撤销/重做导出像素仍采用完全相等断言。50%/200%是**编辑缩放**，不是系统DPI测试。

## 实际命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorNativeGestureTests' --logger 'trx;LogFileName=editor-native-initial.trx' --results-directory artifacts/M8/editor-native-initial-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorNativeGestureTests' --logger 'trx;LogFileName=editor-native-expanded.trx' --results-directory artifacts/M8/editor-native-expanded-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorNativeGestureTests' --logger 'trx;LogFileName=editor-native-expanded-fixed.trx' --results-directory artifacts/M8/editor-native-expanded-fixed-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorNativeGestureTests|FullyQualifiedName~EditorTransformsTests|FullyQualifiedName~EditorKeyboardGeometryTests|FullyQualifiedName~EditorEscapeTests' --logger 'trx;LogFileName=editor-native-targeted.trx' --results-directory artifacts/M8/editor-native-targeted-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=editor-native-unit.trx' --results-directory artifacts/M8/editor-native-unit-trx
```

| 记录（均在artifacts/M8） | 真实结果 |
|---|---|
| editor-native-initial.log / TRX | 1 FAIL、860ms、exit1；首个测试错误要求整数几何，实际Y=25.24，差0.24像素；改为设备像素取整容差 |
| editor-native-expanded.log | 编译失败CS1503、exit1；WM_KEYUP的uint常量不能隐式转nint；修正测试参数类型，没有执行测试，不存在本轮TRX |
| editor-native-expanded-fixed.log / TRX | 初步三缩放×三结束方式9 PASS、0 FAIL、1秒、exit0 |
| editor-native-targeted.log / TRX | 加入裁剪/留白/四旋转后的36新例及既有相关测试，共97 PASS、0 FAIL、0 SKIP、15秒、exit0 |
| editor-native-build.log | 完整解决方案构建0警告/0错误、3.03秒、exit0 |
| editor-native-unit.log / TRX | 192 PASS、0 FAIL、0 SKIP、6秒、exit0 |

未发现本轮范围内的产品缺陷，未新增生产架构决策/ADR或第三方依赖。没有重跑全部集成测试或重新打包，不将本轮结果拼成一次全量回归。

## 固定候选与剩余范围

北京时间17:30:42核对PID40448、实际路径与启动UTC刻度一致；负载1816.51秒、178轮/30次worker，outcome=running、failure=null。RC47 ZIP哈希仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`。本轮窗口测试/构建与长测并行，可能影响系统调度；八小时未完成。后续见[长测记录](M8-RC47Soak-2026-11-07.md)。

窗口消息不是物理输入验收。仍需用户在相应设备以真实鼠标重复矩形创建、选择移动、缩放、Esc放弃及切换应用中断，确认鼠标捕获释放和撤销结果；补齐其他工具、中文输入法、多屏混合DPI和实际快速连续输入。不要将本轮矩形路径扩展宣称为全部标注工具输入通过。EDT-001/002仍为部分验收，M8开放。
