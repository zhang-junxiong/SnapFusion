# 截图体验反馈与 GitHub 更新闭环

日期：2026-11-20。基线 `72d14dacf8edee4e0266ed3e98c4838c4d6c0179`，`main`，开始时工作树干净。本轮由原 Codex 直接实施，没有委托其他 Agent。用户明确选择“公开下载仓库，源码继续私有”。

**已完成六项修改并发布 `1.0.1-ux.5` 公开预览版；实际包和匿名下载闭环通过。** 不宣称全项目或全部 Windows 显示环境验收完成。

## 六项反馈的落地

| ID | 变化 | 代码与可核对的验证 |
|---|---|---|
| UXF-01 | 统一自有矢量轮廓，常用工具增加短标签，马赛克改为格子，明确“高级编辑” | `UiTheme`、`QuickEditWindow`；两主题真实 GUI、工具行与属性布局检查 |
| UXF-02 | 从快捷编辑贴图成功后不再弹回工作台；托盘仍可重新打开 | `WorkbenchWindow.CaptureAsync`；`PinnedCaptureKeepsWorkbenchHiddenAndCanBeReopened`，取消返回与屏幕入口回归 |
| UXF-03 | 贴图周围显示深浅两层细边框 | `PinWindow`；`ContrastRimIsVisibleButNeverChangesTheExportedPixels` 检查呈现像素、原生尺寸及导出字节，PASS |
| UXF-04 | 鼠标移动按显示帧合并；放大镜复用位图与小缓冲区；拖选时跳过隐藏文字的更新 | `CaptureOverlayWindow`；`CaptureFeedbackTests`、`OverlayDragFeedbackTests`、实际 GUI/交接探针。按下、松开仍同步采样，保持最后物理坐标 |
| UXF-05 | “屏幕录制”成为独立页面；截图页只保留屏幕、延时与长截图 | `WorkbenchWindow.Navigation`；`RecordingHasItsOwnPageAndPreservesTheEditingDocument`、导航与窄窗探针 |
| UXF-06 | 软件内手动检查、下载 GitHub Release，核验大小与 SHA256，可取消并打开下载位置 | `UpdateVersion`、`GitHubUpdateClient`、`UpdateView`；22 项单元用例，显式点击 UI 闭环、实际公开下载验证 |

更新不覆盖在用文件，不自动执行下载内容；下载完成仍需退出旧版、完整解压到新目录运行。启动和切页不联网，GitHub 请求不带用户屏幕、OCR、剪贴板、历史或账号凭证。代码 push 不等于 Release，后续需按 [发布流程](../UPDATE_RELEASES.md)构建、验包并发布。

## 实际界面

以下均为最终 `ux.5` 实际包运行截图，使用程序生成的自有测试场景。亮紫色是夹具下层窗口标记，不是产品主题。图片未重绘；没有使用或上传用户附带的桌面截图。

![带文字标签的快捷工具栏](assets/UX-Followup-2026-11-20/quick-light.png)

![深色快捷工具栏](assets/UX-Followup-2026-11-20/quick-dark.png)

![独立的屏幕录制页面](assets/UX-Followup-2026-11-20/recording-light.png)

![默认不联网的软件更新页面](assets/UX-Followup-2026-11-20/updates-light.png)

## 验证记录

环境为本机 Windows 11 x64、.NET SDK 10.0.403，交互式桌面。测试在本机真实执行，不代表 Windows 10、HDR、RDP、多屏/混合 DPI 或人工输入已验收。8 小时测试按用户先前要求未执行。

| 命令/证据目录（根为 `artifacts/ux-followup-20261120/`） | 真实结果 |
|---|---|
| `dotnet build SnapFusion.slnx -c Release --no-restore -m:1 -nr:false`；`build-final.log` | exit 0，0 警告 / 0 错误 |
| `dotnet test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/ux-followup-20261120/final` | 325 PASS / 0 FAIL / 0 SKIP，exit 0 |
| `first-five/first-five.trx` | 79 PASS / 57 FAIL。发现按钮图标重新挂接的 WPF 逻辑父级错误及切页后布局未就绪，已修正 |
| `smoke-r2/smoke.trx` | 7 PASS / 1 FAIL，测试缺少切页布局等待；修正后继续验证 |
| `related-r3/related.trx` | 140 PASS / 0 FAIL / 0 SKIP |
| 第一轮完整集成 `full/integration.trx` | 1130 PASS / 6 FAIL / 26 SKIP，exit 1，8m22s |
| 基线对照 `baseline-recording/baseline-recording.trx` | 未修改的 `6a9ca4f` 独立检出目录，1 PASS / 4 FAIL，录制颜色问题同样复现 |
| 修正后定向 `final/targeted.trx` | 11 PASS / 0 FAIL / 0 SKIP；过滤 `OverlayDragFeedbackTests`、`CaptureFeedbackTests`、`ContrastRimIsVisible`、`UpdateViewTests` |
| 第二轮完整集成 `final/integration.trx` | 1132 PASS / 4 FAIL / 26 SKIP，exit 1，8m19s |
| `scripts/Test-PackageUx.ps1`；`gui-r1/summary.json` | 源码 GUI 30 图 / 121 检查；交接 36 样本、30 测量样本、P50 56.6829ms / P95 66.3322ms，39 检查，均 exit 0 |

完整回归后又调整了矮窗口侧栏间距，重新构建 0/0；真实 `--navigation-layout` 在两种主题、1120×820 / 840×600 / 683×360 三种窗口尺寸中 276 项检查通过，包含 7 个入口可达且互不重叠。此布局微调有独立补验，不冒充完整集成重跑。

完整集成实际命令：

```powershell
$env:DOTNET_ROOT = (Resolve-Path .tools/dotnet).Path
$env:DOTNET_CLI_HOME = (Resolve-Path .tools/dotnet-home).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:VSTEST_TELEMETRY_OPTEDIN = '0'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj `
  -c Release --no-build --logger 'trx;LogFileName=integration.trx' `
  --results-directory artifacts/ux-followup-20261120/final -- RunConfiguration.MaxCpuCount=1
```

微基准为 1000 个位置的放大镜更新，并验证冻结帧与裁切像素。修改前：P50 0.0057ms / P95 0.0119ms，1,320,128 字节分配；修改后：P50 0.0007ms / P95 0.0008ms，88,128 字节。此数据不等于端到端鼠标延迟；真实交接探针也不能替代人工手感与所有显卡配置验证。

### 公开包验收发现并修复的性能回退

首次 `1.0.1-ux.3` 公开格式 ZIP 的前 7 组探针通过，但 `--m8-perf` P95 **400.1476ms**，超过 200ms 门限，验包 exit 1，发布被停止。保持同一交互桌面，对旧 `ux.2` 做对照为 **153.0994ms**，问题包复测为 **500.1045ms**。检查发现常驻 `CompositionTarget.Rendering` 订阅会使静止覆盖层持续请求渲染。改为仅在有鼠标移动时订阅下一帧、回调即退订后，源码同探针为 **150.5225ms**，exit 0，30 个测量样本。

对应证据为 `package-validation/performance`、`m8-baseline-ux2`、`m8-candidate-control`、`m8-frame-fix`；失败 `ux.3` ZIP 保留，SHA256 `fd00c0f6746dda1ae428f5fddcf8077c5cd00bf52fd0f643522b29d309916302`，**未公开发布**。正式送验候选递增为 `1.0.1-ux.4`，重新执行核心相关集成和实际包验证，不沿用失败包的放行结论。

`ux.4` 的广泛相关集成（过滤 Capture/Overlay/Inline/QuickEdit/Workbench/PinWindow/UpdateView）为 **404 PASS / 2 FAIL / 4 SKIP**，3m29s。其中一个是已知区域录制颜色失败；另一个 `ManagedFallbackKeepsTheOriginalDeadlineAndNeedsNoNativeHandle` 发现托管降级计时先于 `DueQpc` 取消。源码原来直接使用 `CancellationTokenSource.CancelAfter`，没有回调中的 QPC 复核。本轮将降级计时也接入既有截止时间检查，过早唤醒时重新等待，并补充 24 次连续截止时间验证、提前释放和回调自释放两模式测试。

`ux.4` ZIP 也保留为内部候选，SHA256 `c00d4d1b726894010c6e6e68c3ff70e023208713933e67e8f28801f8d701b524`，未发布。最终候选为 **`1.0.1-ux.5`**。完整集成 1132/4/26 是上述最后两项修正前的完整运行；最终代码的专项和实际包结果另列，不能混为一次全量通过。

`ux5/core.trx`：**324 PASS / 0 FAIL / 1 SKIP**，exit 0，1m50s；包含截图/原位编辑/工作台/贴图/更新 UI/录制让路与截止时间。唯一跳过是默认不启用的真实 GUI 视觉探针，最终包另行显式运行。`ux5/unit.trx`：**325 PASS / 0 FAIL / 0 SKIP**，exit 0，6s。`build-ux5.log`：构建 0 警告 / 0 错误。最终产品源码提交为 `2b6758c06f9c5751dd40815181df886b30d06f32`。

## 失败解释与保留问题

1. 第一轮两个拖选失败来自测试在 `WM_MOUSEMOVE` 同步返回后立即断言，新实现按 composition tick 更新。测试改为最多等待 1 秒的可观察选区状态，保留真实原生消息、每行选区像素、鼠标释放及捕获中断断言；不是移除断言。产品同时保证拖动期间确认按钮禁用。定向 11 项通过。
2. 四个区域录制失败在旧基线同样复现：`DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor`、`DesktopRegionFirstFramesPreserveAnIndependentlyObservedStationaryCursor`、`DesktopRegionAnimatedCursorSurvivesRecordedPngGifAndMp4`、`CursorOptionChangesOnlyCursorPixelsInActualRecording(region: True)`。背景期望 BGRA `60,40,220,255`，实际观察为 `103,71,255,255`；根因未确定，不能仅凭基线复现断言环境无害。录制产品代码本轮未改，问题保留开放。
3. SKIP 不算通过。原生光标诊断、隔离剪贴板、显式 GUI/浏览器等需要各自条件。GUI 两个默认跳过项另有 `Test-PackageUx.ps1` 显式执行证据；不得把不同运行拼为一轮全绿。

## 发布与验收

源码仓库：[SnapFusion（私有）](https://github.com/zhang-junxiong/SnapFusion)。下载仓库：[SnapFusion-Releases（公开）](https://github.com/zhang-junxiong/SnapFusion-Releases)。公开 Git 树只存下载说明；ZIP 排除内部 docs/tasks、源码、测试、日志及 PDB，保留运行文件、模型、39 份第三方许可、.NET 许可与公开指南。

已发布：[SnapFusion 1.0.1-ux.5](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/tag/v1.0.1-ux.5)。最终 ZIP 为 `SnapFusion-1.0.1-ux.5-win-x64.zip`，155,250,021 字节，SHA256 `b828f97b2b2babd5a0d8594e2c61d3b49521fe8fbe67139234aa877c18d3f65e`。

| 最终实际产物验证 | 结果 |
|---|---|
| `Publish.ps1 -Version 1.0.1-ux.5 -PublicRelease` | exit 0；产品源码 `2b6758c`；旧包未覆盖 |
| `Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-1.0.1-ux.5-win-x64.zip -OutputDirectory artifacts/ux-followup-20261120/package-validation-ux5 -IncludeM8 -IncludeLanguages` | exit 0；26 组 / **891 检查**，39 份许可字节一致，3 个自包含运行时 |
| 旧 M8 测量片段（含 80ms 准备） | P95 **140.5887ms**，30 测量样本，通过 200ms 门限 |
| 工作台按钮到截图覆盖层 | P95 **93.8056ms**，通过 200ms 门限；不是物理全局热键实测 |
| `Test-PackageUx.ps1 -Executable artifacts/ux-followup-20261120/package-validation-ux5/package/SnapFusion.exe -OutputRoot artifacts/ux-followup-20261120/package-gui-ux5` | 两种主题 **30 图 / 121 检查**；交接 **36 样本 / 30 测量样本 / 39 检查**，P50 56.6249ms / P95 **88.0657ms**，exit 0 |
| `Release-GitHub.ps1` | 对同一 ZIP/验包报告执行，`-Version 1.0.1-ux.5 -Prerelease`，草稿上传 ZIP + SHA256 后发布成功；日志 `release-publish.log` |
| 真实匿名检查与下载 | `live-update-probe/live-update.json`：PASS。调用包内 `GitHubUpdateClient`，模拟当前版本 1.0.0，完整下载 155,250,021 字节，SHA256 与本地 ZIP 相同；相同版本不推荐更新，稳定通道不推荐此预览版 |

匿名探针加载的更新程序集 SHA256 为 `cc302aa6e435ae0eaff7bd0364f3531b952e5c945777eb5ea67a22bc671310da`，与包内 DLL 核对一致。它直接调用实际下载组件，不是假 HTTP，也不表示旧 `ux.2` 已具备自动升级功能。真实 UI 按钮/取消/请求时机另由 `UpdateViewTests` 覆盖；没有自动安装或替换测试声明。

公开仓库 Git 树只有 README，Release 只有最终 ZIP 和 SHA256。公开包清单检查排除内部开发文件；图片只存私有源码报告中。源码仓库的公开性最终仍为 private。

用户试用需重点核对：快捷键拖选是否流畅、每个图标是否易辨、贴图后工作台是否保持隐藏、边框在深浅桌面上是否合适；首次从旧 `ux.2` 升级需手动下载本次 ZIP，之后可通过“软件更新”下载后续 Release。真实中文 IME、4K/混合 DPI、Windows 10、HDR/RDP 仍需相应设备和人工场景验证。

决策：[ADR-0089](../ADR/0089-capture-feedback-and-pin-presentation.md)、[ADR-0090](../ADR/0090-public-binary-release-updates.md)。需求映射：[任务卡](../../tasks/UX-Followup-2026-11-20.md)。
