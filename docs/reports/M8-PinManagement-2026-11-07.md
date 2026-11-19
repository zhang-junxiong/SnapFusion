# M8：贴图分组、锁定与布局预设 / RC6

日期：2026-11-07。基于RC5提交`aff8048`，当前里程碑M8继续进行。关联PIN-006（P2）、PIN-005、ADR-0022。未使用REA、反编译、商业软件逆向；无新增第三方依赖。

## 可运行切片

工作台“贴图管理…”打开真实WPF管理窗口，缩略图来自当前贴图；多选后可设置/清除分组、锁定/解锁、显示/隐藏、确认后批量关闭。分组筛选支持键盘多选；状态定时读取仅在管理窗口可见时进行，关闭停止计时并释放图像引用。截图、长截图选区、录制选区时随工作台隐藏和恢复管理窗口。

锁定在PinWindow阻止拖动、普通滚轮缩放、移动API及旋转/镜像/原始尺寸；Ctrl滚轮透明度、复制/保存、显隐、关闭和穿透恢复仍可用。布局预设是明确的重新排布操作，可调整锁定贴图。预设按创建顺序对应所选项，先检查数量和整个显示面积预算，再先缩小后放大；运行时失败尝试回滚。图片、分组和穿透状态不变。

预设存储最多20组/50槽位、128KiB、名称48字符，不含图像/来源/OCR/剪贴板内容；原子替换、坏文件或新版本拒绝覆盖。仅明确保存时写入。已有主动启用的贴图会话快照新增分组/锁定，schema2读取兼容schema1；默认快照仍关闭。降级边界已写入用户手册。

## 需求→代码→测试

| 需求 | 实现 | 实际证据 |
|---|---|---|
| PIN-006分组/批量操作 | `PinManager.Resolve/AssignGroup/CloseSelected`、`PinManagementWindow` | `PinManagementTests.BatchResolvesAllIdsBeforeChangingOnlyTheSelection`；应用窗口多选/筛选/取消关闭/仅关闭所选 |
| PIN-006锁定 | `PinWindow.SetLocked/EnsureUnlocked`、右键菜单 | `LockProtectsGeometryButAllowsRecoveryOpacityVisibilityAndClose`；窗口锁定/隐藏/显示/解锁 |
| PIN-006布局 | `PinLayout.cs`、`PinManager.ApplyLayout`、`PinLayoutStore` | 创建顺序往返、不改图像/分组/穿透、预算交换、超限不改状态、离屏可达、保存/覆盖取消/重开/删除/坏文件 |
| PIN-005兼容 | `PinSessionService` | `SessionReadsLegacyAndCurrentMetadata`两种schema真实保存/加载/恢复 |

## 真实命令与证据

以下在项目根目录执行，`dotnet`均为仓库`.tools/dotnet/dotnet.exe`，SDK10.0.403。当前Win11 25H2 build26200.9457、100%单屏；本节属于自动化自有窗口/合成图检查，不是物理键鼠、Win10或混合DPI手工验收。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~PinManagementTests --logger 'trx;LogFileName=pin-management.trx' --results-directory artifacts/M8/pin-management-targeted-fixed
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--pin-management-poc','artifacts/M8/pin-management-ui' -WindowStyle Hidden -Wait -PassThru
./scripts/Test.ps1 -NoBuild
```

底层和UI构建0警告0错误，分别见`artifacts/M8/pin-management-core-build.log`、`pin-management-ui-build.log`。第一次定向编译因xUnit2012断言风格报错，没有执行测试；改用Assert.Contains，复测**15 PASS/0 FAIL/0 SKIP**、2秒，TRX在`pin-management-targeted-fixed`。独立探针第一次编译因多余括号失败（`pin-management-probe-build.log`），修正后构建0警告0错误（`pin-management-probe-build-fixed.log`）。这些失败日志保留。

实际App探针exit0、**19项PASS**，报告`pin-management-ui/report.json`；实际渲染`management-minimum.png`已查看，800×560窗口下列表、分组、操作按钮、布局说明和状态均可见，无遮挡。通过真实按钮路由事件、所选项及持久化数据验证，不发送全局鼠标键盘输入，不使用系统剪贴板；确认框使用注入的决定，不伪称点击了系统消息框。`PinManagementProbeTests`把该独立App探针纳入回归。

## 待验边界

物理Ctrl/Shift多选、滚轮/拖动、右键与系统确认框、屏幕阅读器、高对比度和混合DPI仍需人工验证。测试步骤：创建三张自己的图片，按Ctrl多选其中两张→分组筛选→锁定后尝试拖动/滚轮/旋转→解锁；保存布局→调整后应用→确认数量不符保持原布局→取消批量关闭再确认关闭；开启恢复后重启，确认分组/锁定/显隐恢复。用双屏移动并断开原屏再应用布局，确认窗口可达。使用自己备份的测试配置，不替换日常数据。

原固定8小时运行基于更早版本，继续保留进程与证据；不能算RC6长时稳定性。M8总体门禁和完整FR状态不因该P2切片通过而完成。

## 完整回归

最终全量构建0警告0错误；Unit **165 PASS**，Integration **246 PASS/0 FAIL/1 SKIP**，合计 **411 PASS+1 SKIP**，集成1分59秒。日志/TRX保留在`artifacts/M8/pin-management-full`，构建日志`pin-management-full-build.log`。唯一跳过仍是无法创建隔离窗口站的剪贴板检查，不计为通过。既有贴图资源阈值未改。源码版本随后仅从RC5改为RC6版本标识，发行重建并单独验证。

## RC6实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.6
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.6-win-x64.zip -OutputDirectory artifacts/M8/rc6-package-validation -IncludeM8 -IncludeLanguages
```

均exit0。ZIP **155,030,489 bytes**，SHA256 **`560BE1DF38029FB852E88A62AE1EDD6463F00A7CC05B47451E93909B3A533D5C`**。发布与验证日志为`artifacts/M8/rc6-publish.log`、`rc6-package-validation.log`；结构化结果`rc6-package-validation/validation.json`。此前候选包和本次原始证据未覆盖。

清除SDK环境变量并限定Windows PATH后，实际包十组功能探针**145 PASS**：M7/M6/M5/M4/M3/基础/单实例/语言/贴图交互/贴图管理分别17/11/21/19/10/11/5/17/15/19；基础另1项SEPARATE_PROBE不计PASS。39份第三方许可文件与源哈希一致，实际观测主进程/worker/recorder三套包内coreclr。没有新增第三方依赖。

30个热样本采集至覆盖层呈现P95 **162.2436ms**，包含80ms准备等待；不代表全局热键至剪贴板完整耗时。6秒短负载passed且窗口释放，`eightHourEvidence=false`。

实包`pin-management/management-minimum.png`已重新查看。第一次图片工具呈现大部分黑色，随后原文件像素读取正常；又运行同一解压包的`--pin-management-poc artifacts/M8/rc6-pin-management-visual-recheck`，exit0、19项PASS。源码、实包、复测三张PNG的SHA256完全相同：`A018F47F033D46119F4742EF4BD8E28E982DE2E15631CA98A6B49EB97B10FF67`。重新读取原始实包图可见完整控件，与源码图一致；据此排除文件内容差异，不将预览异常当作产品缺陷。未修改程序或重写候选ZIP。

06:52:25 +08:00原长测负载7249.28秒、706周期、118次worker，20张贴图，仍running；PID38900、原启动时间和Responding已核对。约两小时不计8小时，不代表RC6长稳。包内文档为打包时快照，包后结论以仓库本报告为准。
