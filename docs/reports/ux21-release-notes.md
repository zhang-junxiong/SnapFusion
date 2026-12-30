# SnapFusion 1.0.2-ux.21 预览版

适用于 Windows x64。首次使用推荐安装版。已有 ux.20 的用户可以在「软件更新」中勾选「包含预览版本」，点击「检查更新」，再选择「更新并重启」。

| 下载 | 大小 | 适用场景 |
| --- | ---: | --- |
| [安装版 EXE](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64-setup.exe) | 106.28 MiB | 日常使用，自带运行时 |
| [完整离线版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64.zip) | 148.56 MiB | 离线电脑或测试机，完整解压后运行 SnapFusion.exe |
| [轻量版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64-lite.zip) | 16.14 MiB | 已安装 .NET 10 Desktop Runtime x64 的电脑，仍含离线 OCR |

**此版本未签名。** Windows 可能显示未知发布者。请从此发布页下载并核对 [SHA256SUMS](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SHA256SUMS)。摘要用于核对文件完整性，无法独立证明发布者身份。

## 截图和编辑

- 在拖选前按 F2 或向下滚动，优先使用系统控件信息，必要时从冻结画面寻找边界。Ctrl+F2 可直接按画面细选。手动拖选会取消旧识别请求。边缘吸附默认关闭，启用后按住 Alt 可临时暂停。
- 优化选区交接和裁剪。提示面板会避开指针。截图复制后若剪贴板内容很快变化，可手动点「再复制」。敏感模式不保留重试副本。
- 工作台点「暂存草稿」可同时编辑多张图片，Ctrl+Tab 切换，各页独立撤销。最多 5 页、共 4,000 万原图像素。草稿只留在内存，退出前请保存。
- 偏好设置支持导入、导出、备份与恢复。外观页提供简体中文、繁體中文和 English，保存后重启生效。部分高级提示仍为简体中文。
- 修复录屏时静态光标与背景同色、画面变化后可能无法切回原生光标的问题。

## 工作流和本地自动化

从工具箱或快捷编辑器的更多工具菜单进入「截图工作流」。可复制错误码、按 Case 编号取证、对比前后图或辅助打码。忽略区域只影响差异统计，分享前请检查原图、前图和识别文字。OCR 可能误读或遗漏敏感信息。

新增独立 CLI 和 MCP 标准输入输出接口，**默认关闭**。在偏好设置的「常规 → 扩展、诊断与退出 → 本地自动化」中选择调用程序和专用目录。请求桌面截图需要额外授权，每次都要预览确认。敏感模式下暂停外部调用。[自动化接入说明](https://github.com/zhang-junxiong/SnapFusion/blob/3543c1120e8673192738c271d10fa99406bd4206/docs/LOCAL_AUTOMATION.md)

## 更新和验证

- 从 ux.20 更新时可自动使用约 2.13 MiB 的增量文件，重建后核对完整 ZIP 的 SHA-256。无法使用增量时回退完整下载。无需手动运行或解压 .sfd。轻量版通过应用内更新会切换到完整离线版。
- 手动更新前请保存编辑内容、结束录制并从托盘退出旧版。便携版请解压到新目录。
- Windows 11 单屏 2560 × 1440、100% 缩放下，完整包通过 29 组验收。串行复测的独立浮层、工作台截图、松手至工具收到点击的 P95 分别为 181.14、124.97 和 97.73 毫秒，每项取 30 个暖样本。高负载下耗时可能增加。
- Windows 10、多屏混合 DPI、实体 4K、HDR 和远程桌面仍需实机验证。隔离剪贴板跨进程计时受当前会话限制，未获得有效结果。

本次沿用已验收构建。版本中的 `+local` 表示构建早于源码提交，发布清单记录构建时的基线及输入摘要。[对应源码 3543c11](https://github.com/zhang-junxiong/SnapFusion/tree/3543c1120e8673192738c271d10fa99406bd4206) · [使用说明](https://github.com/zhang-junxiong/SnapFusion/blob/3543c1120e8673192738c271d10fa99406bd4206/docs/PUBLIC_USER_GUIDE.md) · [发布清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64.release.json) · [SPDX 组件清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64.spdx.json)

完整 ZIP 的 SHA-256 为 `fa2e90c8556f09d95687d61ca8e25a8cb46375196a5529c9f359f67bf35592e8`。