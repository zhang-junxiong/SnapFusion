# M8：编辑器旋转后的键盘缩放 / RC8

2026-11-07，基于RC7提交`2a53dfc`。前一轮为真实进展：修复、全量测试和RC7实包已提交。本轮继续EDT-002/004的实际编辑交互；M8未完成。

## 缺陷与修复

普通方向键已经将显示方向逆变换到原图坐标；Shift+方向键却直接改原图宽高。旋转90°/180°/270°后，缩放角点移动方向与键盘方向不一致。原键处理也未阻止`pendingCommit`状态下修改已提交对象。

`EditorSurface`提取原键操作至内部`NudgeSelection`，实际PreviewKeyDown调用同一路径；先保持旧计算复现，再把缩放增量改为已有逆变换结果，并阻止未完成手势。保留数据坐标、鼠标角点、边界限制、文本适配和撤销结构。提示与手册使用“选框小方块”，不把旋转后的角点一律称为屏幕右下角。没有新增依赖、网络行为或商业软件逆向。

## 需求→代码→证据

| 需求 | 代码 | 测试 |
|---|---|---|
| EDT-002移动/缩放/撤销 | `EditorSurface.NudgeSelection`、`OnPreviewKeyDown` | `EditorKeyboardGeometryTests`四方向、四旋转、两种编辑缩放、裁剪/边框/留白下角点/锚点与像素撤销重做 |
| EDT-004旋转后编辑 | `ImagePresentation.SourceToOutput`（复用未修改） | 同上，与既有`EditorTransformsTests`联合回归 |
| 失败不丢未提交内容 | `gesture`与`pendingCommit`保护 | 两种状态的对象不变；四角度边界不增加撤销步骤 |
| 应用和发行 | `M4Probe.VerifyKeyboardGeometry`、`Validate-Package.ps1` | 四角度实际应用角点/撤销/重做，RC8要求M4至少28项 |

ADR-0024记录原图角点与显示方向的规则。26个新增测试中，16个参数场景各检查四个方向；不能把这些循环另计为单测数量。

## 真实命令与结果

项目根目录，SDK`.tools/dotnet/dotnet.exe`10.0.403；本机Win11 25H2 build26200.9457，单屏100%。只使用自有图像和窗口，不移动系统鼠标、不注入全局按键、不访问用户剪贴板。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~EditorKeyboardGeometryTests --logger 'trx;LogFileName=KeyboardGeometry.trx' --results-directory artifacts/M8/editor-keyboard-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~EditorKeyboardGeometryTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=KeyboardGeometry.trx' --results-directory artifacts/M8/editor-keyboard-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/editor-keyboard-apphost' -WindowStyle Hidden -Wait -PassThru
./scripts/Test.ps1 -NoBuild
```

旧计算**15 PASS/7 FAIL**（22项，4秒）：六项旋转缩放失败（3角度×2比例），一项未提交状态仍可改对象。修复后加入四个实际WPF窗口路由检查，与既有编辑变换联合 **61 PASS/0 FAIL/0 SKIP**，12秒；日志/TRX分别为`artifacts/M8/editor-keyboard-before`、`editor-keyboard-fixed`及同名`.log`。普通方向键使用自有路由事件；Shift状态通过同一内部键处理函数明确传入，不更改系统键状态。真实窗口若检测到用户正按修饰键会跳过路由测试，本次四项均实际通过。

全量构建0警告0错误（`editor-keyboard-build.log`）。实际App M4 exit0、28项全PASS（`editor-keyboard-apphost/m4-probe.json`），含4项新方向检查和既有工作进程故障后截图/贴图正常检查。全量测试和实包结果另列，不用定向结果代替。

## 待验与操作步骤

用自有图片添加矩形、箭头、画笔和文字，旋转0/90/180/270度，重新选中对象；按方向键检查整对象移动方向，Shift+方向键检查小方块按可见方向移动，对角固定。测试50%/200%编辑器比例、裁剪与留白，再撤销/重做并导出。文本自动适配可能限制尺寸，不应裁掉文字。真实Shift按键、鼠标拖动、混合DPI与屏幕阅读器仍待专用环境验收。

完整回归Unit165 PASS、Integration293 PASS/0 FAIL/1 SKIP，共 **458 PASS+1 SKIP**，集成1分59秒，证据`artifacts/M8/editor-keyboard-full`两份TRX与`tests.log`。唯一跳过仍是隔离剪贴板窗口站不可用；4项实际窗口路由检查没有跳过。未修改贴图资源测试阈值。

## RC8实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.8
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.8-win-x64.zip -OutputDirectory artifacts/M8/rc8-package-validation -IncludeM8 -IncludeLanguages
```

均exit0。ZIP **155,046,734 bytes**，SHA256 **`8ECBF87962A641EEFB09C0BDF2D382221CC429E306BD5DDE1389AE24A4E89583`**；日志`artifacts/M8/rc8-publish.log`、`rc8-package-validation.log`，结构化结果`rc8-package-validation/validation.json`。旧ZIP和失败证据未覆盖。

清除SDK环境变量、限定Windows PATH后，实际包十组功能探针 **154 PASS**：M7/M6/M5/M4/M3/基础/单实例/语言/贴图交互/管理分别17/11/21/28/10/11/5/17/15/19；基础另1项SEPARATE_PROBE不计通过。39份第三方许可文件哈希一致，主进程/worker/recorder均实际使用各自包内coreclr，共3套运行时。RC8验证脚本要求M4至少28项，不能用旧包少量检查代替新功能检查。

30热样本采集至覆盖层呈现P95 **146.8402ms**，包含80ms准备等待，不是全局热键至剪贴板完整耗时；6秒负载passed、窗口释放且`eightHourEvidence=false`。本次未增加依赖。

07:17:47 +08:00原固定长测负载8770.97秒、854周期、143次worker，20张贴图，仍running。PID38900、启动04:50:35、Responding=true已核对。没有重启或覆盖原测试；约两小时二十六分钟不算8小时，也不是RC8长稳。

包内文档为打包时快照，包后结果以仓库报告为准。M8仍未完成，物理输入/设备矩阵与最终稳定性验收继续保留。
