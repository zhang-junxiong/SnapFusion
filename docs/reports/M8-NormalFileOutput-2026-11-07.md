# M8：正常入口原生保存、取消与覆盖

基于`a5e9ef2`，开始时工作树干净。仅扩展独立StartupProbe和显式脚本；固定RC47候选包、产品源码、版本和依赖不变。Windows 11单屏2560×1440@100%，以UI Automation及自有窗口消息操作，不宣称物理鼠标/键盘或Win10验证。

## 需求→代码→测试

EDT-003、APP-002 → WorkbenchWindow.SaveAsync/SaveImageAsync、ImageTransfer.SaveAsync及正常退出 → `tests/SnapFusion.StartupProbe/FileOutput.cs`，由`scripts/Test-NormalStartup.ps1 -FileOutput`显式运行。PIN-001只伴随核对原有贴图存活，本轮未验证贴图右键保存。

沿用ADR-0063：只在正常配置目录和互斥体都不存在时运行未修改包的空参数入口。创建全新带所有权标记的配置，关闭历史/热键/贴图恢复/自动启动，启用敏感模式；图片和目标文件均由探针在专用目录生成。没有改动用户文件或剪贴板。

1. 原生打开框导入确定性256×160图，经界面贴出一张真实贴图。
2. 点击工作台“保存… Ctrl+S”，在真实保存框输入专用输出路径，点击取消。目标不存在，编辑器仍可输出、贴图仍存在。
3. 再次保存PNG，实际解码确认为PNG、256×160，每个BGRA像素与源图一致。
4. 将本轮自己创建的PNG替换为固定哨兵字节。再次保存到同一路径，实际覆盖提示选择“否”，核对哨兵逐字节保留，再取消保存框。
5. 重试并在覆盖提示选择“是”，核对目标成为合法PNG，尺寸和全部像素与源图相同。
6. 保存`.jpg`，实际解码确认为JPEG、256×160；与源图比较RGB平均绝对误差6.447233（测试预设上限15）。有损JPEG并非字节相同，报告不把它等同PNG。
7. 贴图仍存活，界面正常退出并重新启动/退出，配置字节不变，默认目录恢复不存在。

## 实际命令与结果

```powershell
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc47-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-overwrite-rc47 -FileOutput
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=normal-file-unit.trx' --results-directory artifacts/M8/normal-file-unit-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~AsyncOutputTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=normal-file-targeted.trx' --results-directory artifacts/M8/normal-file-targeted-trx
```

最终`artifacts/M8/normal-file-overwrite-rc47/report.json`：29项全true、failure=null、archived=true、defaultProfileAbsentAfter=true；七个App进程均exit0。helper PID16132 exit0、无超时，2026-11-07T10:34:45Z完成，见`process.json`。生成源图、实际输出、各阶段解码误差和检查记录均保存在此目录。

完整解决方案构建0警告/0错误、4.67秒；单测192 PASS、5秒，均exit0。日志为`normal-file-solution-build.log`与`normal-file-unit.log`，单测有对应TRX。定向输出/退出回归154 PASS、控制台报告1分钟，exit0，见`normal-file-targeted.log`及对应TRX。没有重新打包或宣称重新运行全量集成。

## 失败记录与探针修正

- `normal-file-output-rc47`通过八项启动/导入/贴图检查，随后SAVE_FILE_NAME失败；`normal-file-output-ready-rc47`等待控件后仍SAVE_FILE_NAME_READY超时，不能把首轮错误归因为已证实的时序问题。
- 诊断版首次构建`normal-file-output-controls-rc47.log`有CS1503括号错误，未启动App。修正后的`normal-file-output-controls-fixed-rc47`仍超时，但控件证据显示：保存框文件名编辑控件ID为1001，打开框先前使用1148；探针对两个框控件ID相同的假设错误。
- 接受已观察到的1001/1148后，`normal-file-output-identified-rc47`25项通过；追加覆盖取消/确认形成最终29项。三个失败运行均成功留存自有配置，原默认目录不存在。没有将失败证据覆盖为成功。
- 保存按钮改为向已核对PID的控件PostMessage(BM_CLICK)，避免同步调用停在覆盖提示的嵌套消息循环而无法操作提示。确认按钮仅在自有进程窗口查找并Invoke。诊断只保存控件类型/ID/布尔标签匹配，不保存系统文件列表名称或内容。

## 仍待验收

本轮源图未经编辑；不覆盖复杂标注/文字输入法后保存、贴图菜单保存、系统磁盘满/权限拒绝、断电及其他程序粘贴。后续在正常入口补编辑后输出及原生保存失败反馈。现有服务层文件锁/输出取消测试继续按原范围计数。完整EDT-003与M8均未验收完成。

北京时间18:35:57核对长测PID40448路径和启动UTC刻度一致，5725.96秒、560轮/94次worker，running且failure=null。RC47 ZIP SHA256仍为`336BF1DF66A3524C840AEC98A2F0520C0BF9A3ACB241C9CE2DEF58066BDBFC1B`；八小时未完成，不能宣称通过。测试与构建并行影响系统负载。
