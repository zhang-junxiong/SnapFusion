# Windows 候选包与查验

在仓库根目录使用 PowerShell 7.2 或以上版本。下列命令只生成本地候选。不会安装、上传或更改 Git 仓库。生成安装程序还需要 Inno Setup，已安装时可用 INNO_SETUP_ISCC 指定编译器路径。

## 构建

```powershell
./scripts/Bootstrap.ps1
./scripts/Build.ps1
./scripts/Publish.ps1 -PublicRelease -Installer -IncludeLite -DeltaFromVersion 1.0.2-ux.20
```

- 默认版本取自主程序项目。相同输出已存在时，请用 `-OutputDirectory` 指向新目录，保留前一次验包结果。
- 增量构建需要 artifacts/packages 下对应旧版完整解压目录。缺少已核对的基线时省略 `-DeltaFromVersion`。构建器会将 SFD 与旧版文件重组并校验完整 ZIP。
- 名称以 `-release` 结尾的目录包含完整离线 ZIP，以及这次构建选择的轻量 ZIP、安装程序、增量包、对应摘要、发布清单和 SPDX 2.3 清单。完整离线 ZIP 的名称供已有更新客户端识别。轻量 ZIP 需要预装 .NET 10 Desktop Runtime x64。
- 组件清单基于包内各程序的依赖描述和每个实际分发文件，包含主程序、CLI、两个隔离进程、原生库和 OCR 模型。没有可靠依据的许可证字段使用 NOASSERTION，许可证文件随包分发。
- 工作区有改动时，清单保留 Git 基线并将 exactCommit 留空。inputSha256 对仓库中的构建输入路径与文件摘要排序后计算。构建前后的输入必须一致。不要用仓库旧提交冒充本地修改后的精确版本。
- 发布清单提供按 SHA-256 查询 VirusTotal 的链接。生成清单不会上传文件，链接也不代表已有扫描结论。

## 签名与验签

默认不签名。此时发布清单会标明 `NotSigned` 和 `Unsigned`，没有 SHA256SUMS.p7s。SHA-256 可以检测文件变化，无法单独证明发布者身份。

获得正式代码签名证书后，在已配置签名提供程序的 Windows 构建机上执行。证书应位于当前用户的个人证书库，并具有代码签名用途。只需通过环境变量指明证书指纹、Windows SDK SignTool 路径和证书服务商的 RFC 3161 时间戳地址。不要将私钥、PFX 文件或口令写入仓库。

```powershell
if (!$env:SNAPFUSION_SIGN_THUMBPRINT) { throw '缺少预期的签名证书指纹' }
./scripts/Publish.ps1 -PublicRelease -Installer -IncludeLite `
    -CertificateThumbprint $env:SNAPFUSION_SIGN_THUMBPRINT `
    -SignToolPath $env:SNAPFUSION_SIGNTOOL `
    -TimestampUrl $env:SNAPFUSION_TIMESTAMP
```

签名顺序为先签 Windows 应用程序与辅助程序，再制作 ZIP 和安装包，随后签安装程序并重新计算摘要。签名模式强制核对时间戳和发布者。SHA256SUMS 的分离签名使用 CMS 和 SHA-256。CMS 文件不带单独的可信时间戳，验证时需证书链有效。未配置证书时不要把未签名包标为已签名。

```powershell
$release = './artifacts/packages/SnapFusion-1.0.2-ux.21-win-x64-release'
./scripts/Test-ReleaseInventory.ps1 -Directory $release

# 正式签名构建必须从可信渠道独立取得预期指纹
./scripts/Test-ReleaseInventory.ps1 -Directory $release -RequireSignature -ExpectedThumbprint $env:SNAPFUSION_SIGN_THUMBPRINT
```

将完整的查验目录单独保存。检查脚本会逐项查验 SHA256SUMS、各资产的校验文件、ZIP 内每个文件的摘要、主要程序的 Authenticode 状态及清单一致性，拒绝多余、缺失、路径不合法或重复的项目。严格模式拒绝未签名构建。

## 桌面验收与来源证明

```powershell
$zip = (Get-Item "$release/SnapFusion-1.0.2-ux.21-win-x64.zip").FullName
./scripts/Validate-Package.ps1 -ZipPath $zip -OutputDirectory ./artifacts/check-release -IncludeM8 -IncludeLanguages -CollectFailures
./scripts/Test-PackageUx.ps1 -Executable ./artifacts/check-release/package/SnapFusion.exe -OutputRoot ./artifacts/check-click
```

请在解锁的独立桌面执行。操作期间不要移动鼠标。收集失败模式会继续检查其他项目，存在失败的验包仍返回错误。独立浮层、工作台按钮到浮层、松手到真实按钮点击各取 30 个暖样本，P95 上限分别为 200、200、100 毫秒。还要核对真实屏幕拖动采样和边缘测试。参见[桌面时序方法](DESKTOP_CAPTURE_TIMING.md)。应用内的性能概览只展示当前会话的阶段耗时。

仓库提供手动触发的 [Windows 候选构建](../.github/workflows/windows-candidate.yml)。该流程在干净检出上构建，检查工作树与来源提交，分别生成构建来源和 SBOM 证明，将候选作为工作流产物保存。只使用运行器已有的 Inno Setup，缺少编译器时仅构建两种 ZIP 及清单。没有配置 Windows 私钥的工作流产物仍标为未签名。它没有发布 Release 的权限。仓库或套餐需支持 GitHub Artifact Attestations。可在相应工作流完成后用 GitHub CLI 核查下载文件。

```powershell
gh attestation verify $zip --repo zhang-junxiong/SnapFusion
gh attestation verify $zip --repo zhang-junxiong/SnapFusion --predicate-type https://spdx.dev/Document/v2.3
```

证明只覆盖实际参与该次工作流的文件。发布前请核对下载文件与通过 Windows 桌面验收的文件摘要相同。换包、重新压缩或另行签名后，需要重新生成清单、验收和证明。
