# 发布与软件内更新

源码仓库 [SnapFusion](https://github.com/zhang-junxiong/SnapFusion) 和下载仓库 [SnapFusion-Releases](https://github.com/zhang-junxiong/SnapFusion-Releases) 均公开。下载仓库只提供下载说明和发布文件，不提交源代码、开发报告或测试数据。

正式发布时先确定源码提交，再构建和验包。核对程序版本号中的提交标识、本地 ZIP 摘要、验证报告及下载文件摘要。若本地候选版包含未提交修改，构建信息会带有 `local` 标记。单独记录例外及其验证缺口，保留各轮原始失败数据。

应用在“软件更新”页面由用户手动发起检查，读取公开 GitHub Releases。普通源码提交不会生成可下载版本；应先完成构建、测试、打包与验包，再发布一个新版本。没有自动触发的收费 CI，也不使用用户令牌访问公开下载。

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

## 用户侧行为

1. “检查更新”按语义版本和通道筛选，不推荐降级；预览版默认选中“包含预览版本”。
2. 从 1.0.2-ux.8 起，用户选择「更新并重启」后，应用从同一公开发行页下载完整的 Windows x64 包，核对大小与 SHA256，并在原安装位置准备文件。
3. 取消、断网、损坏资产或校验失败不改变正在运行的版本；本次未完成的 partial 文件会移除。
4. 旧进程正常退出后，更新助手替换程序文件并在原位置重启。便携目录中的自建文件及独立的用户数据目录应予保留。发布验收应覆盖旧进程退出、成功替换、文件锁定时的回滚和再次启动。

公开包只包含运行文件、模型、第三方许可证、数据扩展示例和独立公开使用指南。内部文档与 PDB 均被排除。SHA256 验证文件完整性，不代表发行者代码签名，详见 [ADR-0090](ADR/0090-public-binary-release-updates.md)。
