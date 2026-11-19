# M8：贴图透明度合成、焦点与原生保存

基于`97c113d`，本轮开始时工作树干净。只扩展独立StartupProbe与显式脚本，不修改产品、版本、依赖或固定RC49包。实际环境：Windows 11，单屏2560×1440@100%。M8和PIN-003完整验收仍开放。

## 需求→代码→测试

PIN-003 → `src/SnapFusion.Pin.Windows/PinWindow.cs`的透明度菜单、SetOpacity、NOACTIVATE → `tests/SnapFusion.StartupProbe/PinOpacity.cs`。

PIN-001/EDT输出路径 → PinWindow.GetImage/保存菜单、WorkbenchWindow.SavePinnedImageAsync、ImageTransfer.SaveAsync → 同一探针真实保存框与PNG全像素回读。共用菜单和保存框方法从原有PinTopmost/FileOutput探针提取，其原有流程均复验。

## 实际流程与判定

`-PinOpacity`沿用ADR-0063的全新自有默认配置：敏感模式开启，历史/热键/贴图恢复/启动项关闭，候选App空参数启动。正常文件框导入生成的256×160不透明图，工作台创建贴图。自有独立进程夹具位于工作区右下角，背景RGB(0,0,139)，验证真实前台句柄及三个背景像素后，再把自有贴图移入该区域。

通过真实右键菜单依次设置100%、25%、50%、75%、恢复100%、再设置50%。每次在源图坐标(64,40)、(128,80)、(192,120)核对桌面合成RGB，预期值独立按`round(source * opacity + background * (1-opacity))`计算，预先容差每通道3。18个采样点全部通过；实际最大通道差依次为0、1、1、0、0、1。每次还核对菜单结束后真实前台仍为另一自有夹具。

菜单阶段临时把自有贴图移回原指针区域，再恢复采样位置；不移动鼠标、不注入全局键鼠。调用GetPixel前后均校验WindowFromPoint命中指定自有窗口，只保存这些数值与生成图，不保存桌面截图；DC同线程获取、释放。背景前置条件或窗口归属不成立即失败，不把被遮挡区域当作产品错误或跳过。

在50%显示透明度下，从贴图的“保存图片…”菜单打开真正的系统保存框。生成PNG解码后为256×160，全部BGRA字节与原图一致，平均RGB误差0；说明本轮源图的显示透明度不改写保存内容。原贴图HWND、原生置顶与NOACTIVATE位保持。保存对话框本身允许正常取得焦点，本轮焦点断言针对透明度菜单操作。

## 实际命令与结果

```powershell
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=pin-opacity-unit.trx' --results-directory artifacts/M8/pin-opacity-trx
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-pin-opacity-rc49 -PinOpacity -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-pin-opacity-final-rc49 -PinOpacity -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-pin-topmost-opacity-regression-rc49 -PinTopmost -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc49-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-output-opacity-regression-rc49 -FileOutput -NoBuild
```

- 首次构建0警告/0错误，9.06秒；最终构建0警告/0错误，1.45秒，日志`artifacts/M8/pin-opacity-{build,final-build}.log`。
- 单测192 PASS，0失败/跳过，6秒；`pin-opacity-unit.log`及`pin-opacity-trx/pin-opacity-unit.trx`。
- 首轮透明度流程32个唯一检查均通过；发现重复透明度阶段沿用同名字典键，随后改为独立阶段名，避免检查计数覆盖。原始结果保留，没有产品失败。
- 最终透明度流程36项全通过，helper34668 exit0，完成UTC11:40:32.4556828。
- 共用菜单回归32项全通过，helper35644 exit0；原生文件保存/锁文件失败恢复/裁剪旋转撤销重做回归52项全通过，helper34696 exit0。
- 三个最终流程各七个正常App进程，全部exit0；均无超时/failure，自有配置归档成功，默认配置目录恢复不存在。各目录的report.json、process.json、pin-opacity-samples.json和export-pin-half-opacity.json提供原始证据。以上检查有共同的正常启动基线，不应相加当作互不重复的需求验收数。

固定候选仍为`artifacts/packages/SnapFusion-0.8.0-rc.49-win-x64.zip`，SHA256 `F8F4A7240BA7D0E529FD7BA6359025C669132104068C3CE7E353EEA577C4ECEB`；没有重打包。RC47八小时进程继续运行，与RC49证据分开。

## 限制与后续

本轮未发现产品缺陷，补齐的是正常入口的实际显示与输出证据。并非物理滚轮/Ctrl键输入、连续打字、原图含alpha、缩放后透明度、HDR/色彩管理、Win10、混合DPI或其他真实应用矩阵验收。仍需在专用交互会话手工执行：向编辑器持续输入时调整贴图透明度、用Ctrl+滚轮验证增减及边界、确认输入不中断；在Win10与不同DPI显示器复测位置、透明度和保存。下一步优先检查原图自身含透明像素时的贴图显示及输出，继续保留长测进程。

公开API依据：[GetPixel](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/nf-wingdi-getpixel)、[GetDC](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getdc)。未使用REA、反编译或商业软件逆向。

最终核验：上述六个改动文档的323个本地链接全部存在，git diff --check通过，RC49 ZIP哈希仍一致。RC47长测PID40448的启动时间与路径均匹配原记录，已运行9728.5097082秒、953轮、159次worker，outcome=running、failure=null；尚非八小时完成证据。
