# M8：差异导出原图保护 / RC14 → RC15

2026-11-07，基于RC13 `2bc923e`。本轮继续日用输出安全，不缩小M8目标。

## 改动和追踪

目录联接可让不同路径指向同一文件，原比较路径字符串的保护会被绕过。现导出期间持有实际A/B的只读共享句柄，阻止写入/替换原图。保留正常新文件输出、失败重试、同文件双输入、原图已删除后的内存导出。无新增依赖、网络或存储格式。

| 需求 | 代码 | 测试/证据 |
|---|---|---|
| CMP-002 | ComparisonWindow.ExportDifferenceAsync/ProtectSource/SaveAsync | ComparisonTests新增6例：A/B目录别名、缺失文件/目录、同文件、占用恢复 |
| CMP-001 | 既有内存输入、worker、预览 | 联合10项，含参数切换/最新结果/worker故障 |
| 03异常恢复 | SaveAsync反馈、using释放句柄 | 字节不变、临时清理、失败后另存、独占打开原图 |
| 发行 | M7Probe占用保护/重试两项、Validate-Package.ps1 | RC14要求M7 19项；实际程序exit0 |

见[ADR-0030](../ADR/0030-comparison-source-protection.md)，含微软API依据。只用自有目录和图片；联接与目标均限制在夹具根目录，清理先只移除联接自身。未操作用户图片或剪贴板。

## 命令与结果

Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~DifferenceExportCannotReplaceEitherSourceThroughDirectoryAlias --logger 'trx;LogFileName=SourceProtection.trx' --results-directory artifacts/M8/source-protection-red
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~ComparisonTests --logger 'trx;LogFileName=SourceProtection.trx' --results-directory artifacts/M8/source-protection-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~ComparisonTests --logger 'trx;LogFileName=SourceProtection.trx' --results-directory artifacts/M8/source-protection-final
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m7-poc','artifacts/M8/source-protection-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); Write-Output "Owned probe exit=$($probe.ExitCode)"
./scripts/Test.ps1 -NoBuild
```

- 原实现 **2 FAIL/0 PASS**，4秒：A/B原文件字节被替换；source-protection-red.log和同名TRX目录保留。
- 初步修复 **4 PASS/2 FAIL**，8秒：原图字节已保持；测试仅接受IOException，实际Windows返回UnauthorizedAccessException。保留source-protection-fixed.log和TRX。
- 修正异常断言并增加恢复/缺失/共享输入用例后 **10 PASS/0 FAIL**，11秒，source-protection-final.log及TRX。原文件逐字节断言未放宽。
- 构建 **0警告/0错误**，2.20秒，source-protection-build.log。
- 首次实际App **exit0**；新增两项使用真实自有原图占用/保护失败与重试。source-protection-apphost/report.json随后被同目录重复运行的失败报告替换，见下；最终19项通过证据在重复进程TRX与实际解压包报告。
- 完整回归 **499 PASS+1 SKIP**：Unit165 PASS，Integration334 PASS/0 FAIL/1 SKIP（2分15秒）；日志与两份TRX独立保留在artifacts/M8/source-protection-full。唯一跳过仍为隔离剪贴板窗口站不可用，不计通过。RC14实包首次验证通过，后续诊断重复运行问题见下。

## 人工验证

用可丢弃图片在实际窗口打开A/B，分别选择原路径和目录联接别名导出，应拒绝或明确报错，原图不变；另选新位置应成功。占用原文件时检查提示与恢复；加载后删除测试原图，仍可另存内存结果。实际保存对话框、Win10、网络盘/可移除介质仍待验，本轮程序化WPF、本地NTFS和worker测试不代替这些场景。

## 重复运行修正

RC14包首次解压验证172项功能通过、39许可哈希及三个包内运行时通过；SHA256为`AE5DB172C76C13DDBE5EC277166B368A28F3DC42B37D937A913274C591C6B7A1`。收尾对同目录再次启动M7时exit1：新诊断要求输出不存在，但第一次成功重试留下输出。失败报告已保存为artifacts/M8/source-protection-repeat-failure.json；没有把失败解释为原图保护失效。

诊断改为保存已有输出字节，验证失败导出不创建或改写输出，随后允许正常重试覆盖自有结果。新增ComparisonProbeCanRunTwiceInSameDirectory，在同一目录连续启动两个实际App进程，各检查19项。原产品修复保持不变。保留RC14 ZIP及验证报告不覆盖，最终候选为RC15，验证结果如下。

重复进程和对比回归联合 **11 PASS/0 FAIL**，20秒，source-protection-repeat.log和同名TRX目录。最终构建 **0警告/0错误**，1.25秒，source-protection-final-build.log。

```powershell
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~ComparisonTests --logger 'trx;LogFileName=SourceProtection.trx' --results-directory artifacts/M8/source-protection-repeat
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
./scripts/Publish.ps1 -Version 0.8.0-rc.14
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.14-win-x64.zip -OutputDirectory artifacts/M8/rc14-package-validation -IncludeM8 -IncludeLanguages
```

最终源码完整 **500 PASS+1 SKIP**：Unit165 PASS、Integration335 PASS/0 FAIL/1 SKIP（2分34秒），日志与两份TRX独立保存在artifacts/M8/source-protection-final-full。

## RC15最终解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.15
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.15-win-x64.zip -OutputDirectory artifacts/M8/rc15-package-validation -IncludeM8 -IncludeLanguages
```

两条命令exit0。ZIP **155,093,962 bytes**，SHA256 `9B01DAD5ECAA81D50F3422B48519CD3E5A113A029877024A65B6CA699C944CFD`。日志artifacts/M8/rc15-publish.log、rc15-package-validation.log，汇总rc15-package-validation/validation.json。清除SDK查找环境并限制PATH后，十组功能 **172 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/管理分别19/11/21/40/10/11/5/17/19/19；各组exit0，39份许可哈希一致，三个包内coreclr运行时已观察。没有新增依赖。

30热样本采集至覆盖层呈现P95 **150.0549ms**，含80ms准备等待，不是全局热键至剪贴板完整口径。6秒短负载通过、窗口全部释放，eightHourEvidence=false，不计入172项功能检查或8小时证据。包内文档是打包时快照，最终验证数据以本仓库报告为准，不改写已验证ZIP。

08:35:24 +08:00固定8小时进程仍running，负载13427.20秒、1307周期、218次worker、20贴图；PID38900与04:50:35启动时间匹配且仍响应。运行树不含RC15修改，不能作RC15长稳。M8继续，下一步继续核心失败恢复与稳定性；Win10、多屏DPI、真实输入/剪贴板、清洁系统仍未验收。
