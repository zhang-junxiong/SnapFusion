# M8：透明贴图变换、显示恢复与再次保存

基于`1c63446`，本轮开始工作树干净；仅修改测试、独立StartupProbe和文档，未修改产品、依赖、版本或固定RC50包。实际环境为Windows 11、单屏2560×1440@100%。上一轮RC50修复未编辑导出保真，本轮检验后续变换与恢复，不把两轮结果合成一次全量测试。

## 需求→代码→测试

- PIN-004 → PinWindow.Rotate90/Mirror/GetImage → `tests/SnapFusion.Tests.Integration/PinAlphaTransformTests.cs`八例，及StartupProbe.PinAlpha真实菜单。
- PIN-003/005、APP-002 → PinSessionService.CheckpointAsync/LoadAsync、WorkbenchWindow恢复流程、PinWindow显示/穿透 → StartupProbe.Program/PinRecovery/PinAlpha的正常退出、周期快照、指定故障与正常重启。
- EDT-003、PIN-001 → PinWindow保存菜单/WorkbenchWindow.SavePinnedImageAsync/ImageTransfer → 原生保存框、PNG解码和全部BGRA字节比较。

八例使用19×17任意RGB、覆盖全部256档alpha的图；四种旋转角度×是否镜像。独立坐标排列计算预期，逐字节验证GetImage、复制回调、保存回调后的PNG回读；缩放75%与窗口透明度25%不写入图片。四次旋转和两次镜像后回到原状态，源图未变。这里的菜单通过WPF事件调用，复制回调不接触实际剪贴板，不能当作物理鼠标或剪贴板验证。

## 正常入口的完整路径

-PinOpacity先做原有不透明/透明图显示验证，再从真实贴图菜单执行顺时针90°与水平镜像。源图256×160变成160×256；独立预期为(x,y)映射到(y,x)，从真实系统保存框保存后全部字节相等。

与-PinRecovery组合时，仅新建自有配置启用贴图恢复并关闭敏感模式；热键、历史、启动项保持禁用，产品默认值不变。正常退出后校验快照哈希、尺寸、全像素；正常重启后核对实际HWND位置、尺寸和穿透关闭，再验证实际显示与原生保存。

恢复显示检查把自有贴图暂移到工作区角落，在另一自有进程暗蓝夹具上采样原图alpha=255、128、0的三个点。预期直接使用最后菜单设置50%，不信任快照里的透明度字段作为预期。像素最大通道误差1（预设容差3）；全透明点命中下层夹具，其他点命中贴图，前台保持夹具。采样前后核对命中窗口，只保存测试图像及数值。显示检查结束恢复原位置，菜单保存时暂移到原指针区域，保存后也恢复原位置。

-SimulateCrash再启动一个指定实例：验证恢复后通过真实菜单启用穿透，再移动自有窗口到(160,160)；等待真实周期快照提交，核对变换图的全像素及位置，然后终止该实例。正常入口重启显示异常退出提示，贴图恢复到(160,160)、160×256、50%透明度，穿透关闭；再次做桌面采样与实际保存，再正常退出。最终快照仍为(160,160)，避免探针临时移动污染恢复位置证据。

这覆盖提交完成后的进程终止，不宣称写入途中崩溃、断电、磁盘满或ACL失败。

## 实际命令

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~TransformedPinPreservesEveryAlphaAndColorByte --logger 'trx;LogFileName=pin-alpha-transform-first.trx' --results-directory artifacts/M8/pin-alpha-transform-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=pin-alpha-recovery-unit.trx' --results-directory artifacts/M8/pin-alpha-recovery-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PinManagementTests' --logger 'trx;LogFileName=pin-alpha-recovery-targeted.trx' --results-directory artifacts/M8/pin-alpha-recovery-trx
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-transformed-alpha-recovery-rc50 -PinOpacity -PinRecovery -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-transformed-alpha-rendered-rc50 -PinOpacity -PinRecovery -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-transformed-alpha-crash-rc50 -PinOpacity -PinRecovery -SimulateCrash -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-transformed-alpha-crash-final-rc50 -PinOpacity -PinRecovery -SimulateCrash -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-transformed-alpha-crash-ordered-rc50 -PinOpacity -PinRecovery -SimulateCrash -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc50-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-opaque-recovery-ordered-rc50 -PinRecovery -SimulateCrash -NoBuild
```

## 结果与保留的失败

- 新增八例首次全通过，2秒。单测192 PASS，6秒；贴图/管理/持久化定向172 PASS，1分7秒，无失败或跳过。日志`pin-alpha-transform-first.log`、`pin-alpha-recovery-unit.log`、`pin-alpha-recovery-targeted.log`及对应TRX保留。
- 最终构建`pin-alpha-recovery-ordered-build.log`：0警告/0错误，1.35秒。前三次增量构建亦为0警告/0错误，记录分别保留，不重复算作测试数。
- 初始正常恢复73项通过，增加实际恢复显示后76项通过；初始受控异常恢复101项通过。它们是逐步增强的同一流程，检查数不能相加。
- `normal-transformed-alpha-crash-final-rc50`失败保留：77个已完成检查为true，但等待PIN_PASS_THROUGH_MENU超时，helper34980 exit1；故障注入尚未发生，清理终止App39056为exit−1，不能称为预期故障或正常退出。配置仍正确归档，默认目录恢复不存在。
- 失败发生在先移动贴图、再发送右键消息的探针顺序。结合ADR-0063已记录的WPF原生鼠标路由前置条件，改成先在原指针区域打开菜单、再移动自有贴图。没有修改产品代码、移动鼠标、注入全局输入或放宽断言。
- 最终`normal-transformed-alpha-crash-ordered-rc50` **102项全通过**，helper39660 exit0，无超时，完成UTC12:08:57.7028374；指定故障App36644 exit−1且expectedCrash=true，另八个App均exit0。failure=null，归档成功，默认配置目录恢复不存在。
- 旋转镜像后、正常恢复后、故障恢复后的实际保存PNG均160×256、meanRgbError=0、byteExact=true。各阶段快照像素SHA256均为`CA043C3C7E726FDEFDC9E3143573FCC73C0FE87E0DE7BEF455D3F0469FF917E0`；周期快照和最终快照位置均(160,160)，Zoom=1、Opacity=0.5。

本轮未重跑全量套件；RC50产品基线的853 PASS+1 SKIP以及23进程/21组484项包验证仍属于[上一轮证据](M8-PinAlpha-2026-11-07.md)。固定包仍为`SnapFusion-0.8.0-rc.50-win-x64.zip`，SHA256 `5790C7679F9FBDC2A9287DCCADC5893AB791C7552DCF2F6B14B5F925ED261D7A`，未重打包。

## 剩余边界

没有宣称PIN-004/005完整验收：仍缺物理滚轮/拖动/键盘、真实托盘恢复、多显示器断开与混合DPI、Win10、系统休眠/断电、复杂多图长时交互。本轮只有一个变换后透明图的正常入口恢复；八种组合的全字节覆盖属于集成测试。下一步审计多贴图恢复的容量与失败路径，M8继续开放。RC47八小时负载独立运行，不记作RC50长测通过。

旧不透明恢复路径也已按最终菜单顺序回归：`normal-opaque-recovery-ordered-rc50`，helper42172 exit0、UTC12:09:43.1215178；41项全通过；八个正常App exit0、指定故障App12896 exit−1且expectedCrash=true，failure=null，自有配置归档且默认目录恢复不存在。

最终核验：334个本轮文档本地链接均存在，diff --check通过，RC50 ZIP哈希仍一致。RC47长测PID40448的启动时间和路径均匹配原记录，已运行11542.1168408秒、1131轮、189次worker，outcome=running、failure=null。仍未完成八小时，也不是RC50长测证据。
