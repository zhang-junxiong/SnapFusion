# SnapFusion 新项目交接 · ux.10

截至 2026-12-10。目标是让 Windows 用户跨程序截图、标注和录制时操作顺畅，并能从旧版可靠更新。优先解决下面三个能被用户直接感知的问题。

## 一、先定位正确的版本

| 入口 | 位置或版本 |
|---|---|
| 本机完整工作区 | `D:\Code\SnapFusion\SnapFusion-src`，已有测试运行时、候选程序与验收记录 |
| GitHub 私有源码 | [fix/ux10-capture-workflow](https://github.com/zhang-junxiong/SnapFusion/tree/fix/ux10-capture-workflow)，交接时分支头 `7069b73675d42f4911fd97c8ae9c3e7d9f0f4fad`。产品改动提交 `dcd1b2e3025aa8db8dd99d99638508f23d72029a` |
| 本机候选安装包 | `D:\Code\SnapFusion\SnapFusion-1.0.2-ux.10-win-x64-setup.exe`，同目录有便携 ZIP 与 SHA-256 |
| 用户公开下载 | [SnapFusion-Releases](https://github.com/zhang-junxiong/SnapFusion-Releases/releases)，交接时最新公开预览为 `v1.0.2-ux.9` |

上次检查时桌面运行的是下载目录里的 `1.0.1-ux.5`。程序采用单实例机制，启动另一个副本可能唤起旧窗口。手动体验前先核对实际进程路径和版本。新项目如继续使用这台电脑，直接打开上述完整工作区；单独克隆私库时，本机的离线运行时、已编译测试和发布包需另行准备。

## 二、优先处理的问题和验收口径

| 优先级 | 用户遇到的现象 | ux.10 已做的工作 | 新项目如何验收 |
|---|---|---|---|
| 1 | 指针经过其他 EXE 或子控件时，候选框卡顿、闪动，刚拖出的选区容易被自动识别干扰 | 修复旧位置的异步识别结果覆盖当前选区。按下拖动后手动框选接管，光标旁显示检测模式 | 在两个相邻的程序窗口间反复移动，移入子控件后立刻反向拖框，再测 F2 精细识别、F3 切换模式。观察是否闪回旧框、是否卡住；对比 ux.9 与 ux.10 在同机同场景的表现 |
| 2 | 小选区靠近屏幕边缘时，复制按钮与相邻按钮大小或位置不协调，子菜单异常。历史上还反馈过左下角和右上角菜单重复 | 复制、贴图、保存固定成组，调整子菜单方向和 DPI 坐标换算；重复菜单仍需要单独复现 | 在四角框选小区域，展开、切换、收起标注属性，实际点击三个输出按钮。核对图标、可点击范围、菜单遮挡和重复显示；有条件时覆盖 100%、150%、200% 及双屏不同缩放 |
| 3 | 区域录制曾出现闪屏、首帧异常或光标显示问题 | 本轮六项改动集中在截图交互和取证工具；录制已有独立回归用例 | 固定彩色窗口，录一段矩形区域。分别检查操作时桌面有无闪烁，以及输出视频的首帧、边界和光标。记录是桌面闪、输出帧错，还是两者都发生 |

第 1 项没有真实桌面上的延迟改善百分比。第 2 项的自动布局测试和第 3 项的首帧测试，都只能覆盖各自检查的行为。复现时记录版本、显示器及缩放、目标程序、步骤和实际现象。新项目能直接读取本机日志时，无须用户重新截图或复制日志。

## 三、已有功能应保留

六项已有实现为：跨窗口选区、托盘记住“框选后复制／标注”并就地改键、边缘工具栏、长截图接缝恢复与保存已接部分、打码后 OCR／问题附件失效并刷新、A/B 对比复制和缺陷 ZIP 导出。回归时尤其关注：

- 长图接不上时，能看到最后已接入的图像条带与行列位置。先保存原分辨率 PNG 后，还能继续拼接。
- 工作台继续打码后，旧 OCR 文本和旧附件预览立即失效。刷新后用实际导出的 PNG 检查遮挡是否生效。
- A/B 的忽略区域只影响差异计算。导出 ZIP 中的 A 和 B 仍是完整原图，用户需要在预览里核对。

源码可从 `src/SnapFusion.App/` 下的 `CaptureOverlayWindow.Detection.cs`、`CaptureOverlayWindow.WindowSelection.cs`、`QuickEditWindow.ToolbarLayout.cs`、`ScrollCaptureWindow.cs`、`AdvancedToolsWindow.cs` 和 `ComparisonWindow.Exclusions.cs` 进入。录制专项从 `tests/SnapFusion.Tests.Integration/RecordingDesktopRegionTests.cs` 进入。

## 四、已有证据与下一步

- ux.10 单元测试 351/351 通过。已运行的集成测试 174 项中 166 项通过，包括本轮新增的 22 项。8 个失败用例在 ux.9 同环境也失败。最近一次桌面预检因 `GetCursorPos` 返回 Windows 错误 5 而停止，尚无该次真机通过或产品缺陷结论。
- 8 个桌面用例包含 A/B 拖动与桌面读图、复制后的焦点恢复、原生拖框与捕获丢失、窗口位置修复、工具栏命中和拖动。另有 2 个录制用例检查首帧光标及区域裁剪。
- ux.9 的实际更新组件已验证 ux.10 ZIP 的摘要，并成功准备 863 个文件。更新助手的成功、取消、回滚、新版启动失败、等待后台进程退出共 5 种情形通过。公开站点上尚无 ux.10 可供旧客户端在线升级。

在当前机器的已解锁 Windows 桌面打开 PowerShell，运行：

```powershell
& "D:\Code\SnapFusion\SnapFusion-src\Verify-ux10-desktop.cmd"
```

录制用例期间保持鼠标静止。脚本自动保存到 `artifacts/verification/ux10/interactive-*/`。按时间打开最新目录，先看 `summary.json`，已执行的分组可看 `desktop.log` 和 `recording.log`。只有 `blocked` 表示停在环境预检。按需查阅 `validation-summary.json`、`final-integration.log`、`old-client-package-stage.json` 及 `packaged-helper-scenarios.log`，均在 `artifacts/verification/ux10/` 下。

已有一键预览发布入口 `Publish-ux10.cmd`，绑定当前两个产物的摘要；公开发布与真机验收是两个独立操作。交接本身不触发发布。重新打包后应重新核对摘要。凭据沿用本机配置，交接不需要复制 Token。

## 五、粘给新项目的开场提示词

> 接手我的 Windows 截图软件 SnapFusion。先读本文件，打开 D:\Code\SnapFusion\SnapFusion-src，使用 ux.10 候选版。先检查最新 interactive-* 验收记录，再按“跨 EXE 框选卡闪 → 边缘工具栏与重复菜单 → 区域录制首帧与光标”的顺序复现。对能复现的问题修复并做同场景前后对比，保留已有六项功能。能自行取到的本机日志直接读取。最后告诉我每项的用户可见结果、实际跑过的测试、仍未验证的条件，以及可试用的 EXE 路径。
