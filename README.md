# SnapFusion

**选中即编辑，截图后直接标注、复制、保存或贴图。**

SnapFusion 是面向 Windows 的本地截图与图像工具，使用 .NET 10、C#、WPF 和 Win32 开发。项目希望把日常截图、标注和贴图做得顺手，同时提供 OCR、长截图、录制等辅助能力。核心操作离线运行，图片与历史默认保存在本机。

[使用指南](docs/USER_GUIDE.md) · [需求入口](docs/00_START_HERE.md) · [实现状态](docs/IMPLEMENTATION_STATUS.md) · [ux.18 界面与交互](docs/reports/ux18-ui.md) · [下载预览版](https://github.com/zhang-junxiong/SnapFusion-Releases/releases)

## [1.0.2-ux.22 预览版](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/tag/v1.0.2-ux.22)

[安装版 EXE](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64-setup.exe) · [完整离线版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64.zip) · [轻量版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64-lite.zip) · [版本说明与已知限制](docs/reports/ux22-release-notes.md)

修复马赛克、编号和荧光笔导致整个截图选区闪灰的问题。

本版适用于 Windows x64，未做 Windows 代码签名。轻量版需要 .NET 10 Desktop Runtime x64。ux.21 用户可在「软件更新」中勾选「包含预览版本」，自动使用匹配的增量包。请核对 [SHA256SUMS](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SHA256SUMS)。

| 场景 | 新入口 |
|---|---|
| 控件边界识别、截图吸附与多图编辑 | [截图快捷键与草稿](docs/USER_GUIDE.md#ux22-预览版入口) |
| 错误码、打码、测试取证与前后图对比 | [工作流与隐私说明](docs/PUBLIC_USER_GUIDE.md#本版新增操作) |
| 在专用目录处理测试截图 | [本地 CLI 和 MCP](docs/LOCAL_AUTOMATION.md) |
| 验证来源、签名和发布组件 | [Windows 发布文件校验](docs/WINDOWS_RELEASE_INTEGRITY.md) |

## 界面预览

![SnapFusion 完整编辑器：工具栏、画布与标注](docs/reports/assets/UX-Followup-2026-11-20/editor-light.png)

实际运行的浅色完整编辑器。图中是程序生成的测试图片，没有用户屏幕内容；截图不是设计效果图。

<details>
<summary>查看选区内快捷标注</summary>

![选区内快捷标注工具栏](docs/reports/assets/UX-Followup-2026-11-20/quick-light.png)

选区确定后即可使用常用标注和输出按钮。亮紫色区域是自动化测试下层窗口的标记色，不是产品主题。更多深色主题与设置界面见[实施报告](docs/reports/UX-Followup-2026-11-20.md#实际界面)。

</details>

## 可以做什么

| 场景 | 当前实现 |
|---|---|
| 截图 | 区域、窗口、当前屏幕、指定屏幕、全部屏幕、延时截图；冻结画面选择、候选窗口切换、像素微调 |
| 快捷标注 | 选区确定后直接画矩形、椭圆、箭头、画笔、文字和马赛克；移动、缩放、撤销/重做及重新调整范围 |
| 输出与贴图 | 复制、PNG/JPEG 保存、置顶贴图、贴图管理；快捷工具栏可拖动避让 |
| 完整编辑 | 直线、编号、模糊、涂抹、局部放大、裁剪、旋转、留白与边框；按当前工具显示属性 |
| 辅助工具 | 本地 OCR、二维码、屏幕取色、滚动长截图、录制和图像对比 |
| 管理与设置 | 本地历史、敏感模式、主题、快捷键、配置导入/导出和本地数据型扩展 |
| 软件更新 | 在软件内检查公开 GitHub Release；点击「更新并重启」后下载、校验并原位升级，保留设置与历史 |

功能入口存在不等于所有环境验收完成。行为细节和限制以[使用指南](docs/USER_GUIDE.md)及[实现状态](docs/IMPLEMENTATION_STATUS.md)为准。

## 日常使用

1. 点击“新建截图”或使用设置中已成功注册的全局截图快捷键。
2. 拖动选区后松手，或选择一个候选窗口，直接进入原位快捷编辑。
3. 默认工具是“选择/移动”：拖选区空白处可重新取景，拖标注可移动该标注。要把同一张截图拖到桌面的其他位置，按 `Ctrl+T` 贴图后再拖动；也可直接复制或保存。
4. 需要裁剪、旋转等操作时，进入“高级编辑”。

快捷编辑中的常用按键：

| 按键 | 操作 |
|---|---|
| `Enter` / `Ctrl+C` | 复制截图 |
| `Ctrl+T` | 贴图 |
| `Ctrl+S` | 保存 |
| `Ctrl+Z` / `Ctrl+Y` | 撤销 / 重做 |
| `Delete` | 删除选中标注 |
| `V` | 切回移动；方向键可微调选中的标注，未选标注时微调选区 |
| `R` | 在同一冻结画面中调整截图范围，保留标注 |
| `Esc` | 优先取消当前输入、手势或选择；没有当前操作时结束截图 |

文字、IME 和属性输入优先处理键盘事件；输入过程中快捷键可能按输入控件语义执行。选区阶段的 `Tab` 切换候选窗口，方向键按物理像素微调，详见[截图操作](docs/USER_GUIDE.md#截取区域或窗口)。

## 从源码构建

需要 Windows x64、Git 和 PowerShell。工具链固定为 .NET SDK **10.0.403**（见 [global.json](global.json)），语言为 C# 14。首次下载 SDK 和还原 NuGet 依赖需要联网。

```powershell
git clone https://github.com/zhang-junxiong/SnapFusion.git
cd SnapFusion

./scripts/Bootstrap.ps1
./scripts/Build.ps1
./scripts/Test.ps1 -UnitOnly -NoBuild
./scripts/Run.ps1
```

`Bootstrap.ps1` 从微软官方元数据获取 SDK，核验 SHA512 后安装到项目的 `.tools/dotnet`。SDK、NuGet 包与 CLI 缓存保存在项目内，不修改系统 PATH。请完整保留仓库里的 `third_party`，其中包含构建所需模型和许可文件。

修改源码后可运行 `./scripts/Run.ps1 -Build`。使用脚本或生成的 `SnapFusion.exe` 启动，保证应用 DPI 声明生效。

依赖已还原时，可离线重新构建：

```powershell
$env:DOTNET_ROOT = (Resolve-Path .tools/dotnet).Path
$env:DOTNET_CLI_HOME = (Resolve-Path .tools/dotnet-home).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore -m:1 -nr:false
```

## 测试与打包

```powershell
# 单元测试
./scripts/Test.ps1 -UnitOnly -NoBuild

# 单元 + Windows 集成测试
./scripts/Test.ps1 -NoBuild

# 创建新的本地自包含便携包；版本输出已存在时脚本会拒绝覆盖
./scripts/Publish.ps1 -Version '1.0.1-local.1'
```

`-NoBuild` 要求先构建当前源码。完整集成测试需要解锁的交互式 Windows 桌面，会创建测试窗口、移动鼠标并执行截图/录制；请在专用测试会话中运行，期间不要同时操作桌面。

便携包输出到 `artifacts/packages/`。完整解压后运行 `SnapFusion.exe`，保留 `worker`、`recorder`、模型和许可证；自包含包不要求用户另装 .NET。`Publish.ps1` 只生成本地产物；公开下载必须使用 `-PublicRelease` 排除内部文档和 PDB，再按[发布流程](docs/UPDATE_RELEASES.md)验证并上传。源码提交不会自动生成更新。

加 `-Installer` 会同时用 Inno Setup 6 生成 `SnapFusion-<版本>-win-x64-setup.exe`（`scripts/Build-Installer.ps1`，脚本见 `installer/SnapFusion.iss`）：按用户安装、无需管理员权限，带开始菜单快捷方式和卸载程序。安装包只是给用户的双击入口，应用内更新仍然依赖同名的便携 ZIP，所以发布时两个资产都要上传。

### 最近验证记录

**2026-11-20 本轮反馈修改：**图标与短标签、贴图静默完成/细边框、逐帧选区反馈、独立录制页及手动 GitHub 更新已实现。构建 0/0，单元 325 通过；第二轮完整集成 1132 通过 / **4 失败** / **26 跳过**，4 项录制颜色失败在旧基线也复现，仍未关闭。导航两主题三尺寸 276 检查通过。最终 `ux.5` 修正后的相关集成 324 通过 / 0 失败 / 1 跳过，实际 ZIP 26 组 / 891 检查、包 GUI 30 图 / 121 检查及匿名下载校验通过。公开预览包与剩余限制见[本轮报告](docs/reports/UX-Followup-2026-11-20.md)。

**2026-11-20 上传前检查：**使用初始提交的独立检出目录与现有本地 SDK/NuGet 缓存，Release 构建 0 警告 / 0 错误，单元测试 303 通过 / 0 失败 / 0 跳过。没有重新执行桌面集成测试，也不等同于干净 Windows 机器验收。

以下是 **2026-11-19 的完整体验验证记录**，不是 GitHub CI 状态，也不是本次上传时重新执行的结果。

| 验证 | 结果 |
|---|---|
| Release 构建 | 0 警告 / 0 错误 |
| 单元测试 | 303 通过 / 0 失败 / 0 跳过 |
| 完整集成 | 1128 通过 / **3 失败** / **26 跳过**；退出码 1 |
| 光标失败定向复验 | 修正两项测试夹具的缩放热点取整后，6 通过；另一个超时用例未改动即复验通过，根因未证明 |
| 源码 GUI 探针 | 26 张实际界面截图，117 项检查通过 |
| `1.0.1-ux.2` 实际 ZIP 检查 | 26 组、813 项检查通过；39 个第三方许可文件核对一致 |

完整集成与定向复验不能拼接成一次“全部通过”。候选包的系统指针 GUI 探针仍在 `SetCursorPos` 调用失败处中止；旧包对照也出现相同失败，具体原因尚未证明。

待验证范围还包括本轮真实物理键鼠、中文 IME、跨应用剪贴板、Windows 10、多屏/混合 DPI、HDR、RDP 和显示设备变化。逐项命令、失败、复验和性能口径见[精修实施报告](docs/reports/UX-Polish-Implementation-2026-11-19.md)。原始日志、TRX、发布 ZIP 仅留在本地 `artifacts/`，不会随 Git 克隆；历史报告中的相应链接属于本地证据引用。

## 架构与目录

截图、标注和贴图是主交互路径；OCR/长截图任务与录制使用独立工作进程，避免耗时任务直接占用核心 UI。具体职责与故障处理见[技术架构](docs/04_TECH_ARCHITECTURE.md)和 [ADR](docs/ADR/)。

| 路径 | 内容 |
|---|---|
| `src/SnapFusion.App` | WPF 工作台、截图覆盖层、快捷编辑与设置 |
| `src/SnapFusion.Capture.Windows`、`SnapFusion.Pin.Windows` | Win32 截图、窗口识别与贴图 |
| `src/SnapFusion.Core`、`SnapFusion.Editor`、`SnapFusion.Infrastructure` | 领域模型、编辑渲染与基础设施 |
| `src/SnapFusion.History` | 本地历史存储 |
| `src/SnapFusion.Worker*`、`SnapFusion.Recording*` | 后台任务协议、工作进程与录制 |
| `src/SnapFusion.Ocr`、`SnapFusion.Qr`、`SnapFusion.Scroll`、`SnapFusion.Compare` | OCR、二维码、滚动拼接与图像对比 |
| `tests`、`scripts` | 单元/集成测试、构建、探针与打包脚本 |
| `docs`、`tasks` | 00–12 需求基线、决策、需求映射、任务和验收记录 |
| `third_party`、`examples`、`tools` | 必要模型与许可证、数据扩展示例、独立 PoC |

本仓库从当前目录的源码快照开始建立 Git 历史。历史交接文档中的提交号属于此前开发记录，不代表本仓库包含那些提交对象。

## 隐私与开发边界

- 默认本地存储，用户数据位于 `%LOCALAPPDATA%\SnapFusion`；不收集或上传屏幕、OCR、剪贴板内容。
- 日志按脱敏策略记录诊断信息；截图、历史、诊断产物和开发缓存不纳入版本库。
- 没有使用 REA，没有反编译或逆向 PixPin、Snipaste 等商业软件；技术研究以官方资料、公开开源实现和独立 PoC 为依据。
- `.gitignore` 排除 `.tools/`、`artifacts/`、`deliverables/`、构建输出与常见本地密钥文件。需求、源码、锁文件、许可与必要模型保留在仓库中。

## 许可证

项目自身尚未指定开源许可证。公开源码不代表授予开源使用许可。第三方组件和模型仍按各自许可证使用与分发，详见[依赖审查](docs/DEPENDENCIES.md)与 [third_party/licenses](third_party/licenses/)。
