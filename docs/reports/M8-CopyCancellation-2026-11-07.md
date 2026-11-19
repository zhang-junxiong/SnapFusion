# M8：图片复制取消 / RC13

2026-11-07，基于RC12 `df44280`。M8继续进行，不改变完整目标和设备门禁。

## 行为与追踪

图片复制重试接收操作取消信号，二维码取消/关闭、工作台关闭后不继续等待和尝试写入。保留最多六次尝试、PNG和Bitmap双格式；已成功的同步写入不会被报告为撤销。无法中止已开始的原生调用或同步PNG编码，边界见[ADR-0029](../ADR/0029-image-copy-cancellation.md)。

| 需求 | 代码 | 测试/证据 |
|---|---|---|
| EDT-003、T09/T10 | Services/ImageTransfer.CopyAsync、WorkbenchWindow.CopyImageAsync | ImageCopyCancellationTests七例；窗口/输出版本回归 |
| AUX-001 | AdvancedToolsWindow二维码复制传操作token | 复制公共路径取消用例，已有AdvancedToolsWindowTests回归；实际窗口点击取消待专用会话 |
| APP-002 | WorkbenchWindow传lifetime.Token，沿用关闭取消 | 开始前/重试中取消，不撤销已成功写入 |
| 发行 | M4Probe.VerifyCopyCancellationAsync、Validate-Package.ps1 | RC13要求M4至少40项；新增两项使用内存写入回调 |

无新增第三方依赖，无许可证变化，无内容上传或日志新增。所有测试图片/数据对象均自建，未操作真实用户剪贴板。

## 命令与结果

Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter FullyQualifiedName~ImageCopyCancellationTests --logger 'trx;LogFileName=CopyCancellation.trx' --results-directory artifacts/M8/copy-cancellation-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~ImageCopyCancellationTests --logger 'trx;LogFileName=CopyCancellation.trx' --results-directory artifacts/M8/copy-cancellation-red
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ImageCopyCancellationTests|FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~WorkbenchPersistenceTests' --logger 'trx;LogFileName=CopyCancellation.trx' --results-directory artifacts/M8/copy-cancellation-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/copy-cancellation-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); Write-Output "Owned probe exit=$($probe.ExitCode)"
./scripts/Test.ps1 -NoBuild
```

- 首次测试编译因xUnit1051失败，两处断言委托调用缺测试取消token；修正后再测试。日志copy-cancellation-before.log保留，没有把这次当作红灯执行。
- 旧逻辑 **3 FAIL/4 PASS**，1秒；取消用例均因未抛取消异常失败，记录在copy-cancellation-red.log和同名TRX目录。
- 修复后联合 **36 PASS/0 FAIL/0 SKIP**，14秒；记录在copy-cancellation-fixed.log和同名TRX目录。随后的搜索因旧路径不存在退出1，不是测试失败；TRX确认36项通过。
- 全量构建 **0警告/0错误**，2.07秒，日志copy-cancellation-build.log。
- 实际App **exit0、40项true、passed=true**，报告copy-cancellation-apphost/m4-probe.json；两项新检查并非实际系统剪贴板读写证据。
- 首次完整回归：Unit165 PASS，Integration327 PASS/1 FAIL/1 SKIP（2分12秒），保留在artifacts/M8/copy-cancellation-full。失败为ActualAppProcessKeepsCaptureAndPinsAliveAcrossWorkerFailureCancellationAndTimeout：M4历史预览探针固定复用目录，每次创建新ID，第二次运行已有旧记录，等待恰好两条记录超时；与复制取消逻辑无关，但阻止整套验证通过。
- 修复探针：每次运行在owned-history-preview下创建独立GUID子目录，不删除旧证据；为历史/复制检查标记准确stage。原实际进程集成用例改为同一输出目录连续启动两次，确保可重复运行。
- 同目录重复进程与复制取消联合 **8 PASS**，9秒（copy-cancellation-repeat.log及同名TRX目录）。命令见下。
- 最终构建 **0警告/0错误**，1.33秒（copy-cancellation-final-build.log）。最终完整 **493 PASS+1 SKIP**：Unit165 PASS、Integration328 PASS/0 FAIL/1 SKIP（2分16秒）；日志和两份TRX独立保存于artifacts/M8/copy-cancellation-final-full。唯一跳过仍为隔离剪贴板窗口站不可用，不计通过。
- RC13实际解压包通过，详见下方证据。

## 仍需人工验证

在专用可丢弃账户和自有图片上验证实际PNG/位图向常用应用粘贴。用测试工具临时占用该账户剪贴板，触发二维码图片复制后取消/关闭，解除占用后原剪贴板内容应保持；同样检查工作台关闭。正常复制应成功且关闭后仍能粘贴，连续占用应明确失败，不挂起核心截图/贴图。取消晚于系统写入完成时，已复制内容不应被声称撤销。另需Win10、多DPI、物理鼠标键盘和完整热路径耗时；本轮内存回调不替代这些验证。

```powershell
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ActualAppProcessKeepsCaptureAndPinsAliveAcrossWorkerFailureCancellationAndTimeout|FullyQualifiedName~ImageCopyCancellationTests' --logger 'trx;LogFileName=CopyCancellation.trx' --results-directory artifacts/M8/copy-cancellation-repeat
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
./scripts/Test.ps1 -NoBuild
./scripts/Publish.ps1 -Version 0.8.0-rc.13
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.13-win-x64.zip -OutputDirectory artifacts/M8/rc13-package-validation -IncludeM8 -IncludeLanguages
```

## RC13实际解压包

Publish与Validate-Package均exit0。ZIP **155,086,925 bytes**，SHA256 `345B765204E8A2A15A8543918C2583C6F0728FE1F033714193538A7E9A3560A0`，日志为artifacts/M8/rc13-publish.log和rc13-package-validation.log，汇总为rc13-package-validation/validation.json。

清除SDK查找环境并限制PATH后，实际解压程序十组功能 **170 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/管理分别17/11/21/40/10/11/5/17/19/19，各组exit0。39份许可证文件与源码哈希一致，三个coreclr运行时均来自包内。没有新增依赖；发布生成的空win-x64锁文件目标已确认并恢复，未改变依赖图。

30热样本采集至覆盖层呈现P95 **156.2516ms**（含80ms准备等待），不是全局热键至剪贴板完整口径。6秒短负载通过并释放全部窗口，eightHourEvidence=false，不计作8小时或170项功能检查。包中说明文件是打包时快照，最终包验证结论和SHA以本仓库本报告为准，不为回填结果重写已验证ZIP。

08:19:31 +08:00原固定8小时进程仍running：负载12471.67秒、1214周期、203次worker、20贴图，PID38900与04:50:35启动时间匹配且仍响应。固定运行树不含RC13改动，不能证明RC13长稳。M8继续，下一步检查核心失败路径与稳定性证据；Win10、多屏DPI、真实输入、专用剪贴板及清洁系统门禁未验收。
