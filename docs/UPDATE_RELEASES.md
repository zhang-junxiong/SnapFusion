# 发布与软件内更新

源码仓库 [SnapFusion](https://github.com/zhang-junxiong/SnapFusion) 和下载仓库 [SnapFusion-Releases](https://github.com/zhang-junxiong/SnapFusion-Releases) 均公开。下载仓库只提供下载说明和发布文件，不提交源代码、开发报告或测试数据。

正式发布时先确定源码提交，再构建和验包。核对程序版本号中的提交标识、本地 ZIP 摘要、验证报告及下载文件摘要。若本地候选版包含未提交修改，构建信息会带有 `local` 标记。单独记录例外及其验证缺口，保留各轮原始失败数据。

应用在“软件更新”页面由用户手动发起检查，读取公开 GitHub Releases。普通源码提交不会生成可下载版本；应先完成构建、测试、打包与验包，再发布一个新版本。没有自动触发的收费 CI，也不使用用户令牌访问公开下载。

## ux.22 预览版

[下载 ux.22](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/tag/v1.0.2-ux.22) · [本版变更与验证范围](reports/ux22-release-notes.md) · [构建源码 f793849](https://github.com/zhang-junxiong/SnapFusion/tree/f7938491c1141872af70bbd8f8cfd3b2400fabc1)

本次从干净的源码提交构建，发布清单中的 exactCommit 与程序的产品版本一致。完整 ZIP 的 SHA-256 为 `9dfe27b2c4e69d548603552c857a609970442d37a9b3c4f01f63ab62c64de9f7`。ux.21 可使用增量更新，较早支持应用内更新的版本使用完整下载。安装器和应用均未做 Windows 代码签名。

## ux.21 预览版

本次发布使用已完成桌面验收的 `1.0.2-ux.21+local` 构建。构建早于源码提交，清单中的 head 是构建时的 Git 基线，exactCommit 为空。发布前将清单的 669 个输入文件与[对应源码快照 3543c11](https://github.com/zhang-junxiong/SnapFusion/tree/3543c1120e8673192738c271d10fa99406bd4206) 逐项核对，除文本换行符外无差异。[发布页](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/tag/v1.0.2-ux.21) · [本版变更与验证范围](reports/ux21-release-notes.md)

- 完整 ZIP 的 SHA-256 为 `fa2e90c8556f09d95687d61ca8e25a8cb46375196a5529c9f359f67bf35592e8`。从 ux.20 可通过 .sfd 还原完整 ZIP，ux.19 使用完整下载。
- [SHA256SUMS](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SHA256SUMS) 覆盖安装版、两种 ZIP、增量文件、各自的摘要文件、[发布清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64.release.json)与 [SPDX 组件清单](https://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.0.2-ux.21/SnapFusion-1.0.2-ux.21-win-x64.spdx.json)。
- 本版没有 Windows 代码签名、分离签名或 GitHub 构建证明。请按[查验说明](WINDOWS_RELEASE_INTEGRITY.md)核对。仅在运行器上手动构建的对应文件可获得相应的 GitHub 证明。

## ux.20 预览版

ux.20 使用已通过验收的构建，应用的产品版本为 `1.0.2-ux.20+local`，对应[本次源码快照](https://github.com/zhang-junxiong/SnapFusion/tree/29c348f84a304e5243e2f31bc63616b3a826daa0)。便携 ZIP 的 SHA-256 为 `896b8e5276570a1403534ba980a183d6f1aac37bd1f745267f7151e9b6f41d74`。参见[版本说明与验证范围](reports/ux20-release-notes.md)。

## 发布步骤

在项目根目录的 PowerShell 中执行，下面版本号为示例；使用尚未存在的新版本，不覆盖已发布资产：

```powershell
./scripts/Build.ps1
./scripts/Test.ps1 -UnitOnly -NoBuild
./scripts/Test.ps1 -NoBuild

./scripts/Publish.ps1 -Version '1.0.1-ux.5' -PublicRelease
./scripts/Validate-Package.ps1 `
  -ZipPath artifacts/packages/SnapFusion-1.0.1-ux.5-win-x64.zip `
  -OutputDirectory artifacts/update-release-validation/new-run `
  -IncludeM8 -IncludeLanguages
```

实际 ZIP 的 GUI/交接验证：

```powershell
./scripts/Test-PackageUx.ps1 `
  -Executable artifacts/update-release-validation/new-run/package/SnapFusion.exe `
  -OutputRoot artifacts/update-release-validation/new-run-ux
```

复核所有失败和跳过；预览版本也应说明剩余限制，不把单次重跑通过拼为完整回归通过。发布说明使用独立 UTF-8 Markdown 文件，包含用户可感知的变化与限制，不嵌入内部路径或屏幕数据。

在当前 GitHub 账号已经登录官方 CLI、且有下载仓库发布权限时：

```powershell
./scripts/Release-GitHub.ps1 `
  -ZipPath artifacts/packages/SnapFusion-1.0.1-ux.5-win-x64.zip `
  -ValidationReport artifacts/update-release-validation/new-run/validation.json `
  -Version '1.0.1-ux.5' `
  -NotesPath artifacts/update-release-validation/release-notes.md `
  -GhPath .tools/github-cli-2.105.0/bin/gh.exe `
  -Prerelease
```

同时发布安装包时传入 `-InstallerPath`。发布 ux.8 的旧版迁移器时，先用 `scripts/Build-LegacyUpgrade.ps1` 将其绑定到最终 ZIP，再传入 `-UpgradeLauncherPath`。脚本会重新计算每个文件的 SHA256，并与现有校验文件比对。

该命令是实际发布动作：检查 ZIP 哈希与验包报告、清单、许可证和运行时记录后，创建草稿、上传 ZIP/SHA256，再发布。正式版使用不带后缀的版本号，并省略 `-Prerelease`。CLI 位置可改为机器上已安装的 `gh`。

不要把 `artifacts` 或生成的二进制加入源码 Git。源码修改提交到 SnapFusion 仓库。Release 标签位于 SnapFusion-Releases 下载仓库，其提交对象只包含公开说明。发布报告应另外记录实际源码提交号。

## 可选的增量包

从 ux.20 开始，支持构建针对指定旧版的增量文件。仍需发布完整 ZIP，新客户端从同一个 Release 里匹配旧版本和目标版本。旧客户端继续使用完整 ZIP。首次从 ux.19 升级时仍走原有流程。

下面的示例仅在本地构建。前提是曾保留相应旧版的完整打包目录，例如 `artifacts/packages/SnapFusion-1.0.2-ux.20-win-x64`。版本号按实际情况调整。

```powershell
./scripts/Publish.ps1 -Version '1.0.2-ux.21' -PublicRelease -Installer -IncludeLite -DeltaFromVersion '1.0.2-ux.20'
```

`SnapFusion.DeltaBuilder` 逐一比较本机旧文件压缩后的字节与新 ZIP。能精确复现的片段在清单中登记路径和摘要，其他内容原样放入 .sfd。生成器使用客户端同一重建代码，还原验证整个 ZIP 的 SHA-256，验证通过才提交增量文件。压缩算法或运行时变化可能降低复用率。增量包不会覆盖旧程序，也不能直接运行。

使用原发布脚本时，可通过 `-DeltaPath` 额外指定生成的 .sfd 路径。每份增量带独立 .sha256，须和对应完整 ZIP 一起核验。未指定时仍按原有资产集合发布。不要把增量文件重命名为 ZIP。

发布包含轻量版和组件清单的完整附件集时，先运行 `Test-ReleaseInventory.ps1` 验证 `-release` 目录。原发布脚本只处理主包、安装版及增量等基础附件。完整发布应先创建 GitHub 草稿，上传该目录中的全部文件，逐个核对远端文件名、大小及 SHA-256 后再公开。

客户端只在用户点击更新后下载，优先使用已验证缓存。完整 ZIP 的发布摘要仍是最终核对依据。增量下载失败、旧文件不符或还原结果不一致时，清理临时文件并改用完整下载。用户主动取消会停止更新。校验完成后沿用原有解包、版本检查和回滚。

## 用户侧行为

1. “检查更新”按语义版本和通道筛选，不推荐降级；预览版默认选中“包含预览版本”。
2. 从 1.0.2-ux.8 起，用户选择「更新并重启」后，应用从同一公开发行页获取完整的 Windows x64 包或通过增量文件还原该包，核对大小与 SHA256，并在原安装位置准备文件。
3. 取消、断网、损坏资产或校验失败不改变正在运行的版本；本次未完成的 partial 文件会移除。
4. 旧进程正常退出后，更新助手替换程序文件并在原位置重启。便携目录中的自建文件及独立的用户数据目录应予保留。发布验收应覆盖旧进程退出、成功替换、文件锁定时的回滚和再次启动。

公开包只包含运行文件、模型、第三方许可证、数据扩展示例和独立公开使用指南。内部文档与 PDB 均被排除。SHA256 验证文件完整性，不代表发行者代码签名，详见 [ADR-0090](ADR/0090-public-binary-release-updates.md)。
