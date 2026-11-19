# 基础截图与 GUI 精修：实施、自验与交付记录

2026-11-19。执行者：原 Codex；依用户要求，本轮没有使用其他 Agent。**状态：核心整改与候选包交付完成；系统输入等剩余项保持待验，不将全部 AT 项或全项目标记为验收完成。**

可运行包：[SnapFusion 1.0.1-ux.2 Windows x64](../../artifacts/packages/SnapFusion-1.0.1-ux.2-win-x64.zip)，完整解压后运行 `SnapFusion.exe`。这是基础体验精修候选，不覆盖原 1.0。最终结果见[固定包验证](../../artifacts/packages/SnapFusion-1.0.1-ux.2-win-x64.validation.md)。

需求依据仍是 docs/00–12 与用户本轮明确的基础体验诉求。审查依据：[问题与图文方案](UX-Acceptance-and-Polish-2026-11-19.md)，决策：[ADR-0088](../ADR/0088-quick-edit-gesture-preview-and-input-boundary.md)。本文记录实际代码与实际执行，不把方案图当产品截图。

## 1. 本次改变

- 拖选松手即可标注的既有区域截图链路继续保留；当前/全部/指定屏幕的用户按钮现在也直接进入快捷编辑。
- 椭圆、箭头、矩形、画笔按真实几何、颜色、粗细跟手显示。移动时对象实体跟随，四角支持缩放；手势松手一次提交，Esc 恢复原对象，撤销/重做可用。
- 马赛克绘制中先用不透明草稿遮挡；移动遮挡时保留旧保护，最终预览沿用异步版本校验，避免原始内容短暂暴露。
- 快捷工具栏主命令一行、属性一行，最左侧拖柄可移动；说明移至 tooltip，错误与输出等待仍显式可见。高级编辑仍保留一个层叠图标直接入口，没有为一个动作增加“更多”菜单。
- 选区旁短间隙与工具栏边角受到输入保护。工具栏拖远时不占用大片桌面，其他桌面区域依旧可操作；没有整屏遮罩或额外保护 HWND。
- 完整编辑器工具区从两列 184 DIP 改为单列 56 DIP；右侧 220 DIP 属性区按需显示。裁剪、旋转、背景在“图像调整”里。
- 设置首屏优先常用选区辅助，窗口边缘与配置维护折叠。热键冲突独立持续显示，普通操作状态不再吞掉它，提供直接修改入口。

## 2. 实际界面

下图来自本机运行改后的 WPF 应用、GDI 读取自有生成场景。亮紫色是探针的**下层窗口标记色**，不是产品配色；图片中没有用户屏幕内容。原图直接复制，未绘制假 UI、未加工像素。

### 快捷标注

![实际快捷标注：一行工具与一行属性](assets/UX-Polish-2026-11-19/quick-light.png)

上图的常用标注、撤销/重做、贴图、复制、保存和退出均可直接操作。六点拖柄用于避让。常态宽度 736 DIP，比原 760 DIP 略窄，主要收益来自移除说明常驻行；窄屏仍允许换行与滚动，不以截断按钮换取紧凑。

![实际深色主题：原位文字与上下文属性](assets/UX-Polish-2026-11-19/quick-text-dark.png)

此图文字由自有 HWND 的 `WM_CHAR` 输入，不是本轮系统中文 IME 候选测试。

### 完整编辑器与设置

![实际完整编辑器：窄工具栏与较大画布](assets/UX-Polish-2026-11-19/editor-light.png)

常态布局测试覆盖 840×600、1120×820、1280×720。画布占内容区高度分别要求至少 60%、70%、60%，三例通过；展开选项时仍有滚动与可达性回归，不把展开状态也宣称为这些比例。

![实际设置：常用在前，高级折叠](assets/UX-Polish-2026-11-19/settings-light.png)

对照原版：[原快捷工具栏](assets/UX-Review-2026-11-19/current-quick-ready.png)、[原编辑器](assets/UX-Review-2026-11-19/current-editor.png)、[原设置](assets/UX-Review-2026-11-19/current-settings.png)。这些历史截图仅作对照。

## 3. 环境与工作树

- 工作目录：`D:\AI_Project\SnaFusion\SnapFusion_V3`。每次修改前检查 Git，均为 `fatal: not a git repository`；不存在可引用的 HEAD，未创建假仓库，未 push/merge。
- 当前 Windows 11 专业版，10.0.26200 x64；本轮 GUI 探针记录 96 DPI。此环境与 11 月 12 日历史验收的显示配置不同，不相互替代。
- SDK 使用项目 `.tools/dotnet`（10.0.403），离线现有依赖，无新增/升级第三方库，无 REA 或商业软件逆向。
- 首次改动前保存 414 个 src/tests 源文件副本和 SHA256：`artifacts/ux-polish/20261119-01/baseline/`、`source-baseline.json`。未覆盖固定 `SnapFusion-1.0.0-win-x64.zip`。
- 证据总目录：[本轮运行记录](../../artifacts/ux-polish/20261119-01/)。报告图片哈希见[manifest](assets/UX-Polish-2026-11-19/manifest.json)。

## 4. 问题 → 需求 → 代码 → 测试

| 问题 / 原需求 | 实现位置 | 可复核验证 | 当前边界 |
|---|---|---|---|
| RUX-01；EDT-001/002 | QuickEditWindow.BuildGesture / GestureSurface；AnnotationRenderer.DrawGesture | InlineGesturePolishTests：4 种草稿实际 WPF 像素、最终像素比对、蓝色与粗细；马赛克不透明中间帧 | 自动消息输入，非人工物理鼠标 |
| RUX-02；EDT-002 | HitResizeCorner / ContinueMove / EndMove | 四角逐例、文档提交前不变、松手一次撤销、Esc；移动前后像素位置 | 沿用文字 FitText 与归一化路径约束 |
| RUX-03；APP-001、EDT-002 | toolbarGrip / toolbarPosition / Place / ToolbarButton | 原生 Thumb 拖动；选择与文档不变；26 图 + 命令同行断言 | 跨屏混合 DPI 待验 |
| RUX-04；CAP-002、APP-002 | InputBridgeBounds / UpdateWindowRegion | InlineNativeSurfaceTests：Win32 WindowFromPoint、精确屏幕像素、外区仍属于下层 | 只保护 ≤16 DIP 相邻桥接与工具栏边界；自有下层按钮系统点击计数尚需补证 |
| RUX-05；CAP-002/003/007/008 | CaptureOverlayWindow 按模式提示；WorkbenchWindow.CaptureAsync | WorkbenchScreenQuickEditTests：3 个按钮真实路由、取消保留旧文档；既有区域交接 | 取色/录制/长截图保持原流程 |
| RUX-06；CAP-006、EDT-003/005、PIN-001 | 输出 tooltip、R、现有范围/输出服务 | 新增 R 输入测试；原范围扩展、保存失败、文字/属性键盘回归 | 保留高级编辑直接入口，不实现多余一级菜单 |
| RUX-07；EDT-001/004、APP-001 | EditorView 工具轨、属性区、图像调整 | WorkbenchLayoutTests 3 尺寸比例；辅助操作可见；旋转撤销重做 | 展开抽屉状态不保证常态比例 |
| RUX-08；APP-001、CAP-004/005 | SettingsView 分组、维护折叠、错误展开 | WindowShadowSettingsTests 逐边非法值/保存/重置；设置相关回归与实际图 | 草稿和文件格式未改 |
| RUX-09；CAP-001、APP-001 | UpdateHotkeyWarning / hotkeyBanner | 外部自有进程占用、成功状态不吞警告、释放后重注册消失 | 未抢占其他程序热键 |
| RUX-10；AT-01–15 | 新手势测试、屏幕入口测试、探针补强 | 原生消息、RenderTargetBitmap、GDI 实际呈现分别记录 | 完整手工 IME/剪贴板/物理操作本轮未重做，不能全部关闭 |

## 5. 已执行命令与结果

所有命令在项目根执行，环境为：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$env:DOTNET_CLI_HOME=(Resolve-Path .tools/dotnet-home).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:VSTEST_TELEMETRY_OPTEDIN='0'
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/ux-polish/20261119-01/unit
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~InlineCaptureEditingTests|FullyQualifiedName~ScreenCaptureButtonsEnterQuickEditing' --logger 'trx;LogFileName=q2-r2.trx' --results-directory artifacts/ux-polish/20261119-01/q2-r2
& scripts/Test-PackageUx.ps1 -Executable src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -OutputRoot artifacts/ux-polish/20261119-01/ux-r3
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=full.trx' --results-directory artifacts/ux-polish/20261119-01/full
```

| 执行 / 证据目录 | 实际结果 |
|---|---|
| Q1 构建 | exit 0；0 warning / 0 error |
| Q1 首轮新手势 `q1` | 9 PASS / 1 FAIL；像素采样落在青色选择框上，失败证据保留 |
| Q1 修正采样后的相关集成 `q1-r2` | exit 0；61 PASS / 0 FAIL / 0 SKIP |
| Q2 构建过程 | readonly PixelRect X/Y 两个编译错误已修；另一次误用 `.sln` 命令失败，改用实际 `.slnx` 后 0/0 |
| Q2 新测试首次编译 | 测试引用不存在的 CurrentTool，已改为可观察状态；未作为通过 |
| Q2 `q2-r2` | exit 1；64 PASS / 1 FAIL / 0 SKIP；SetCursorPos 返回 false；单独原样复验 `q2-native-recheck` 1 PASS。未证明偶发失败根因 |
| Q3 构建 | exit 0；0 warning / 0 error |
| Q3 相关回归 `q3` | 203 PASS / 2 FAIL；两项仍按旧折叠区查找，已改为点击新的“图像调整”入口 |
| Q3 修正及警告/设置补验 `q3-r2` | exit 0；4 PASS / 0 FAIL；画布比例 `q3-ratio` 3 PASS |
| 单元 `unit` | exit 0；303 PASS / 0 FAIL / 0 SKIP |
| 实际应用 GUI 首轮 `ux-r1` | exit 1；细线图标 1.5 像素内含前置条件不成立；见 ADR-0088，未取消屏幕精确匹配 |
| GUI 第二轮 `ux-r2` | 26 图/99 检查通过，P95=47.9002ms；目视发现关闭按钮换行，继续修复，不以断言通过代替视觉质量 |
| GUI 第三轮 `ux-r3` | exit 0；26 图/117 检查通过，36 样本（30 热测）P50=41.0052ms、P95=53.6946ms；关闭按钮同行、属性完整 |
| 完整集成 `full` | exit 1；1128 PASS / 3 FAIL / 26 SKIP / 1157，8分26秒；3 FAIL 均为录制光标测试，详见下文 |
| 光标失败定向补验 `cursor-recheck` | exit 0；6 PASS / 0 FAIL / 0 SKIP；仅修正两项测试的缩放热点取整，录制产品代码未变；不拼接成单轮全绿 |
| 最终源码构建 `final-build.log` | exit 0；0 warning / 0 error，6.40 秒 |
| 首个候选 `1.0.1-ux.1` | 打包成功；实际 ZIP 验证在 `--remediation-features` 失败：诊断未先展开新的配置维护入口。保留此包及负结果，不作为最终推荐包 |
| 诊断入口补验 `diagnostic-r2` | 更新维护分类/折叠区和“图像调整”的操作路径；remediation 20 检查、workbench-layout 37 检查全部通过。未减少检查数或跳过隐藏控件；下一候选使用 ux.2 |
| 最终候选 `1.0.1-ux.2` | publish exit 0；实际 ZIP 解压验证 exit 0；26 组/813 检查通过；39 许可证文件一致，确认三个包内运行时；截图按钮首屏热 P95=81.0938ms |
| 包系统指针 GUI `package-ux-r2` / `r3` | 两轮 exit 1，均在 `Light:settings` 因 SetCursorPos 返回 false 中止，尚未进入快捷窗口；不计通过。未修改旧 1.0 的 `baseline-ux-control` 同阶段、同 API 失败；与已通过的源码 GUI 26 图/117 检查严格区分 |

输入证据分层：新手势与按钮测试主要使用自有 HWND 消息及线程键状态；GUI 探针实际运行 Application 主题，GDI 读取自有窗口，并在自有窗口内受约束移动系统指针；静态模型/输出回调不等于实际剪贴板可粘贴。没有声称人工物理键鼠测试。

## 6. 自验节点与剩余验证

A 已完成核心代码复核、过程帧与原生命中验证后，确定短间隙/圆角保护范围，继续 Q3。发现工具栏换行后已修并加断言。B 完成源码和实际 ZIP 自检、负结果归档；**作为本机 UX 候选交付，系统输入与其他环境验收未关闭**。没有等待另一个 Agent 或把无回复当放行。

最终 ZIP：158,269,698 字节，SHA256 `9903C34C9F566586C1B5FDEF8A719814F0760781BF7DB4CB177704C97534028D`。最终 416 个 src/tests 文件哈希逐项校验，18 个新增或改动文件；`source-final.json`、`source-changes.json`、`source-changes.diff` 可追溯。完整回归后只修正两个光标测试夹具和两个诊断入口，截图/编辑产品实现未再变动。Publish 自动加入的空 RID 锁文件节已恢复基线，没有依赖版本变更。

最后系统输入失败中，异常提示“操作成功完成”是 Win32 last-error 为 0 的文本，**不是操作成功**。原始返回值为 false；旧包对照同样失败，支持当前桌面输入环境受限的判断，但具体 Windows 原因未证明。未提高权限、未修改系统输入安全设置、未把指针调用换成弱断言。包的快捷交接 P95 因此仍待复验，不能用源码 53.6946ms 冒充包的测量值。实际包工作台/设置等布局探针和截图首屏探针已通过。

实际包命令：

```powershell
& scripts/Publish.ps1 -Version '1.0.1-ux.2'
& scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-1.0.1-ux.2-win-x64.zip -OutputDirectory artifacts/ux-polish/20261119-01/package-validation-r2 -IncludeM8 -IncludeLanguages
& scripts/Test-PackageUx.ps1 -Executable artifacts/ux-polish/20261119-01/package-validation-r2/package/SnapFusion.exe -OutputRoot artifacts/ux-polish/20261119-01/package-ux-r3
# 上一条为保留的失败复验；输入环境可用时选新的证据目录重跑。
```

完整回归的负结果与复验：

- `AnimatedCursorSnapshotsPreserveGeometryAndOutliveTheirSource(true)` 与 `WindowCursorCompositionMatchesNativeAnimationGeometry(true,false)`：旧夹具以整数除法计算热点。独立原生参考图显示 24px →32px 后热点 2→3，旧期望为 2；WGC 参考帧实际 Left=157、旧 expectedLeft=158，因此错拒整个动画相位。参考证据保存于 `cursor-r1-native/geometry.json`。夹具改用最近整数、正半数向上；保留两相覆盖、稳定帧数和零容差像素比较。官方文档说明 [LoadImage 默认系统尺寸](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-loadimagew) 与 [MulDiv 最近整数规则](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-muldiv)；这里“原生热点采用同等取整”的判断来自本机像素证据，并非声称文档公开了 LoadImage 的内部实现。两测试修正后相关 5 例通过。
- `WindowCursorCompositionDoesNotVerifyAnInvisibleSameColorPointer`：完整回归未在 2 秒内完成期望条件；**未改产品、未改测试、未增加等待**，原样定向复验通过。偶发/时序根因尚未证明，保留为观察项。
- 26 个 SKIP 不计通过；完整列表与失败输出见 `full-summary.json`。其中 GUI/延迟 opt-in 包装已独立运行 CLI；原生光标诊断、隔离剪贴板和其他 opt-in 项不能因此一并视作通过。

补验命令：

```powershell
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~AnimatedCursorSnapshotsPreserveGeometryAndOutliveTheirSource|FullyQualifiedName~WindowCursorCompositionMatchesNativeAnimationGeometry|FullyQualifiedName~WindowCursorCompositionDoesNotVerifyAnInvisibleSameColorPointer' --logger 'trx;LogFileName=cursor-recheck.trx' --results-directory artifacts/ux-polish/20261119-01/cursor-recheck
```

以下明确未计通过：

1. 本轮真实系统中文 IME 候选、物理鼠标/键盘、跨应用 PNG/位图粘贴与实际剪贴板 P95；历史 11 月 12 日有相关记录，但不能替代当前源码复验。手工步骤：区域拖选→中文文字候选→Enter 确认文字不得复制→画圈/马赛克→Ctrl+C→画图/目标应用粘贴，核对遮挡与像素；保存取消后应保留标注。
2. 用自有下层计数按钮执行系统点击，确认桥接/圆角不触发按钮、结束会话后恢复正常。当前已有原生窗口归属与精确像素证据，但不冒称下层系统点击计数已完成。
3. 跟手“输入到实际屏幕呈现”30 样本独立 P95 与连续操作视频。本轮有未松手过程帧、GDI 呈现和交接 P95，不把 MouseMove 调用耗时当跟手时延，不把截图序列称为连续视频。
4. Windows 10、HDR/RDP、混合 DPI/负坐标多屏、睡眠拔屏：在相应环境拖选、画圈、马赛克、拖工具条、贴图，再切屏/取消检查无窗口残留并对比输出尺寸。本轮不外推。
5. 管理员应用级断网未执行；默认离线和日志脱敏策略未改。8 小时长稳按用户此前要求不启动、不计通过。

未进行远程发布、push 或 merge；新候选不会覆盖 1.0 固定包。
