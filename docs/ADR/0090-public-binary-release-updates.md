# ADR-0090：私有源码、公开二进制更新

- 日期：2026-11-20
- 状态：已实施；ux.5 已发布，实际匿名下载与 SHA256 校验通过
- 依据：用户要求软件内下载更新，并明确选择“另建公开下载仓库，只公开安装包，源码继续私有”。这是对原离线优先需求的显式补充。

## 决定

- `zhang-junxiong/SnapFusion` 保持私有，`zhang-junxiong/SnapFusion-Releases` 仅放公开下载说明与已验证的二进制 Release。
- 首次使用、启动和切页不联网。用户点击检查/下载才匿名访问 GitHub，不读取凭证、不上传屏幕/OCR/剪贴板数据；断网不影响核心功能。
- 检查语义版本，正式/预览通道分开，忽略草稿与降级版本。源代码 push 不等于更新发布；需先构建和验包。
- 使用 GitHub Release asset 的大小与 SHA256 digest 校验。限制元数据/文件大小、超时、仓库路径及 HTTPS 重定向目标；失败/取消移除本次 partial 文件。
- 下载和校验在后台执行。至 1.0.2-ux.7，完成后仅打开下载位置。自 1.0.2-ux.8 起，用户可以选择「更新并重启」，由本机更新助手在旧进程退出后应用已校验的软件包，从原目录重启。更新仍以 GitHub 仓库控制权和 HTTPS 为信任基础。SHA256 用于校验文件完整性。
- `Publish.ps1 -PublicRelease` 排除内部 docs/tasks、源码及 PDB，保留运行文件、模型、全部许可、数据示例和独立公开使用说明。发布前扫描 ZIP 清单。
- 不添加 NuGet 依赖，不引入自动付费 CI。官方 GitHub CLI 仅用于开发发布，位于被忽略的 `.tools`；MIT 许可已审阅，不随产品分发。

## 来源与测试

[GitHub Release assets 官方接口](https://docs.github.com/en/rest/releases/assets)：公开资源可匿名读取，资源提供 `browser_download_url`、大小和 `sha256` digest。

单测覆盖版本排序、通道、降级、恶意 URL、损坏文件、取消清理和重定向；UI 集成验证仅显式点击触发请求。最终已使用 ux.5 包内客户端对真实公开 Release 匿名查询并下载完整 ZIP，SHA256 与本地验包产物一致；同版本及稳定通道筛选也通过，详见[实施报告](../reports/UX-Followup-2026-11-20.md)。
