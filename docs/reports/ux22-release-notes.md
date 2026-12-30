# SnapFusion 1.0.2-ux.22 预览版

修复了使用马赛克、编号和荧光笔时整个截图选区短暂闪灰的问题。

- 在快捷标注和高级编辑中，新马赛克生成期间只临时遮住需要处理的位置。已有的遮挡保持可见。
- 添加编号、画笔或荧光笔时，普通笔画可以直接显示。短暂的后台处理不再让工具栏反复变高、缩回。
- 修改遮挡范围后，依赖原画面的放大镜会同步更新，避免显示过期内容。

## 下载与升级

| Windows x64 | 大小 | 适用场景 |
| --- | ---: | --- |
| [安装版 EXE](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64-setup.exe) | 106.28 MiB | 日常使用，自带运行时 |
| [完整离线版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64.zip) | 148.57 MiB | 便携使用，解压到新目录 |
| [轻量版 ZIP](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64-lite.zip) | 16.14 MiB | 需预装 .NET 10 Desktop Runtime x64，含本地 OCR 模型 |

已有 ux.21 的用户可在「软件更新」勾选「包含预览版本」，点击「检查更新」，再选「更新并重启」。匹配时会自动下载约 2.12 MiB 的增量包并校验重建结果，无需手动打开 .sfd 文件。轻量版通过应用内更新会切换到完整离线版。更新前请保存编辑内容并结束录制。

**本版未做 Windows 代码签名。** Windows 可能提示未知发布者。请核对 [SHA256SUMS](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SHA256SUMS)。完整 ZIP 的 SHA-256 为 `9dfe27b2c4e69d548603552c857a609970442d37a9b3c4f01f63ab62c64de9f7`。

## 验证范围

Windows 11 单屏下，完整 ZIP 通过 29 组验包和 119 项界面检查。深浅主题的打码等待画面与完成画面逐像素对比，打码区外没有变化。横向和斜向拖动的 603 次屏幕采样未发现错帧。

独立浮层、工作台按钮到浮层、松手到标注工具响应的 P95 分别为 188.04、132.38 和 94.84 毫秒，每项取 30 个暖样本。首次验包时工作台截图 P95 为 208.64 毫秒，超过 200 毫秒目标，以上为同一 ZIP 完整复测的结果。耗时会随机器和负载变化。

本次没有验证 Windows 10、多屏混合 DPI、HDR 或远程桌面。

[对应源码 f793849](https://github.com/zhang-junxiong/SnapFusion/tree/f7938491c1141872af70bbd8f8cfd3b2400fabc1) · [使用指南](https://github.com/zhang-junxiong/SnapFusion/blob/f7938491c1141872af70bbd8f8cfd3b2400fabc1/docs/PUBLIC_USER_GUIDE.md) · [发布清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64.release.json) · [SPDX 组件清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.22/SnapFusion-1.0.2-ux.22-win-x64.spdx.json)
