# M8：截图冻结与替换确认时机 / RC9

2026-11-07，基于RC8 `877efec`。上一目标轮次为已提交且实包验证的进展；本轮继续CAP/EDT核心日用流程。M8仍在进行，不缩减完整日用替代目标。

## 行为变化

旧流程在采集/文件选择前确认放弃旧编辑。截图确认会激活窗口，可能干扰目标内容；取消选文件、读取坏图仍先被询问。等待期间编辑状态改变时，旧确认也无法保护新内容。

现在短截图先冻结并完成选择，再在新图即将替换当前编辑器时询问；选择/采集取消或失败直接保留当前内容。文件导入先成功读取再询问，拒绝保持当前编辑器。独立文件贴图仍不替换编辑器。长截图删除开始阶段的重复确认，保留最终应用结果前已有的确认。默认历史/存储策略不变，不自动保存被拒绝的新结果。

无第三方依赖、系统设置、网络行为、REA或商业软件逆向。实际采集默认仍是GDI；复用既有ICaptureProvider提供内部测试边界，UI没有伪数据模式。

## 追踪

| 需求 | 代码 | 证据 |
|---|---|---|
| CAP-002/006/007，T06 | `WorkbenchWindow.CaptureAsync` | `ReplacementFlowTests`取消/失败、冻结在确认前、等待期间新编辑；真实16×12自有窗口GDI像素 |
| EDT-002/003，T10 | `WorkbenchWindow.OpenImage` | 取消/坏文件不询问，选完文件后确认最新编辑，接受/拒绝，独立贴图不改编辑器 |
| 长截图退出/编辑 | `StartScrollCaptureAsync`及原`ScrollCaptureWindow`确认入口 | 与既有长截图窗口回归联合检查，真实浏览器场景仍待验 |
| 实际应用/发行 | `M4Probe.VerifyReplacementFlowAsync`、`Validate-Package.ps1` | 新增四项，RC9要求M4至少32项 |

决策见ADR-0025，11项新增测试不混计为完整FR通过。

## 命令与结果

项目根目录，SDK`.tools/dotnet/dotnet.exe`10.0.403；Win11 25H2 build26200.9457，单屏100%。只使用自有窗口/图片，GDI只读取自有窗口内16×12像素，不读用户剪贴板、不注入鼠标或全局按键。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~ReplacementFlowTests --logger 'trx;LogFileName=ReplacementFlow.trx' --results-directory artifacts/M8/replacement-flow-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~ReplacementFlowTests|FullyQualifiedName~ImageImportTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ScrollCaptureWindowTests' --logger 'trx;LogFileName=ReplacementFlow.trx' --results-directory artifacts/M8/replacement-flow-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/replacement-flow-apphost' -WindowStyle Hidden -Wait -PassThru
./scripts/Test.ps1 -NoBuild
```

提取内部测试入口但保留旧顺序时，**1 PASS/10 FAIL**，5秒（`artifacts/M8/replacement-flow-before`及同名日志）。真实自有GDI例期望绿色BGRA `[0,255,0,255]`，实际为确认回调改色后的红色`[0,0,255,255]`，明确证明确认发生在采集前。

调整顺序后联合定向 **47 PASS/0 FAIL/0 SKIP**，22秒，TRX/日志在`replacement-flow-fixed`。实际颜色恢复为原绿色；其他用例通过内部回调和受控采集提供者安排取消、错误和编辑变化，没有伪称点击系统对话框。真实本地PNG导入/坏文件读取/贴图窗口均由实际产品路径执行。

全量构建0警告0错误（`replacement-flow-build.log`）；实际应用M4 exit0、32项PASS（`replacement-flow-apphost/m4-probe.json`），含新增四项以及既有工作进程失败后核心可用检查。完整/实包结果单列。

## 人工验收步骤与限制

在专用会话保留一张未输出的标注图，再在自有测试窗口打开菜单，按截图热键：目标应先冻结，选区确认后才出现替换询问；拒绝后旧编辑保留。取消选区、取消文件选择、选择坏图应不询问结束编辑。选择有效新图后接受/拒绝分别替换/保留。长截图取消应保留旧编辑，完成后点击送入编辑器才询问；拒绝后应保留预览供重试。

真实菜单、物理热键/鼠标、原生对话框、混合DPI和Win10仍待验。新图被拒绝时不会保存，使用说明明确告知；需要保留两张图时先输出/贴出当前图再开始替换。

完整回归Unit165 PASS、Integration304 PASS/0 FAIL/1 SKIP，共 **469 PASS+1 SKIP**，集成2分9秒。日志/TRX在`artifacts/M8/replacement-flow-full`；唯一跳过仍是隔离剪贴板窗口站不可用，不计通过。新自有GDI冻结用例实际执行通过。

## RC9实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.9
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.9-win-x64.zip -OutputDirectory artifacts/M8/rc9-package-validation -IncludeM8 -IncludeLanguages
```

两条命令均exit0。ZIP **155,055,039 bytes**，SHA256 `C7097FA0B617EC909F17C56730812678E0F417BED36F816292C3EB7F3E4CB3F4`。日志为`artifacts/M8/rc9-publish.log`、`rc9-package-validation.log`，汇总为`rc9-package-validation/validation.json`。清除SDK查找环境并限制PATH后，实际解压程序十组功能检查 **158 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理分别17/11/21/32/10/11/5/17/15/19；39份许可证与源码哈希一致，观察到3个包内coreclr运行时。

另有30个热性能样本，采集至覆盖层呈现P95 **153.1666ms**（含80ms准备等待）；该片段不是全局热键到剪贴板完整口径。6秒短负载退出0、窗口释放通过，`eightHourEvidence=false`，不计入158功能项，也不冒充8小时。

07:33:12 +08:00独立原固定长测仍running，负载9695.86秒、944周期、158次worker、20贴图；PID38900及04:50:35启动时间匹配、进程响应。该运行树早于RC9，不代表RC9长稳。Win10、混合DPI、真实输入、专用剪贴板及干净系统验收仍待执行。M8继续进行。
