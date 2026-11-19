# M8：编辑器 Esc 路由与取消（RC26）

2026-11-07，基于RC25 `1b36b9b`，本轮开始工作树干净。环境为Windows11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。只使用生成图片、自有WPF窗口与程序化路由事件；未采集用户桌面/剪贴板、未注入系统输入。

## 完成与映射

基线03 Editing/键盘优先、EDT-001/002/004、APP-001 → `EditorView.cs`按下拉框、编辑操作、空闲工作台分层处理Esc，取消后回到选择工具；`EditorSurface.cs`移除重复抢占。已提交文档与撤销栈保留；空闲事件进入既有工作台命令，托盘未注册时不隐藏的保护不变。

`EditorEscapeTests.cs`新增14例；`EditorTransformsTests.cs`旧取消与裁剪回归保留。`Diagnostics/M4Probe.cs`新增4项真实应用检查，原44项保留；`Validate-Package.ps1`从RC26要求M4为48项。见[ADR-0041](../ADR/0041-editor-escape-routing.md)。无新增依赖、无REA/反编译/逆向、无内容上传。

## 真实命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~IdleEditorEscapeCanReachWorkbench|FullyQualifiedName~EscapeLeavesDrawingToolBeforeAllowingWorkbenchDismissal|FullyQualifiedName~OpenEditorDropdownOwnsEscapeBeforeObjectCancellation' --logger 'trx;LogFileName=escape-before.trx' --results-directory artifacts/M8/escape-before
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~Escape|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=escape-targeted.trx' --results-directory artifacts/M8/escape-targeted
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
```

- 修复前9 FAIL/0 PASS，`escape-before.log`及TRX保留；修复后同9例PASS，`escape-after.log`。扩充后的定向52 PASS、0 FAIL，15秒，`escape-targeted.log`及TRX。
- 新应用探针首轮构建4个内部可见性错误，`escape-build.log`保留；按现有探针反射访问方式修正，不扩大生产接口。最终构建exit0、0警告/0错误、2.43秒，`escape-build-retest.log`。
- 全量exit0：Unit192 PASS、Integration444 PASS+1 SKIP，共636 PASS、0 FAIL、1 SKIP，集成2分51秒；`escape-full.log`及`escape-full-trx/`。唯一SKIP仍为隔离窗口站剪贴板用例。真实App进程M4探针随全套测试连续两次通过48项，末次JSON保留到`escape-app/m4-probe.json`。
- 首次发布命令exit0但复核发现App项目版本仍为RC25；该目录/ZIP及日志已移到`artifacts/M8/rc26-version-mismatch/`保留，不作为RC26。修改项目Version后重新发布exit0，实际EXE ProductVersion为`0.8.0-rc.26+1b36b9b048a70fe55da100c3ff915b339e69a7db`；提交后缀为构建时HEAD，修改内容已编入包。版本元数据修改后未重复全套源码测试，实际包将执行完整包后验证。
- RC26实包17组261项功能检查通过，所有进程exit0；39许可哈希及3个包内运行时通过。详见下节。

## 待人工验证与下一步

在专用Windows会话打开无隐私测试图：选择箭头后按Esc，应回到选择/移动；选中已提交标注后按Esc只取消选择，再按Esc在托盘可用时隐藏。双击托盘恢复，标注应仍在且可撤销，尝试替换图片仍应提示。选中对象后展开线宽/字号/字体/缩放列表，Esc应只关闭列表并保留选择；输入无效颜色后Esc应恢复有效值，之后可输出。

还须验证物理Tab/Shift+Tab、中文IME候选窗Esc、托盘不可用/Explorer重启、Windows10、混合DPI、真实剪贴板、当前候选八小时长稳。本轮程序化事件不等于这些验收。固定M7 PID38900长测保持运行，不包含RC26修改；M8继续进行，下一步继续日用交互/故障恢复与设备门禁。


## RC26实包与持续门禁

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.26
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.26-win-x64.zip -OutputDirectory artifacts/M8/rc26-package-validation -IncludeM8 -IncludeLanguages
```

修正版本后的发布、实包验证均exit0。ZIP为155,241,866 bytes，SHA256 **D7A682DA0F5B2F5E11E608C74A97220946B4DA8C8B4976970DFC08D919952817**。日志`rc26-publish-retest.log`、`rc26-package-validation.log`及`rc26-package-validation/validation.json`保留。包内文档为打包时快照，最终结论以本仓库报告为准；首次版本错标包未覆盖或删除。

清空DOTNET_ROOT并限制PATH后，17组261项功能检查通过，包含M4的48项；另有性能、6.2405134秒短负载通过，后者eightHourEvidence=false。39许可哈希与源码一致，三个coreclr均来自实际解压目录。覆盖层30热样本P95=150.0188ms、采集P95=111.3898ms（含80ms准备等待），冷覆盖层221.9094ms；这不是全局热键至剪贴板端到端测量。

11:38:31固定M7长测仍running，负载24414.5652秒、2376轮、396次worker，尚未满八小时且不包含RC26。PID38900保持响应，未重启或替换。全部433个相对文档链接无缺失，`git diff --check`无错误；未修改依赖或锁文件。下一阶段继续M8高缩放工作区、物理输入/焦点及失败恢复验收；不以本轮通过关闭Win10、多屏、真实剪贴板和当前候选长稳门禁。
